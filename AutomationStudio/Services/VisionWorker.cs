using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

/// <summary>One local Python worker per validated environment. A cancelled queued
/// request never kills another run. Each reply is correlated before being used.</summary>
internal sealed class VisionWorker(PythonEnvironmentService environment) : IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _slot = new(1, 1);
    private OwnedProcessHandle? _worker;
    private sealed record Exchange(byte[] Data, TaskCompletionSource<string?> Reply,
        WaitDeadline Deadline, CancellationToken Token);
    private BlockingCollection<Exchange>? _queue;
    private Task? _protocol;
    private Task? _errors;
    private System.Threading.Timer? _idle;
    private long _lastUse;
    private long _sequence;
    private volatile bool _stopped;

    internal int? ProcessId => _worker?.Process.Id;

    internal PythonScriptResult Execute(string scriptPath, object payload, WaitDeadline deadline, CancellationToken ct)
    {
        PythonScriptResult TimedOut(string message = "图像识别超时。")
        {
            ct.ThrowIfCancellationRequested();
            environment.ThrowIfProcessStartBlocked();
            return Failure(message) with { TimedOut = true };
        }

        // Semaphore acquisition consumes a permit. If it succeeds late, we
        // must still return it, without dispatching or killing a warm worker.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int remaining = deadline.Slice(int.MaxValue);
            if (remaining <= 0) return TimedOut("图像识别排队超时。");
            if (_slot.Wait(remaining, ct)) break;
        }
        Task<string?>? read = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            environment.ThrowIfProcessStartBlocked();
            if (_stopped) throw new OperationCanceledException("识别服务正在退出。");
            if (deadline.Expired) return TimedOut("图像识别排队超时。");
            var id = ++_sequence;
            byte[] input = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, request = payload }) + "\n");
            ct.ThrowIfCancellationRequested();
            if (deadline.Expired) return TimedOut();
            if (input.Length > 256 * 1024) return Failure("识别请求过大。");
            if (_worker is null || _worker.Process.HasExited)
            {
                CloseWorker();
                var worker = _worker = Start(scriptPath, deadline, ct);
                var queue = _queue = new BlockingCollection<Exchange>(boundedCapacity: 1);
                // These are synchronous anonymous pipes. Never queue their I/O
                // on the pool that can be entirely occupied by Execute callers.
                _protocol = StartPump(() => ProcessRequests(worker, queue));
                _errors = StartPump(() => DrainErrors(worker.StandardError!));
            }

            // The slot guarantees at most one in-flight exchange. One pump
            // lives for the worker lifetime rather than one thread per frame.
            ct.ThrowIfCancellationRequested();
            environment.ThrowIfProcessStartBlocked();
            if (deadline.Expired) return TimedOut();
            var replySource = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            read = replySource.Task;
            if (!_queue!.TryAdd(new Exchange(input, replySource, deadline, ct)))
                throw new InvalidOperationException("识别管道正忙。");
            if (!deadline.WaitFor(ms => read.Wait(ms, ct), ct) || read.Result is not { } line)
            {
                // Once a full line was consumed the next request may use
                // the same process, but this late result is never published.
                if (!read.IsCompletedSuccessfully) CloseWorker(read);
                return TimedOut();
            }

            ct.ThrowIfCancellationRequested();
            using JsonDocument reply = JsonDocument.Parse(line);
            var root = reply.RootElement;
            if (!root.TryGetProperty("id", out var requestId) || requestId.GetInt64() != id)
                throw new InvalidDataException("图像识别响应编号不匹配。");
            ct.ThrowIfCancellationRequested();
            environment.ThrowIfProcessStartBlocked();
            if (deadline.Expired) return TimedOut();
            if (root.TryGetProperty("error", out var error))
                return new PythonScriptResult(false, 1, line, "", error.GetString() ?? "图像识别失败。");
            return new PythonScriptResult(true, 0, line, "", "");
        }
        catch (OperationCanceledException)
        {
            if (read is { IsCompletedSuccessfully: false }) CloseWorker(read);
            throw;
        }
        catch (TimeoutException) { return TimedOut(); }
        catch (Exception ex)
        {
            if (read is not null || _protocol == null || _errors == null) CloseWorker(read);
            ct.ThrowIfCancellationRequested();
            environment.ThrowIfProcessStartBlocked();
            if (deadline.Expired) return TimedOut();
            return Failure($"图像识别服务异常：{ex.GetBaseException().Message}。下次请求自动重启。");
        }
        finally
        {
            if (_worker is not null && !_stopped)
            {
                _lastUse = Environment.TickCount64;
                _idle ??= new System.Threading.Timer(Expire);
                _idle.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
            }
            _slot.Release();
            if (_stopped) Dispose();
        }
    }

    private static Task StartPump(Action action) => Task.Factory.StartNew(action, CancellationToken.None,
        TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

    private static void ProcessRequests(OwnedProcessHandle worker, BlockingCollection<Exchange> queue)
    {
        foreach (var exchange in queue.GetConsumingEnumerable())
        {
            try
            {
                if (exchange.Token.IsCancellationRequested || exchange.Deadline.Expired)
                {
                    exchange.Reply.TrySetResult(null);
                    continue;
                }
                worker.StandardInput!.Write(exchange.Data);
                exchange.Reply.TrySetResult(ReadResponse(worker.StandardOutput!));
            }
            catch (Exception ex)
            {
                exchange.Reply.TrySetException(ex);
                return;
            }
        }
    }

    private static string ReadResponse(StreamReader reader)
    {
        // A normal response is under 4 KiB even with 20 hits. Bound the
        // protocol independently of the child's declared record length.
        var line = new StringBuilder(1024);
        while (line.Length < 64 * 1024)
        {
            int value = reader.Read();
            if (value < 0) throw new EndOfStreamException("图像识别进程已退出。");
            if (value == '\n') return line.ToString();
            if (value != '\r') line.Append((char)value);
        }
        throw new InvalidDataException("图像识别响应超过长度限制。");
    }

    private OwnedProcessHandle Start(string script, WaitDeadline deadline, CancellationToken ct)
    {
        var exe = environment.ValidatedPythonPath;
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("-I");
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add("-u");
        info.ArgumentList.Add(script);
        info.ArgumentList.Add("--worker");
        return environment.StartOwnedProcess(info, "常驻图像识别", deadline, ct);
    }

    private static PythonScriptResult Failure(string message) => new(false, -1, "", "", message);

    private static void DrainErrors(StreamReader reader)
    {
        try
        {
            // Drain continuously without accumulating an unbounded stderr string.
            char[] buffer = new char[2048];
            while (reader.Read(buffer, 0, buffer.Length) > 0) { }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    private void Expire(object? state)
    {
        if (!_slot.Wait(0)) return;
        try
        {
            var remaining = IdleTimeout - TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastUse);
            if (_stopped || remaining <= TimeSpan.Zero) CloseWorker();
            else _idle?.Change(remaining, Timeout.InfiniteTimeSpan);
        }
        finally { _slot.Release(); if (_stopped) Dispose(); }
    }

    private void CloseWorker(Task? read = null)
    {
        var worker = _worker;
        _worker = null;
        _idle?.Dispose();
        _idle = null;
        if (worker is null) return;
        _queue?.CompleteAdding();
        if (!PythonEnvironmentService.TerminateProcess(worker.Process))
            Logger.Warn("识别进程未确认退出，将由 Job Object 完成清理。");
        Drain(_protocol);
        Drain(_errors);
        if (read?.IsCompleted == true) Drain(read);
        if (_protocol?.IsCompleted != false) _queue?.Dispose();
        _protocol = _errors = null;
        _queue = null;
        worker.Dispose();
    }

    private static void Drain(Task? task)
    {
        if (task is null) return;
        try { task.Wait(TimeSpan.FromMilliseconds(750)); }
        catch (AggregateException) { }
    }

    public void Dispose()
    {
        _stopped = true;
        if (!_slot.Wait(0)) return; // shutdown gate already terminates in-flight children
        try { CloseWorker(); }
        finally { _slot.Release(); }
    }
}
