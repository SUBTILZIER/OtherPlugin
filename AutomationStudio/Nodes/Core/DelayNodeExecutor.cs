using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Core;

public sealed class DelayNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.Delay;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        request.Context.Remove(request.Node.Id, "duration_ms");
        int delayMs = NumericEvaluator.ReadWhole(request.Plan, request.Node, request.Context,
            "delay_ms", request.Node.DelayMs, 0, round: true);

        Logger.Info($"延迟：{delayMs}ms");
        CancellationWait.WaitOrThrow(delayMs, request.CancellationToken);
        request.Context.Set(request.Node.Id, "duration_ms", delayMs);
        Logger.Info($"延迟完成：{delayMs}ms");
        return NodeExecutionResult.Ok($"延迟完成：{delayMs}ms");
    }
}
