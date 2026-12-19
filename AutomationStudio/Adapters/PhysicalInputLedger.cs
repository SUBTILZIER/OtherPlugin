using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Adapters;

// Delivery failures can leave the OS state different from the simulated
// state. Do not route these through a normal worker failure continuation.
internal sealed class InputStateException(string message, Exception error) : Exception(message, error)
{
    internal static InputStateException? Find(Exception error) => error switch
    {
        InputStateException fault => fault,
        AggregateException group => group.Flatten().InnerExceptions.OfType<InputStateException>().FirstOrDefault(),
        _ => null
    };
}

internal interface IInputRecovery
{
    void RecoverPendingReleases();
}

// One physical transition ledger for keyboard keys and mouse buttons. The
// delegate's bool is true for up. The OS acknowledgement precedes a change
// of ownership. Never replay down on an error, never forget a rejected up.
internal sealed class PhysicalInputLedger<T>(Action<T, bool> send, Action? clickDelay = null)
    where T : notnull
{
    private sealed class Hold(Guid owner, long order)
    {
        internal readonly HashSet<Guid> Owners = [owner];
        internal readonly long Order = order;
    }

    private readonly object _sync = new();
    private readonly Dictionary<T, Hold> _held = [];
    private readonly HashSet<T> _pending = [];
    private long _order;

    internal void Apply(T key, PressReleaseMode mode)
    {
        var owner = RuntimeExecutionInputContext.CurrentExecutionId;
        lock (_sync)
        {
            if (mode == PressReleaseMode.Release)
            {
                if (!_held.TryGetValue(key, out var hold))
                    send(key, true); // explicit, unpaired release requested by the user
                else ReleaseOwner(key, hold, owner);
                return;
            }
            Drain();
            Runtime.ExecutionBudget.Checkpoint(RuntimeExecutionInputContext.RunToken);
            if (mode == PressReleaseMode.Click) Click(key, owner);
            else if (mode == PressReleaseMode.Press)
            {
                if (_held.TryGetValue(key, out var active))
                {
                    if (active.Owners.Contains(owner)) send(key, false); // repeat
                    else active.Owners.Add(owner); // already physically held
                    return;
                }
                Press(key, owner);
            }
            else throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private void Press(T key, Guid owner)
    {
        var hold = new Hold(owner, ++_order);
        send(key, false);
        _held.Add(key, hold);
    }

    private void Click(T key, Guid owner)
    {
        var token = RuntimeExecutionInputContext.RunToken;
        if (_held.TryGetValue(key, out var previous))
        {
            // A click includes an UP, which must not interrupt a different
            // owner's hold, even when two executors share an adapter.
            if (previous.Owners.Count != 1 || !previous.Owners.Contains(owner))
                throw new InvalidOperationException($"输入（{key}）正被另一运行按住，已取消点击。");
            send(key, false);
        }
        else Press(key, owner); // temporary down participates in cleanup too
        try
        {
            if (clickDelay == null) Runtime.CancellationWait.WaitOrThrow(50, token);
            else clickDelay();
        }
        finally
        {
            ReleasePhysical(key);
            // Always send the matching UP. A stop during the click, or
            // during the driver's UP/retry, must never create a new DOWN.
            if (previous != null && !token.IsCancellationRequested &&
                !Runtime.ExecutionBudget.CurrentExpired && !RuntimeShutdownGate.IsShutdownStarted &&
                RuntimeExecutionInputContext.Holds?.RestoreAfterClick(key) != false)
            {
                try { send(key, false); }
                catch (Exception error)
                {
                    // The up succeeded. Restoring a logical owner here would
                    // cause subsequent input to be silently skipped.
                    throw new InputStateException($"点击后未能恢复原有按住状态（{key}）。", error);
                }
                _held.Add(key, previous);
            }
        }
    }

    private void ReleaseOwner(T key, Hold hold, Guid owner)
    {
        if (!hold.Owners.Contains(owner)) return;
        if (hold.Owners.Count > 1) hold.Owners.Remove(owner);
        else ReleasePhysical(key);
    }

    private void ReleasePhysical(T key)
    {
        try { send(key, true); }
        catch (Exception first)
        {
            // One bounded retry of a rejected UP. A delay, another click,
            // or a subsequent owner must never serve as compensation.
            try { send(key, true); }
            catch (Exception second)
            {
                _pending.Add(key);
                throw new InputStateException($"未能抬起输入（{key}），已暂停后续设备操作。请检查桌面状态。",
                    new AggregateException(first, second));
            }
            Logger.Warn($"输入（{key}）第一次抬起失败，重试已释放：{first.Message}");
        }
        _pending.Remove(key);
        _held.Remove(key);
    }

    private void Drain()
    {
        if (_pending.Count > 0)
            RuntimeExecutionInputContext.ReleaseEach(_pending.ToArray(), ReleasePhysical);
    }

    internal void RecoverPendingReleases()
    {
        lock (_sync) Drain();
    }

    internal void ReleaseExecution(Guid owner)
    {
        lock (_sync)
        {
            if (_held.Count == 0) return;
            var owned = _held.Where(p => p.Value.Owners.Contains(owner))
                .OrderByDescending(p => p.Value.Order).ToArray();
            RuntimeExecutionInputContext.ReleaseEach(owned, p => ReleaseOwner(p.Key, p.Value, owner));
        }
    }

    internal void ReleaseAll()
    {
        lock (_sync)
        {
            if (_held.Count == 0) return;
            var keys = _held.OrderByDescending(p => p.Value.Order).Select(p => p.Key).ToArray();
            RuntimeExecutionInputContext.ReleaseEach(keys, ReleasePhysical);
        }
    }
}
