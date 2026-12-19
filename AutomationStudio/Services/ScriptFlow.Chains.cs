using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    private sealed partial class PathAnalysis
    {
        // A vertex is one execution site *and its incoming state*. Revisiting
        // DoN with another counter is progress, not an execution cycle.
        private sealed class Vertex(Visit visit, int depth)
        {
            internal readonly Visit Visit = visit;
            internal int Depth = depth;
            internal List<(Vertex Source, bool Sent)>? From;
            internal bool Leaves;
            internal Region? Component;
        }

        private sealed class Region(Vertex entry)
        {
            internal readonly Vertex Entry = entry;
            internal bool Exits, Input, Cyclic;
        }

        // Run() is already an iterative DFS. Use its finishing order and the
        // transpose of this frame's edges for the second pass of Kosaraju.
        // A conditional *before* a closed component is not an exit from it.
        private void CheckCycles(GraphExecutionPlan plan, List<Vertex> finished)
        {
            var stack = new Stack<Vertex>();
            var cycles = new List<Region>();
            for (int i = finished.Count - 1; i >= 0; i--)
            {
                var root = finished[i];
                if (root.Component != null) continue;
                var region = root.Component = new Region(root);
                stack.Push(root);
                while (stack.TryPop(out var node))
                {
                    region.Exits |= node.Leaves;
                    region.Input |= !node.Visit.State.Held.IsZero;
                    if (node.From == null) continue;
                    foreach (var (prior, sent) in node.From)
                    {
                        if (prior.Component is { } earlier)
                        {
                            if (earlier == region)
                            {
                                region.Cyclic = true;
                                region.Input |= sent;
                            }
                            else earlier.Exits = true;
                            continue;
                        }
                        prior.Component = region;
                        stack.Push(prior);
                        region.Cyclic = true;
                        region.Input |= sent;
                    }
                }
                if (region.Cyclic) cycles.Add(region);
            }
            foreach (var region in cycles)
            {
                var source = plan.Index.GetNode(region.Entry.Visit.Id)!;
                if (CheckingStructure && !region.Exits)
                    FailStructure(plan, source, $"「{Label(source)}」所在的执行连线会无限回接，请增加退出条件或使用循环节点。");
                if (!CheckingStructure && region.Input)
                    throw new UnsafePath(Label(source) + "（回接路径可能重复发送输入或保持按下）");
            }
        }

        private void FailStructure(GraphExecutionPlan plan, GraphRuntimeNode node, string message)
        {
            StructuralIssue = new(GraphValidationSeverity.Error, message) { GraphId = plan.GraphId, NodeId = node.Id };
            throw new UnsafePath(message);
        }
    }
}
