using AutomationStudioWpf.Logging;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Adapters;

public sealed class ProcessAdapter : IProcessAdapter
{
    private const int ProbeIntervalMs = 1000;

    // The launched program belongs to the user. Dispose only our process
    // handle, never terminate the application on timeout or cancellation.
    internal interface IStartedProcess : IDisposable
    {
        int? ReadExitCode(); // null means still running
    }

    private sealed class StartedProcess(Process process) : IStartedProcess
    {
        public int? ReadExitCode()
        {
            process.Refresh();
            return process.HasExited ? process.ExitCode : null;
        }

        public void Dispose() => process.Dispose();
    }

    private readonly Func<string, IStartedProcess?> _start;

    public ProcessAdapter() : this(path =>
    {
        var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            CreateNoWindow = false
        });
        return process == null ? null : new StartedProcess(process);
    }) { }

    internal ProcessAdapter(Func<string, IStartedProcess?> start) => _start = start;

    public ProcessStartResult StartProgram(string programPath, int waitTimeoutMs, ProgramStartFailureAction failureAction,
        int retryCount, CancellationToken ct) =>
        StartProgram(programPath, waitTimeoutMs, failureAction, retryCount, ct, action => action());

    public ProcessStartResult StartProgram(string programPath, int waitTimeoutMs, ProgramStartFailureAction failureAction,
        int retryCount, CancellationToken ct, Action<Action> launch)
    {
        ct.ThrowIfCancellationRequested();
        RuntimeShutdownGate.ThrowIfShutdownStarted();
        if (string.IsNullOrWhiteSpace(programPath))
            return new(false, string.Empty, "程序路径为空。");
        if (!File.Exists(programPath))
            return new(false, string.Empty, $"文件不存在：{programPath}");

        string name = Path.GetFileNameWithoutExtension(programPath);
        int timeout = waitTimeoutMs > 0 ? waitTimeoutMs : StartProgramNodeViewModel.DefaultTimeoutMs;
        long attempts = 1L + (failureAction == ProgramStartFailureAction.Retry ? Math.Max(0, retryCount) : 0);
        for (long attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            Logger.Info($"启动程序尝试 #{attempt}/{attempts}：{name}，超时={timeout}ms");
            IStartedProcess? child = null;
            string? error = null;
            try
            {
                launch(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    RuntimeShutdownGate.ThrowIfShutdownStarted();
                    try { child = _start(programPath); }
                    catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                    {
                        // A cancelled shell/UAC prompt is not permission to ask again.
                        throw new OperationCanceledException($"已取消启动：{name}", ex, ct);
                    }
                    catch (Exception ex) when (ex is Win32Exception or IOException)
                    {
                        error = $"启动失败：{name} · {ex.Message}";
                    }
                });
                ct.ThrowIfCancellationRequested();
                if (error == null)
                {
                    if (child == null)
                        return new(false, name, $"已提交启动请求，但没有可跟踪的进程：{name}。不重复启动。");

                    // The first read confirms a successful launch after its
                    // settling interval, even with a sub-second timeout. Any
                    // further read must finish within the original budget
                    // and can only query the SAME process.
                    var timer = new WaitDeadline(timeout);
                    CancellationWait.WaitOrThrow(timer.Slice(ProbeIntervalMs), ct);
                    bool rechecking = false;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        RuntimeShutdownGate.ThrowIfShutdownStarted();
                        try
                        {
                            int? exitCode = child.ReadExitCode();
                            ct.ThrowIfCancellationRequested();
                            if (rechecking && timer.Expired)
                                return new(false, name, $"确认进程状态超时：{name}。不重复启动。");
                            if (exitCode == null) return new(true, name, $"程序已启动：{name}");
                            if (exitCode == 0) return new(true, name, $"程序已正常结束：{name}");
                            error = $"程序启动后异常退出：{name}，退出码 {exitCode}";
                            break;
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                        {
                            int delay = timer.Slice(ProbeIntervalMs);
                            if (delay > 0) CancellationWait.WaitOrThrow(delay, ct);
                            if (delay < ProbeIntervalMs || timer.Expired)
                                return new(false, name, $"未确认进程状态：{name} · {ex.Message}。不重复启动。");
                            rechecking = true;
                        }
                    }
                }
                else if (attempt < attempts)
                {
                    // A rejected launch has no child to observe. Do not spin
                    // on rapid failures or block other input while backing off.
                    CancellationWait.WaitOrThrow(Math.Min(timeout, ProbeIntervalMs), ct);
                }
            }
            finally { child?.Dispose(); }

            if (attempt >= attempts) return new(false, name, error);
            Logger.Warn(error);
        }
    }
}
