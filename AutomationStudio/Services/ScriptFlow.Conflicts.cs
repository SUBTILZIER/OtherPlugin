using System.Numerics;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    private sealed partial class PathAnalysis
    {
        private readonly Dictionary<string, int> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<GraphExecutionPlan, ILookup<string, GraphRuntimeConnection>> _routes =
            new(ReferenceEqualityComparer.Instance);

        private BigInteger EntryBit(string id)
        {
            if (!_entries.TryGetValue(id, out int slot)) _entries.Add(id, slot = _entries.Count);
            return BigInteger.One << slot;
        }

        // A fork publishes removals as well as new values. Re-entering A can
        // invalidate the previous output of B even if this visit to A takes a
        // different port. Count a possible delete/write conflict only between
        // shared entries already reached before the fork, in the same frame.
        private bool MayConflict(GraphExecutionPlan plan, BigInteger prior, WorkerHistory first,
            WorkerHistory second)
        {
            var left = first.Actions;
            var right = second.Actions;
            if (left.Count == 0 || right.Count == 0) return false;
            // An unconditional final write of a fixed value cannot conflict
            // with the same final write. A branch that only cleared it has a
            // different terminal and still participates in the conflict.
            string? shared = first.Terminals.Count == 1 && first.Terminals.SetEquals(second.Terminals)
                ? first.Terminals.First() : null;
            if (shared != null && (plan.Index.GetNode(shared)?.NodeKind is not (NodeKind.Delay or NodeKind.PrintLog) ||
                plan.Index.GetNonExecutionInputs(shared).Any())) shared = null;
            if (left.Any(id => id != shared && right.Contains(id))) return true;
            if (prior.IsZero) return false;
            bool Previous(string id) => id != shared && plan.Index.IsJoin(id) && !(prior & EntryBit(id)).IsZero;
            var a = left.Where(Previous).ToHashSet(StringComparer.Ordinal);
            if (a.Count == 0) return false;
            var b = right.Where(Previous).ToHashSet(StringComparer.Ordinal);
            if (b.Count == 0) return false;
            if (!_routes.TryGetValue(plan, out var routes))
                _routes.Add(plan, routes = IterationValidation.ExecutionRoutes(plan).ToLookup(e => e.SourceNodeId));
            return Reaches(a, b) || Reaches(b, a);

            bool Reaches(HashSet<string> from, HashSet<string> targets)
            {
                var stack = new Stack<string>(from);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                while (stack.TryPop(out var id))
                {
                    if (!seen.Add(id)) continue;
                    Charge();
                    if (targets.Contains(id)) return true;
                    if (plan.Index.GetNode(id) is { NodeKind: NodeKind.ToDo, Disabled: false } jump &&
                        plan.Index.StaticJump(jump) == null) return true;
                    foreach (var edge in routes[id])
                        if (!plan.Index.IsJoin(edge.TargetNodeId) || Previous(edge.TargetNodeId))
                            stack.Push(edge.TargetNodeId);
                }
                return false;
            }
        }
    }
}
