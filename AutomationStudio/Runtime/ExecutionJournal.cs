namespace AutomationStudioWpf.Runtime;

internal enum StepState { Running, Completed, Warning, Handled, Failed, Cancelled, Paused, Skipped }

internal sealed record ExecutionStep(
    long RunId,
    string RootGraphId,
    string GraphId,
    string NodeId,
    string Number,
    string Title,
    StepState State,
    string Message,
    string? NextPin,
    TimeSpan Duration)
{
    // Stable even when a loop visits the same node repeatedly or parallel
    // branches complete out of order. An updated step retains its sequence.
    internal long Sequence { get; init; }
    // Display position within this run. Unlike Sequence, this starts at 1
    // for every run and is independent of filtering and journal eviction.
    internal long RunStep { get; init; }
    internal DebugValues? Values { get; init; }
    internal TimeSpan Offset { get; init; }
}

/// <summary>
/// A per-executor, bounded journal, independent of UI lifetimes. Replacing a row when a
/// node completes preserves start order across functions, loops and parallel branches.
/// </summary>
internal sealed class ExecutionJournal
{
    internal const int Capacity = 500;
    private readonly LinkedList<ExecutionStep> _steps = new();
    private readonly object _gate = new();
    private long _runId;
    private long _sequence;
    private long _version;

    internal long Version => Interlocked.Read(ref _version);
    internal Run Begin(string rootGraphId) => new(this, Interlocked.Increment(ref _runId), rootGraphId);

    internal ExecutionStep[] Snapshot()
    {
        lock (_gate) return _steps.ToArray();
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _steps.Clear();
            Interlocked.Increment(ref _version);
        }
    }

    internal sealed class Run(ExecutionJournal owner, long runId, string rootGraphId)
    {
        private long _step;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        internal void Update(LinkedListNode<ExecutionStep>? row, StepState state, DebugValues? values = null)
        {
            if (row is null) return;
            lock (owner._gate)
            {
                if (row.List is null) return;
                row.Value = row.Value with { State = state, Values = values ?? row.Value.Values };
                Interlocked.Increment(ref owner._version);
            }
        }

        internal LinkedListNode<ExecutionStep> Enter(GraphExecutionPlan plan, GraphRuntimeNode node)
        {
            var step = new ExecutionStep(runId, rootGraphId, plan.GraphId, node.Id,
                node.NodeNumber, node.Title, StepState.Running, "", null, TimeSpan.Zero) { Offset = _clock.Elapsed };
            lock (owner._gate)
            {
                if (owner._steps.Count >= Capacity) owner._steps.RemoveFirst();
                var handle = owner._steps.AddLast(step with { Sequence = ++owner._sequence, RunStep = ++_step });
                Interlocked.Increment(ref owner._version);
                return handle;
            }
        }

        internal void Exit(LinkedListNode<ExecutionStep>? row, NodeExecutionResult? result, TimeSpan duration, bool cancelled = false,
            DebugValues? values = null, bool disabled = false)
        {
            if (row is null) return;
            var state = result?.Status switch
            {
                NodeExecutionStatus.Success => StepState.Completed,
                NodeExecutionStatus.HandledFailure => StepState.Handled,
                NodeExecutionStatus.WarnButContinue => StepState.Warning,
                null when cancelled => StepState.Cancelled,
                _ => StepState.Failed,
            };
            string message = result?.Message ?? (cancelled ? "执行已取消" : "节点异常退出");
            if (message.Length > 256) message = message[..256] + "…";
            var completed = row.Value with
            {
                State = disabled && !cancelled ? StepState.Skipped : state,
                Message = message, Duration = duration, NextPin = result?.NextPinName, Values = values ?? row.Value.Values,
            };
            lock (owner._gate)
            {
                if (row.List is null) return;
                row.Value = completed;
                Interlocked.Increment(ref owner._version);
            }
        }
    }
}
