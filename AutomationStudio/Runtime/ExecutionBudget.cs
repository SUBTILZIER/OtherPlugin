using System.Diagnostics;
using AutomationStudioWpf.Adapters;

namespace AutomationStudioWpf.Runtime;

// One interval for the entire configured run, including successive graphs,
// workers, queueing and dialogs. The stopwatch is authoritative, not whether
// a thread-pool timer happened to get a worker before the next gesture.
internal sealed class ExecutionBudget : IDisposable
{
    private static readonly AsyncLocal<ExecutionBudget?> Active = new();
    private static readonly HashSet<ExecutionBudget> Timers = [];
    private static bool _watching;
    private readonly ExecutionBudget? _parent = Active.Value;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly CancellationTokenSource? _stop;
    private readonly TimeSpan _duration;
    private bool _firing;
    private bool _disposed;

    internal CancellationToken Token { get; }
    private TimeSpan Remaining => _duration - Stopwatch.GetElapsedTime(_start);
    internal bool Expired => _stop != null && Remaining <= TimeSpan.Zero;
    internal long ElapsedMilliseconds => (long)Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
    internal static bool CurrentExpired => Active.Value?.Expired == true;
    internal static CancellationToken CurrentToken => Active.Value?.Token ?? default;

    internal ExecutionBudget(TimeSpan? duration, CancellationToken token)
    {
        if (duration is not { } limit)
        {
            Token = token;
            Active.Value = null;
            return;
        }
        if (limit <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        _duration = limit;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = _stop.Token;
        lock (Timers)
        {
            if (!_watching)
            {
                // Only while timed runs exist. Never inherit a script's
                // ExecutionContext, and never wait for a blocked pool worker.
                try { new Thread(Watch) { IsBackground = true, Name = "NodeMeow run clock" }.UnsafeStart(); }
                catch { _stop.Dispose(); throw; }
                _watching = true;
            }
            Timers.Add(this);
            Monitor.Pulse(Timers);
        }
        Active.Value = this;
    }

    internal static void Checkpoint(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RuntimeShutdownGate.ThrowIfShutdownStarted();
        if (Active.Value is not { Expired: true } due) return;
        due.Expire();
        throw new OperationCanceledException("脚本运行时长已到。", due.Token);
    }

    private static void Watch()
    {
        while (true)
        {
            ExecutionBudget? due = null;
            lock (Timers)
            {
                if (Timers.Count == 0) { _watching = false; return; }
                int wait = int.MaxValue; // Duration settings allow more than 24 days.
                foreach (var timer in Timers)
                {
                    double ms = timer.Remaining.TotalMilliseconds;
                    if (ms <= 0) { due = timer; break; }
                    if (ms < wait) wait = (int)Math.Ceiling(ms);
                }
                if (due == null) Monitor.Wait(Timers, wait);
            }
            due?.Expire();
        }
    }

    private void Expire()
    {
        lock (Timers)
        {
            if (!Timers.Remove(this)) return;
            _firing = true;
        }
        // A callback can close a dialog or complete the run synchronously.
        // No callback runs under the shared clock lock.
        try { _stop!.Cancel(); }
        catch (AggregateException error) { Trace.TraceError(error.ToString()); }
        finally
        {
            bool dispose;
            lock (Timers)
            {
                _firing = false;
                dispose = _disposed;
            }
            if (dispose) _stop!.Dispose();
        }
    }

    public void Dispose()
    {
        Active.Value = _parent;
        if (_stop == null) return;
        lock (Timers)
        {
            if (_disposed) return;
            _disposed = true;
            if (Timers.Remove(this)) Monitor.Pulse(Timers);
            if (_firing) return;
        }
        _stop.Dispose();
    }
}
