using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

// Calls and workers have a fresh set of blocks. A Sequence child, a loop
// body or a returning jump stays in the same invocation until it unwinds.
internal sealed class FlowFrames
{
    internal const int MaxDepth = 64;
    internal const int MaxParallelDepth = 32;
    private readonly HashSet<string> _loops = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sequences = new(StringComparer.Ordinal);
    internal bool InsideLoop => _loops.Count != 0;

    internal static string? ParallelError(GraphRuntimeNode node, IReadOnlySet<string>? ancestors) =>
        ancestors != null && (ancestors.Contains(node.Id) || ancestors.Count >= MaxParallelDepth)
            ? $"「{node.Title}」并行分支回接自身或嵌套超过 {MaxParallelDepth} 层。重复执行请从「全部完成」后进入循环。"
            : null;

    private HashSet<string> Stack(GraphRuntimeNode node) =>
        node.NodeKind == NodeKind.Sequence ? _sequences : _loops;

    internal string? Enter(GraphRuntimeNode node)
    {
        var active = Stack(node);
        if (active.Count < MaxDepth && active.Add(node.Id)) return null;
        return node.NodeKind == NodeKind.Sequence
            ? $"顺序执行重复进入或嵌套超过 {MaxDepth} 层，请勿将步骤接回同一节点。"
            : $"「{node.Title}」重复进入或循环嵌套过深。循环体结束后会自动进入下一轮，请勿回连循环入口。";
    }

    internal void Leave(GraphRuntimeNode node) => Stack(node).Remove(node.Id);
}

// Reference the actual graph index: node IDs are local to a graph, and a
// concatenated ID string (or a hash of a plan) is not an identity.
internal readonly record struct ReturnJump(GraphExecutionIndex Graph, string From, string To)
{
    internal const int MaxDepth = 256;
    internal string? Enter(HashSet<ReturnJump> jumps)
    {
        if (jumps.Count >= MaxDepth) return $"执行失败：ToDo 返回跳转嵌套超过安全上限 {MaxDepth}，已停止。";
        if (jumps.Add(this)) return null;
        var target = Graph.GetNode(To)!;
        return $"执行失败：检测到 ToDo 返回跳转环路：{Graph.GetNode(From)!.Title} -> {target.Title} {target.NodeNumber}。";
    }
}
