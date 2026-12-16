using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Same range and scope rules for F7 and the runtime preflight.
/// Never evaluate a random draw or run an upstream operation to validate it.</summary>
internal static class IterationValidation
{
    internal static void Check(GraphExecutionPlan plan, NumericInputAnalysis analysis, ICollection<GraphValidationIssue> issues)
    {
        foreach (var node in plan.Nodes.Where(n => !n.Disabled && IterationCatalog.IsControl(n.NodeKind)))
        {
            try
            {
                if (node.NodeKind == NodeKind.ForRange)
                {
                    double? Get(string key) => analysis.Literal(node, key);
                    if (Get("step") == 0) throw new FormatException("步长不能为 0。正数递增，负数递减。");
                    if (Get("first_index") is { } a && Get("last_index") is { } b && Get("step") is { } d &&
                        IterationCatalog.Count((int)a, (int)b, (int)d) > IterationCatalog.Maximum)
                        throw new FormatException($"单次范围循环上限为 {IterationCatalog.Maximum} 次。");
                }
                if (node.NodeKind == NodeKind.ForEachLoop && !plan.Index.HasInputConnection(node.Id, "items"))
                    _ = ArrayValue.Parse(node.ArrayKind ?? PinKind.StringArray, node.ValueInputs?.GetValueOrDefault("items") ?? "[]");
            }
            catch (FormatException e) { Add(node, e.Message); }
        }
        foreach (var wire in plan.Connections.Where(c => c.SourcePinKind == PinKind.Array && ArrayKinds.IsTyped(c.TargetPinKind)))
        {
            var type = plan.Index.GetNode(wire.SourceNodeId)?.NodeKind switch
            {
                NodeKind.TextSplit => PinKind.StringArray,
                NodeKind.FindImage when wire.SourcePinName == "matches" => PinKind.PointArray,
                _ => PinKind.Array
            };
            if (type != PinKind.Array && type != wire.TargetPinKind && plan.Index.GetNode(wire.TargetNodeId) is { } consumer)
                Add(consumer, $"这里需要{VariableBinding.TypeLabel(wire.TargetPinKind)}，但连线给出的是{VariableBinding.TypeLabel(type)}。");
        }

        var markers = plan.Nodes.Where(n => n.NodeKind is NodeKind.LoopBreak or NodeKind.LoopContinue).ToArray();
        if (markers.Length == 0) return;
        var execution = plan.Connections.Where(c => c.SourcePinKind == PinKind.Execution)
            .ToLookup(c => c.SourceNodeId, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var loop in plan.Nodes.Where(n => IterationCatalog.IsLoop(n.NodeKind)))
            if (plan.Index.GetExecutionConnection(loop.Id, "exec_loop_body") is { } first) queue.Enqueue(first.TargetNodeId);
        while (queue.TryDequeue(out string? id))
        {
            if (!visited.Add(id)) continue;
            foreach (var edge in execution[id])
            {
                if (edge.SourcePinName.StartsWith("exec_thread_", StringComparison.Ordinal)) continue;
                queue.Enqueue(edge.TargetNodeId);
            }
        }
        foreach (var marker in markers)
            if (!visited.Contains(marker.Id)) Add(marker, "请连接在当前图表的循环体内，不能接在循环的「完成」之后。");

        void Add(GraphRuntimeNode n, string message) =>
            issues.Add(new(GraphValidationSeverity.Error, $"「{n.Title}」{message}") { NodeId = n.Id });
    }
}
