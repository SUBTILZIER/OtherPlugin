using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

// Each branch has a separate scope below a common join scope. A child may
// continue a parent's gesture, but may not borrow a sibling's held inputs.
// All mutations and cleanup are serialized by the executor's device gate.
internal sealed partial class ExecutionHolds
{
    private sealed record Hold(ExecutionHolds Owner, Action<RuntimeAdapters> Release, long Order);
    private sealed class State
    {
        internal readonly Dictionary<(bool Keyboard, int Code), Hold> Active = [];
        internal readonly HashSet<(bool Keyboard, int Code)> Unwound = [];
        internal readonly HotkeyInputGuard? Guard = HotkeyInputGuard.Current;
        internal Lazy<LoopBounds?>? LoopBounds;
        internal CancellationTokenSource? RunStop;
        internal InputStateException? Fault;
        internal SemaphoreSlim? PromptLane;
        internal readonly HashSet<WaitLease> Waiting = [];
        internal long Order;
    }

    private readonly State _state;
    private readonly ExecutionHolds? _parent;
    private readonly CancellationToken _branchStop;
    private int _outstanding;

    internal ExecutionHolds() => _state = new();
    private ExecutionHolds(ExecutionHolds parent, CancellationToken branchStop) =>
        (_parent, _state, _branchStop) = (parent, parent._state, branchStop);
    internal ExecutionHolds BeginParallel(CancellationToken? branchStop = null) => new(this, branchStop ?? _branchStop);

    internal void BindCancellation(CancellationTokenSource source) => _state.RunStop = source;
    internal void CancelRun() => _state.RunStop?.Cancel();
    internal InputStateException? Fault => Volatile.Read(ref _state.Fault);

    internal void AbortInput(InputStateException fault)
    {
        if (Interlocked.CompareExchange(ref _state.Fault, fault, null) == null) CancelRun();
    }

    // Serialise a run's prompts through the decision, not just until the
    // window closes. This is separate from device ownership and UI dispatch.
    internal SemaphoreSlim PromptLane =>
        LazyInitializer.EnsureInitialized(ref _state.PromptLane, static () => new SemaphoreSlim(1, 1));

    internal void BindGraph(GraphExecutionPlan plan, RuntimeAssetLibrary assets) =>
        _state.LoopBounds = _state.Guard?.ForGraph(plan, assets);

    internal bool ProvenBackEdge(GraphExecutionPlan plan, string node, int completed) =>
        _state.LoopBounds?.Value?.Permits(plan, node, completed) == true;
    internal bool HasOutstanding => Volatile.Read(ref _outstanding) != 0;
    internal object Identity => _state;
    internal bool AnyHeld => _state.Active.Count != 0;
    internal bool IsHeld(byte code) => _state.Active.ContainsKey((true, code));
    internal bool IsHeld(MouseButton button) => _state.Active.ContainsKey((false, (int)button));
    internal bool Dragging
    {
        get
        {
            lock (_state) return _state.Active.Any(p => !p.Key.Keyboard && DescendsFrom(p.Value.Owner));
        }
    }
    internal bool MayUseDevice => _state.Active.Values.All(hold => DescendsFrom(hold.Owner));
    // Old graphs may have an explicit release on the failure path. Consume
    // exactly that redundant release, never the next legitimate one.
    internal bool AlreadyReleased(string key) => ConsumeRelease((true, KeyboardKeys.PhysicalKey(key)));
    internal bool AlreadyReleased(MouseButton button) => ConsumeRelease((false, (int)button));
    private bool ConsumeRelease((bool, int) key)
    {
        lock (_state) return _state.Unwound.Remove(key);
    }

    private bool Remember((bool, int) id, Action<RuntimeAdapters> release)
    {
        RecordInput();
        lock (_state)
        {
            _state.Unwound.Remove(id);
            if (!_state.Active.TryAdd(id, new Hold(this, release, ++_state.Order))) return false;
            for (ExecutionHolds? scope = this; scope != null; scope = scope._parent) scope._outstanding++;
            return true;
        }
    }

    // The adapter completed the temporary click's UP. Restore the previous
    // hold only if its actual owner survives. A worker may be using a hold
    // borrowed from a live parent, including one transferred by an earlier join.
    internal bool RestoreAfterClick<T>(T physical) where T : notnull
    {
        (bool, int) id = physical switch
        {
            byte key => (true, key),
            MouseButton button => (false, (int)button),
            _ => throw new InvalidOperationException("未知物理输入类型。")
        };
        lock (_state)
        {
            if (!_state.Active.TryGetValue(id, out var hold)) return true;
            for (ExecutionHolds? owner = hold.Owner; owner != null; owner = owner._parent)
            {
                if (!owner._branchStop.IsCancellationRequested) continue;
                hold.Owner.Forget(id, unwound: true);
                return false;
            }
            return true;
        }
    }

    private void Forget((bool, int) id, bool unwound = false)
    {
        RecordInput();
        lock (_state)
        {
            if (!_state.Active.Remove(id, out var hold)) return;
            if (unwound) _state.Unwound.Add(id);
            for (ExecutionHolds? scope = hold.Owner; scope != null; scope = scope._parent) scope._outstanding--;
        }
    }

    internal bool PressKey(string key) =>
        Remember((true, KeyboardKeys.PhysicalKey(key)), a => a.Keyboard.ExecuteKey(key, PressReleaseMode.Release));

    internal void ReleaseKey(string key) => Forget((true, KeyboardKeys.PhysicalKey(key)));

    internal void Button(MouseButton button, PressReleaseMode action, bool wheel = false)
    {
        var id = (false, (int)button);
        if (action == PressReleaseMode.Release) Forget(id);
        if (action == PressReleaseMode.Press)
            Remember(id, a =>
            {
                if (wheel) a.Mouse.ExecuteScroll(ScrollWheelAction.Release, 120, 1, 0, CancellationToken.None);
                else a.Mouse.ExecuteButton(button, PressReleaseMode.Release);
            });
    }

    private bool DescendsFrom(ExecutionHolds ancestor)
    {
        for (ExecutionHolds? scope = this; scope != null; scope = scope._parent)
            if (ReferenceEquals(scope, ancestor)) return true;
        return false;
    }

    // Only after all branches and merges succeed: the caller can now
    // continue a gesture left open intentionally. Never send a new key-down.
    internal void CommitToParent()
    {
        var parent = _parent ?? throw new InvalidOperationException();
        lock (_state)
        {
            foreach (var (key, hold) in _state.Active.Where(p => p.Value.Owner.DescendsFrom(this)).ToArray())
            {
                for (var scope = hold.Owner; scope != parent; scope = scope._parent!)
                    scope._outstanding--;
                _state.Active[key] = hold with { Owner = parent };
            }
        }
    }

    internal void Unwind(RuntimeAdapters adapters, bool mouseOnly = false)
    {
        // Bad drag destinations invalidate inherited mouse holds as well.
        // Failure of a fork itself only rolls back holds created within it.
        var held = _state.Active.Where(pair => mouseOnly
                ? !pair.Key.Keyboard && DescendsFrom(pair.Value.Owner)
                : pair.Value.Owner.DescendsFrom(this))
            .OrderByDescending(pair => pair.Value.Order).ToArray();
        RuntimeExecutionInputContext.ReleaseEach(held, pair =>
        {
            pair.Value.Release(adapters);
            Forget(pair.Key, unwound: true);
        });
    }
}
