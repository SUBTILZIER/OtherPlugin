using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    private sealed partial class PathAnalysis
    {
        private readonly Dictionary<GraphExecutionPlan, HashSet<string>> _neutralGates =
            new(ReferenceEqualityComparer.Instance);

        private bool CanIgnoreGate(Frame frame, GraphRuntimeNode node)
        {
            // Only the safety projection may merge histories. Real execution,
            // data observations and fork conflicts still need all state.
            if (CheckingStructure && read == null || frame.History != null || node.Id == read?.Gate ||
                frame.Plan.Index.FirstNode(NodeKind.MultiThread) != null) return false;
            if (!_neutralGates.TryGetValue(frame.Plan, out var gates))
                _neutralGates.Add(frame.Plan, gates = NeutralGates(frame.Plan));
            return gates.Contains(node.Id);
        }

        private static HashSet<string> NeutralGates(GraphExecutionPlan plan)
        {
            // Work backwards from terminating sinks. Every successor must be
            // neutral. A cycle, data consumer, input, wait, jump, control wire
            // or loop signal prevents the projection, even on just one arm.
            var candidates = plan.Nodes.Where(n => n.NodeKind is NodeKind.PrintLog or NodeKind.Delay
                or NodeKind.Reroute or NodeKind.MultiGate or NodeKind.Gate or NodeKind.DoOnce
                or NodeKind.DoN or NodeKind.FlipFlop).ToDictionary(n => n.Id, _ => 0, StringComparer.Ordinal);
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
