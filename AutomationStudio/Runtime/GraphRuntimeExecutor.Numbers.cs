using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

public sealed partial class GraphRuntimeExecutor
{
    /// <summary>Preview is deliberately restricted to data tools, pure arithmetic and data
    /// reroutes. No registry, input adapter, script context or screenshot is used.</summary>
    internal static object[] PreviewNumbers(GraphExecutionPlan plan, string id, int count, CancellationToken token) =>
        PreviewNumbers(plan, id, count, token, out _);

    internal static object[] PreviewNumbers(GraphExecutionPlan plan, string id, int count, CancellationToken token, out bool initial)
    {
        if (count is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(count));
        using var context = CreateRuntimeContext();
        var root = PreviewRoot(plan, id, token, context);
        object[] result = new object[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            context.Samples.Clear();
            context.BeginDataEvaluation();
            if (!EvaluatePureNode(plan, root, context) || !context.TryGetRaw(id, "value", out result[i]))
                throw new InvalidOperationException("未得到计算结果。");
        }
        initial = context.UsedInitialVariable;
        return result;
    }

    internal static IReadOnlyDictionary<string, object> PreviewTool(GraphExecutionPlan plan, string id, CancellationToken token) =>
        PreviewTool(plan, id, token, out _);

    internal static IReadOnlyDictionary<string, object> PreviewTool(GraphExecutionPlan plan, string id,
        CancellationToken token, out bool initial)
    {
        using var context = CreateRuntimeContext();
        var root = PreviewRoot(plan, id, token, context);
        context.BeginDataEvaluation();
        if (!EvaluatePureNode(plan, root, context)) throw new InvalidOperationException("未得到计算结果。");
        initial = context.UsedInitialVariable;
        return context.GetNodeOutputs(id).Where(p => !p.Key.StartsWith("__", StringComparison.Ordinal))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
    }

    private static GraphRuntimeNode PreviewRoot(GraphExecutionPlan plan, string id, CancellationToken token, RuntimeContext context)
    {
        var root = plan.Index.GetNode(id) ?? throw new InvalidOperationException("节点已删除。");
        // Check when read, not by flooding all wires. The inactive side of
        // Select may legitimately depend on an unrun action.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        context.PreviewRead = Check;
        Check(root.Id);
        return root;

        void Check(string sourceId)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(sourceId)) return;
            var current = plan.Index.GetNode(sourceId) ?? throw new InvalidOperationException("上游节点不存在。");
            if (seen.Count > 128) throw new InvalidOperationException("预览最多计算 128 个相关节点。");
            if (current.NodeKind == NodeKind.GetVariable && current.Variable is { } reference)
            {
                context.UsedInitialVariable = true;
                if (Services.VariableDefinitions.Find(plan.Variables, reference) is { } declaration)
                    context.Variables.Initialize([declaration]);
            }
            if (!NodeTraits.IsPure(current.NodeKind) &&
                !(current.NodeKind == NodeKind.Reroute && current.RoutedKind != PinKind.Execution))
                throw new InvalidOperationException($"需要「{current.Title}」的运行值，请试跑流程。");
        }
    }
}
