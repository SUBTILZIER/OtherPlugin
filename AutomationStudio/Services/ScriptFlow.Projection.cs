using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    private sealed partial class PathAnalysis
    {
        // Traverse execution edges, not the contents of the canvas. This is a
        // conservative slice: enumerate all choices, including worker failures,
        // and expand a dynamic jump once per invocation domain. No data reads.
        private sealed class Slice(GraphExecutionPlan plan)
        {
            internal readonly ILookup<string, GraphRuntimeConnection> Next =
                IterationValidation.ExecutionRoutes(plan).ToLookup(e => e.SourceNodeId);
            internal readonly HashSet<string> Live = new(StringComparer.Ordinal);
            internal readonly HashSet<string> InWorkers = new(StringComparer.Ordinal);
            internal readonly HashSet<(GraphExecutionIndex.JumpFilter Key, bool Worker)> Dynamic = [];
        }

        private readonly Dictionary<GraphExecutionPlan, Slice> _slices = new(ReferenceEqualityComparer.Instance);

        private bool TraceReachable(GraphExecutionPlan main, string start)
        {
            bool sends = false;
            var todo = new Stack<(GraphExecutionPlan Plan, string Id, bool Worker)>();
            todo.Push((main, start, false));
            while (todo.TryPop(out var site))
            {
                var (plan, id, worker) = site;
                if (!_slices.TryGetValue(plan, out var slice))
                    _slices.Add(plan, slice = new(plan));
                if (!(worker ? slice.InWorkers : slice.Live).Add(id) ||
                    plan.Index.GetNode(id) is not { } node) continue;
                if (!node.Disabled)
                {
                    sends |= Sends(plan, node);
                    if (assets != null && node.NodeKind is NodeKind.FunctionCall or NodeKind.CustomEventCall &&
                        FlowCall.Resolve(plan, node, assets, out var call, out _))
                        todo.Push((call.Plan, call.Entry.Id, false));
                    if (node.NodeKind == NodeKind.ToDo && plan.Index.FilterFor(node) is { Exact: false } filter &&
                        slice.Dynamic.Add((filter, worker)))
                    {
                        foreach (var target in plan.Index.PossibleTargets(node)) todo.Push((plan, target.Id, worker));
                    }
                }
                foreach (var edge in slice.Next[id])
                {
                    if (node.Disabled && edge.SourcePinName != FlowSemantics.Out) continue;
                    var entersWorker = node.NodeKind == NodeKind.MultiThread &&
                        edge.SourcePinName.StartsWith("exec_thread_", StringComparison.Ordinal);
                    todo.Push((plan, edge.TargetNodeId, worker || entersWorker));
                }
            }
            return sends;
        }

        private readonly Dictionary<GraphExecutionPlan, HashSet<string>> _neutralGates =
            new(ReferenceEqualityComparer.Instance);

        private bool CanIgnoreGate(Frame frame, GraphRuntimeNode node)
        {
            // The projection cannot hide an observed gate, a long chain or
            // a worker's writes, including deletions of an earlier output.
            if (frame.History != null || frame.Plan.Nodes.Count >= FlowSemantics.MaxChainSteps) return false;
            if (!_neutralGates.TryGetValue(frame.Plan, out var gates))
                _neutralGates.Add(frame.Plan, gates = NeutralGates(frame.Plan));
            return gates.Contains(node.Id);
        }

        private HashSet<string> NeutralGates(GraphExecutionPlan plan)
        {
            // Work backwards from terminating sinks. Every successor must be
            // neutral. A cycle, data consumer, input, wait, jump, control wire
            // or loop signal prevents the projection, even on just one arm.
            var candidates = plan.Nodes.Where(n => n.NodeKind is NodeKind.PrintLog or NodeKind.Delay
                or NodeKind.Reroute or NodeKind.MultiGate or NodeKind.Gate or NodeKind.DoOnce
                or NodeKind.DoN or NodeKind.FlipFlop).ToDictionary(n => n.Id, _ => 0, StringComparer.Ordinal);
            if (read != null)
            {
                candidates.Remove(read.Gate);
                candidates.Remove(read.Consumer);
            }
            if (_slices.TryGetValue(plan, out var slice))
                foreach (var id in slice.InWorkers) candidates.Remove(id);
            else if (plan.Index.FirstNode(NodeKind.MultiThread) != null)
                return []; // No ownership proof: do not elide a potential worker.
            var parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var edge in plan.Connections)
            {
                if (!candidates.ContainsKey(edge.SourceNodeId)) continue;
                candidates[edge.SourceNodeId]++;
                if (edge.SourcePinKind != PinKind.Execution ||
                    edge.TargetPinName is not ("exec_in" or "in")) continue;
                if (!parents.TryGetValue(edge.TargetNodeId, out var list)) parents.Add(edge.TargetNodeId, list = []);
                list.Add(edge.SourceNodeId);
            }
            var result = new HashSet<string>(StringComparer.Ordinal);
            var ready = new Stack<string>(candidates.Where(kv => kv.Value == 0).Select(kv => kv.Key));
            while (ready.TryPop(out var id))
            {
                result.Add(id);
                if (!parents.TryGetValue(id, out var list)) continue;
                foreach (var parent in list)
                    if (--candidates[parent] == 0) ready.Push(parent);
            }
            return result;
        }
    }
}
