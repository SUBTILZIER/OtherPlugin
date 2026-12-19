using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

// Each branch has a separate scope below a common join scope. A child may
// continue a parent's gesture, but may not borrow a sibling's held inputs.
// All mutations and cleanup are serialized by the executor's device gate.
internal sealed class ExecutionHolds
{
    private sealed record Hold(ExecutionHolds Owner, Action<RuntimeAdapters> Release, long Order);
    private sealed class State
    {
        internal readonly Dictionary<(bool Keyboard, int Code), Hold> Active = [];
        internal readonly HashSet<(bool Keyboard, int Code)> Unwound = [];
        internal long Order;
    }

    private readonly State _state;
    private readonly ExecutionHolds? _parent;
    private int _outstanding;

    internal ExecutionHolds() => _state = new();
    private ExecutionHolds(ExecutionHolds parent) => (_parent, _state) = (parent, parent._state);
    internal ExecutionHolds BeginParallel() => new(this);
    internal bool HasOutstanding => Volatile.Read(ref _outstanding) != 0;
    internal object Identity => _state;
    internal bool AnyHeld => _state.Active.Count != 0;
    internal bool IsHeld(byte code) => _state.Active.ContainsKey((true, code));
    internal bool IsHeld(MouseButton button) => _state.Active.ContainsKey((false, (int)button));
    internal bool Dragging => _state.Active.Keys.Any(key => !key.Keyboard);
    internal bool MayUseDevice => _state.Active.Values.All(hold => DescendsFrom(hold.Owner));
    // Old graphs may have an explicit release on the failure path. Consume
    // exactly that redundant release, never the next legitimate one.
    internal bool AlreadyReleased(string key) => _state.Unwound.Remove((true, KeyboardKeys.PhysicalKey(key)));
    internal bool AlreadyReleased(MouseButton button) => _state.Unwound.Remove((false, (int)button));

    private bool Remember((bool, int) id, Action<RuntimeAdapters> release)
    {
        _state.Unwound.Remove(id);
        if (!_state.Active.TryAdd(id, new Hold(this, release, ++_state.Order))) return false;
        for (ExecutionHolds? scope = this; scope != null; scope = scope._parent) scope._outstanding++;
        return true;
    }

    private void Forget((bool, int) id)
    {
        if (!_state.Active.Remove(id, out var hold)) return;
        for (ExecutionHolds? scope = hold.Owner; scope != null; scope = scope._parent) scope._outstanding--;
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
        foreach (var (key, hold) in _state.Active.Where(p => p.Value.Owner.DescendsFrom(this)).ToArray())
        {
            for (var scope = hold.Owner; scope != parent; scope = scope._parent!)
                scope._outstanding--;
            _state.Active[key] = hold with { Owner = parent };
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
            Forget(pair.Key);
            _state.Unwound.Add(pair.Key);
        });
    }
}
