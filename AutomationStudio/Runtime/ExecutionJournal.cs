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
    internal bool PendingLoop { get; init; }
    internal int? Iteration { get; init; }
    internal LoopExitReason? LoopExit { get; init; }
    internal DebugValues? Values { get; init; }
    // Actual incoming edge, including step outputs and reset/toggle entrances.
    // No reference to the graph, UI or runtime context is retained.
    internal GraphRuntimeConnection? ArrivedBy { get; init; }
    internal TimeSpan Offset { get; init; }
}

/// <summary>
/// A per-executor, bounded journal, independent of UI lifetimes. Replacing a row when a
/// node completes preserves start order across functions, loops and parallel branches.
/// </summary>
internal sealed class ExecutionJournal
{
    internal const int Capacity = 500;
    private int _limit = Capacity;
    private long _dropped;

    internal int Limit
    {
        get { lock (_gate) return _limit; }
        set
        {
            int limit = NormalizeLimit(value);
            lock (_gate)
            {
                if (limit == _limit) return;
                _limit = limit;
                Trim();
                Interlocked.Increment(ref _version);
            }
        }
    }

    internal long Dropped { get { lock (_gate) return _dropped; } }
    internal static int NormalizeLimit(int limit) => limit is 500 or 2000 or 5000 or 10000 ? limit : 2000;

    private void Trim()
    {
        while (_steps.Count > _limit)
        {
            // Ordinary rows age from entry. A loop's last condition is only
            // known at exit, so it joins the eviction queue then. The visible
            // order and original step numbers never change.
            if (_eviction.TryDequeue(out var oldest)) _steps.Remove(oldest);
            else _steps.RemoveFirst();
            _dropped++;
        }
    }
    private readonly LinkedList<ExecutionStep> _steps = new();
    private readonly Queue<LinkedListNode<ExecutionStep>> _eviction = new();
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
            _eviction.Clear();
            _dropped = 0;
            Interlocked.Increment(ref _version);
        }
    }

    internal sealed class Run(ExecutionJournal owner, long runId, string rootGraphId)
    {
        private long _step;
        private long _sampleOrder;
        internal long NextSampleOrder() => Interlocked.Increment(ref _sampleOrder);
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        internal void Progress(LinkedListNode<ExecutionStep>? row, string message)
        {
            if (row == null) return;
            lock (owner._gate)
            {
                if (row.List == null || row.Value.State != StepState.Running) return;
                row.Value = row.Value with { Message = message };
                Interlocked.Increment(ref owner._version);
            }
        }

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

        internal LinkedListNode<ExecutionStep> Enter(GraphExecutionPlan plan, GraphRuntimeNode node,
            GraphRuntimeConnection? incoming = null, int? iteration = null)
        {
            var step = new ExecutionStep(runId, rootGraphId, plan.GraphId, node.Id,
                node.NodeNumber, node.Title, StepState.Running, "", null, TimeSpan.Zero)
                { Offset = _clock.Elapsed, ArrivedBy = incoming, Iteration = iteration,
                  PendingLoop = GraphCore.IterationCatalog.IsLoop(node.NodeKind) };
            lock (owner._gate)
            {
                var handle = owner._steps.AddLast(step with { Sequence = ++owner._sequence, RunStep = ++_step });
                if (!step.PendingLoop) owner._eviction.Enqueue(handle);
                owner.Trim();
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
            if (cancelled && result == null && row.Value.Message.Length > 0)
                message += " · " + row.Value.Message;
            if (message.Length > 256) message = message[..256] + "…";
            var completed = row.Value with
            {
                State = disabled && !cancelled ? StepState.Skipped : state,
                LoopExit = result?.LoopExit,
                Message = message, Duration = duration, NextPin = result?.NextPinName, Values = values ?? row.Value.Values,
            };
            lock (owner._gate)
            {
                if (row.List is null) return;
                if (row.Value.PendingLoop) owner._eviction.Enqueue(row);
                row.Value = completed with { PendingLoop = false };
                Interlocked.Increment(ref owner._version);
            }
        }
    }
}
