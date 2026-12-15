using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

internal sealed record DebugLaunch(bool PauseAtEntry = false, string? GraphId = null, string? NodeId = null);
internal sealed record DebugLocation(string GraphId, string NodeId, string Title, string Number);

/// <summary>Per manual run, never shared with global hotkeys. Cooperative stops
/// happen at node boundaries, not while a device lock is held. Each parallel
/// branch has its own wait handle so one step cannot release all branches.</summary>
internal sealed class ManualDebugSession(DebugLaunch launch)
{
    private sealed record Waiter(DebugLocation Location, ManualResetEventSlim Ready);
    private readonly object _gate = new();
    private readonly LinkedList<Waiter> _pending = [];
    private bool _pause = launch.PauseAtEntry;

    public DebugLaunch Launch { get; } = launch;
    public DebugLocation? Current { get { lock (_gate) return _pending.First?.Value.Location; } }
    public bool PausePending { get { lock (_gate) return _pause; } }
    public void Pause() { lock (_gate) _pause = true; }
    public void Resume()
    {
        lock (_gate)
        {
            _pause = false;
            while (_pending.First is { } next)
            {
                _pending.RemoveFirst();
                next.Value.Ready.Set();
            }
        }
    }

    public void Step()
    {
        lock (_gate)
        {
            _pause = true;
            if (_pending.First is not { } next) return;
            _pending.RemoveFirst();
            next.Value.Ready.Set();
        }
    }

    public void Before(GraphExecutionPlan plan, GraphRuntimeNode node, Action onPaused, CancellationToken ct)
    {
        if (node.Disabled || node.NodeKind is NodeKind.Reroute or NodeKind.FunctionEntry or NodeKind.CustomEvent)
            return;
        LinkedListNode<Waiter> queued;
        lock (_gate)
        {
            if (!_pause && !node.Breakpoint) return;
            _pause = true;
            var position = new DebugLocation(plan.GraphId, node.Id, node.Title, node.NodeNumber);
            queued = _pending.AddLast(new Waiter(position, new ManualResetEventSlim()));
        }
        try
        {
            onPaused();
            queued.Value.Ready.Wait(ct);
        }
        finally
        {
            lock (_gate)
            {
                if (queued.List is not null) _pending.Remove(queued);
                queued.Value.Ready.Dispose();
            }
        }
        ct.ThrowIfCancellationRequested();
    }

    // Starting in the middle of a graph never imports values from a previous
    // run. Reject missing upstream execution results rather than reusing them.
    internal static string? ValidateEntry(GraphExecutionPlan plan, DebugLaunch launch)
    {
        if (launch.NodeId is null) return null;
        if (launch.GraphId != plan.GraphId || plan.Index.GetNode(launch.NodeId) is not { } first ||
            first.Disabled || NodeTraits.IsPure(first.NodeKind) ||
            first.NodeKind is NodeKind.Start or NodeKind.CustomEvent or NodeKind.Reroute or NodeKind.FunctionEntry)
            return "请选择主事件图的一个可执行节点。";
        var outgoing = plan.Connections.Where(c => c.SourcePinKind == PinKind.Execution)
            .ToLookup(c => c.SourceNodeId, c => c.TargetNodeId);
        HashSet<string> reachable = [];
        var work = new Queue<string>();
        work.Enqueue(first.Id);
        while (work.TryDequeue(out var id))
        {
            if (!reachable.Add(id)) continue;
            foreach (var target in outgoing[id]) work.Enqueue(target);
        }
        foreach (var id in reachable)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var inputs = new Queue<GraphRuntimeConnection>(plan.Index.GetNonExecutionInputs(id));
            while (inputs.TryDequeue(out var input))
            {
                if (!seen.Add(input.SourceNodeId)) continue;
                var source = plan.Index.GetNode(input.SourceNodeId);
                if (source is not null && (source.NodeKind == NodeKind.Reroute || NodeTraits.IsPure(source.NodeKind)))
                {
                    foreach (var prior in plan.Index.GetNonExecutionInputs(source.Id)) inputs.Enqueue(prior);
                    continue;
                }
                if (id == first.Id || source is null || source.Disabled || !reachable.Contains(source.Id))
                    return $"缺少上游「{source?.Title ?? input.SourceNodeId}」的输出，请从更早的节点运行。";
            }
        }
        return null;
    }
}
