using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes;

namespace AutomationStudioWpf.Runtime;

public sealed partial class GraphRuntimeExecutor
{
    private void StoreStandardExecutionOutputs(GraphRuntimeNode node, NodeExecutionResult result, RuntimeContext context)
    {
        context.Set(node.Id, "__executed", true);
        context.Set(node.Id, "__status", result.Status.ToString());
        context.Set(node.Id, "__success", result.Status == NodeExecutionStatus.Success);
        context.Set(node.Id, "__handled_failure", result.Status == NodeExecutionStatus.HandledFailure);
        context.Set(node.Id, "__message", result.Message);
        context.Set(node.Id, "__next_pin", result.NextPinName ?? string.Empty);

        if (HasOutputPin(node.NodeKind, "result") && !context.TryGetRaw(node.Id, "result", out _))
            context.Set(node.Id, "result", result.Status == NodeExecutionStatus.Success);
    }

    private bool HasOutputPin(NodeKind nodeKind, string pinName)
    {
        return _nodeRegistry.TryGetDefinition(nodeKind, out INodeDefinition definition) &&
               definition.Pins.Any(pin =>
                   pin.Direction == PinDirection.Output &&
                   pin.Kind != PinKind.Execution &&
                   string.Equals(pin.Name, pinName, StringComparison.Ordinal));
    }

    // Per-step status, timing and pin values belong exclusively to the
    // ExecutionJournal. Keep one actionable diagnostic even when the executor
    // only returns a failure and does not call Logger.Error itself.
    private static void ReportNodeProblem(GraphRuntimeNode node, NodeExecutionResult result, Logger.NodeLogScope messages)
    {
        if (result.Status == NodeExecutionStatus.Success) return;
        bool failure = result.Status is NodeExecutionStatus.FatalStop or NodeExecutionStatus.HandledFailure;
        if (messages.Reported(failure)) return;
        string message = $"{NodeLogLabel(node)}：{result.Message}";
        if (failure) Logger.Error(message);
        else Logger.Warn(message);
    }

    private static string NodeLogLabel(GraphRuntimeNode node)
    {
        return string.IsNullOrWhiteSpace(node.NodeNumber)
            ? node.Title
            : $"{node.Title} {node.NodeNumber}";
    }

    private static string FormatRuntimeOutputKey(GraphExecutionPlan plan, string key)
    {
        int separator = key.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator == key.Length - 1)
            return key;

        string nodeId = key[..separator];
        string pinName = key[(separator + 1)..];
        GraphRuntimeNode? node = plan.Index.GetNode(nodeId);
        return node is null ? key : $"{NodeLogLabel(node)}.{pinName}";
    }
}
