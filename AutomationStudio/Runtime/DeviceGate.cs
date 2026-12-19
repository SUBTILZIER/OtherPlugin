namespace AutomationStudioWpf.Runtime;

// One lease covers a single gesture (including reposition + click or an
// entire chord), never a repeat interval. A held input reserves the device
// for its script until it is released, including run-level cleanup.
internal sealed class DeviceGate(Action? beforeGesture = null)
{
    internal const int QueueLifetimeMs = 500;
    private readonly object _sync = new();
    private bool _busy;
    private object? _owner;

    internal IDisposable BeginRun(ExecutionHolds holds) => new Reservation(this, holds.Identity);

    private sealed class Reservation(DeviceGate gate, object identity) : IDisposable
    {
        public void Dispose()
        {
            lock (gate._sync)
            {
                if (!ReferenceEquals(gate._owner, identity)) return;
                gate._owner = null;
                Monitor.PulseAll(gate._sync);
            }
        }
    }

    private void Wake()
    {
        lock (_sync) Monitor.PulseAll(_sync);
    }

    internal void Run(ExecutionHolds holds, CancellationToken token, Action action,
        Action<string>? progress = null, bool cleanup = false)
    {
        var deadline = new WaitDeadline(QueueLifetimeMs);
        if (!cleanup) ExecutionBudget.Checkpoint(token);
        else token.ThrowIfCancellationRequested();
        using var registration = token.UnsafeRegister(static gate => ((DeviceGate)gate!).Wake(), this);
        lock (_sync)
        {
            bool waiting = false;
            // Active holds are only read when no gesture is mutating them.
            // Cleanup may collect a completed branch, never a foreign run.
            while (_busy || _owner != null &&
                (!ReferenceEquals(_owner, holds.Identity) || !cleanup && !holds.MayUseDevice))
            {
                token.ThrowIfCancellationRequested();
                if (!waiting) progress?.Invoke($"等待输入设备 · 排队上限 {QueueLifetimeMs} ms");
                waiting = true;
                int remaining = deadline.Slice(QueueLifetimeMs);
                if (!cleanup && remaining <= 0) throw Expired();
                Monitor.Wait(_sync, cleanup ? Timeout.Infinite : remaining);
            }
            token.ThrowIfCancellationRequested();
            if (!cleanup && deadline.Expired) throw Expired();
            _busy = true;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (!cleanup && beforeGesture != null)
            {
                beforeGesture();
                token.ThrowIfCancellationRequested();
                if (deadline.Expired) throw Expired();
            }
            if (!cleanup) ExecutionBudget.Checkpoint(token);
            action();
        }
        catch (Exception error) when (Adapters.InputStateException.Find(error) is { } fault)
        {
            // A recovery path must not continue with an unconfirmed key-up.
            // Sibling workers share only this execution's cancellation source.
            holds.AbortInput(fault);
            throw;
        }
        finally
        {
            lock (_sync)
            {
                _owner = holds.AnyHeld ? holds.Identity : null;
                _busy = false;
                Monitor.PulseAll(_sync);
            }
        }

        static TimeoutException Expired() =>
            new($"输入设备忙，排队超过 {QueueLifetimeMs} ms，已取消过期操作。");
    }
}
