using System.Drawing;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

internal static class ImageInputs
{
    // Never fall back to the whole desktop when a connected rectangle is absent.
    internal static Rectangle? Region(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        if (!context.TryResolveInputRaw(plan, node, WaitInputs.Region, out var raw, out bool linked))
        {
            if (linked) throw new PureNodeEvaluationException($"「{node.Title}」识别区域已连接，但上游没有输出。");
            return null;
        }
        if (raw is not Rectangle { Width: > 0, Height: > 0 } r)
            throw new PureNodeEvaluationException($"「{node.Title}」识别区域需要宽高均为正数的矩形。");
        return r;
    }

    internal static GraphRuntimeNode Resolve(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        int percent = NumericEvaluator.ReadWhole(plan, node, context, WaitInputs.Threshold,
            WaitInputs.ThresholdOrDefault(node.SimilarityThresholdPercent), 1, 100, round: true);
        var resolved = node with { SimilarityThresholdPercent = percent };
        return Region(plan, node, context) is { } r ? resolved with
        {
            UseFindImageRegion = true,
            FindImageRegionX = r.X,
            FindImageRegionY = r.Y,
            FindImageRegionWidth = r.Width,
            FindImageRegionHeight = r.Height
        } : resolved;
    }
}

public sealed partial class GraphRuntimeExecutor
{
    // The image test is one consumer: sample shared pure dependencies only
    // once for both settings. The image action itself is dispatched separately.
    internal static GraphRuntimeNode PreviewImageInputs(GraphExecutionPlan plan, string id, CancellationToken token)
    {
        var node = plan.Index.GetNode(id) ?? throw new InvalidOperationException("节点已删除。");
        using var context = CreateRuntimeContext();
        token.ThrowIfCancellationRequested();
        if (plan.Index.GetNonExecutionInputs(id).FirstOrDefault(i =>
            i.TargetPinName is WaitInputs.Region or WaitInputs.Threshold) is { } input)
            PreviewRoot(plan, input.SourceNodeId, token, context);
        context.BeginDataEvaluation();
        return ImageInputs.Resolve(plan, node, context);
    }
}
