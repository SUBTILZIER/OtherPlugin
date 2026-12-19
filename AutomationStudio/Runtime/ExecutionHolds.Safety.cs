namespace AutomationStudioWpf.Runtime;

internal sealed partial class ExecutionHolds
{
    private long _inputVersion;
    private bool _completed;

    internal long InputVersion => Interlocked.Read(ref _inputVersion);

    internal void RecordInput()
    {
        for (ExecutionHolds? scope = this; scope != null; scope = scope._parent)
            Interlocked.Increment(ref scope._inputVersion);
    }

    internal bool HoldingInput
    {
        get
        {
            lock (_state) return _state.Active.Values.Any(h => DescendsFrom(h.Owner));
        }
    }

    internal void RejectUnboundedInput(string title) =>
        _state.Guard?.Reject(title, "将持续发送输入或保持按下");

    internal void CheckRepeatedGesture(GraphExecutionPlan plan, GraphRuntimeNode node, int occurrence)
    {
        if (_state.Guard != null &&
            _state.LoopBounds?.Value?.PermitsEntry(plan, node.Id, occurrence) != true)
            _state.Guard.Reject(node.Title, "的执行连线重复进入，无法确认输入会停止");
    }

    // A waiter can start before or after another worker leaves a hold for
    // the join. Observe both orders under the same lock as ownership changes.
    // A live sibling doing a bounded press/release is not a stuck input.
    internal WaitLease? WatchWait(string title) => _state.Guard == null ? null : new(this, title);

    internal sealed class WaitLease(ExecutionHolds scope, string title) : IDisposable
    {
        internal ExecutionHolds Scope => scope;
        internal string Title => title;
        private bool _registered;

        internal void Begin()
        {
            if (_registered) return;
            lock (scope._state)
            {
                if (!scope._state.Active.Values.Any(h => scope.DescendsFrom(h.Owner) ||
                    h.Owner._completed && h.Owner._parent is { } fork && scope.DescendsFrom(fork)))
                {
                    scope._state.Waiting.Add(this);
                    _registered = true;
                    return;
                }
            }
            // Never cancel under _state: callbacks may release devices.
            scope._state.Guard!.Reject(title, "进入无限等待时仍有按键或鼠标按住");
        }

        public void Dispose()
        {
            if (!_registered) return;
            lock (scope._state) scope._state.Waiting.Remove(this);
            _registered = false;
        }
    }

    internal void CompleteBranch()
    {
        if (_state.Guard == null || _parent == null) return;
        WaitLease? conflict;
        lock (_state)
        {
            _completed = true;
            if (!HasOutstanding) return;
            conflict = _state.Waiting.FirstOrDefault(wait => wait.Scope.DescendsFrom(_parent));
        }
        if (conflict != null)
            _state.Guard.Reject(conflict.Title, "并行等待无法汇合，另一分支仍有按键或鼠标按住");
    }
}
