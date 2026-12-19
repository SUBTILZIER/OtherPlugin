using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

// Graph IDs alone are insufficient: a script can define several distinct
// events in a single graph, including its main event graph.
internal readonly record struct CallId(NodeKind Kind, string Id);

internal readonly record struct FlowCall(CallId Key, GraphExecutionPlan Plan,
    GraphRuntimeNode Entry, GraphRuntimeNode? Return)
{
    internal const int MaxDepth = 256;
    internal string Label => Key.Kind == NodeKind.FunctionCall ? "函数" : "自定义事件";

    internal static bool Resolve(GraphExecutionPlan caller, GraphRuntimeNode node, RuntimeAssetLibrary assets,
        out FlowCall target, out string error)
    {
        target = default;
        error = string.Empty;
        if (node.NodeKind == NodeKind.FunctionCall)
        {
            if (string.IsNullOrWhiteSpace(node.FunctionId) || !assets.Functions.TryGetValue(node.FunctionId, out var plan))
                error = $"函数不存在：{node.Title}";
            else if (plan.Index.FirstNode(NodeKind.FunctionEntry) is not { } entry ||
                plan.Index.FirstNode(NodeKind.FunctionReturn) is not { } exit)
                error = $"函数结构无效：{node.Title}";
            else target = new(new(node.NodeKind, node.FunctionId), plan, entry, exit);
        }
        else
        {
            var id = node.CustomEventId;
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (assets.CustomEvents.TryGetValue(id, out var evt))
                {
                    if (evt.Plan.Index.GetNode(evt.EntryNodeId) is { NodeKind: NodeKind.CustomEvent } entry &&
                        string.Equals(entry.CustomEventId, id, StringComparison.Ordinal))
                    {
                        target = new(new(node.NodeKind, id), evt.Plan, entry, null);
                        return true;
                    }
                }
                else if (caller.Index.GetCustomEvent(id) is { } local)
                {
                    target = new(new(node.NodeKind, id), caller, local, null);
                    return true;
                }
            }
            error = $"自定义事件不存在：{node.Title}";
        }
        return error.Length == 0;
    }

    internal string? Enter(HashSet<CallId> stack, string title)
    {
        if (stack.Count >= MaxDepth) return $"调用嵌套超过上限 {MaxDepth} 层：{title}";
        return stack.Add(Key) ? null : $"检测到{Label}递归调用：{title}";
    }
}
