using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Runtime;

public sealed partial class GraphRuntimeExecutor
{
    private NodeExecutionResult ExecuteCall(
        GraphExecutionPlan callerPlan,
        GraphRuntimeNode node,
        RuntimeContext caller,
        string directory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct)
    {
        if (!FlowCall.Resolve(callerPlan, node, assets, out var call, out var error))
            return NodeExecutionResult.Fatal(error);
        if (call.Enter(state.CallStack, node.Title) is { } problem)
            return NodeExecutionResult.Fatal(problem);
        try
        {
            using var child = caller.CreateChild();
            try { child.Variables.Initialize(call.Plan.Variables); }
            catch (FormatException e) { return NodeExecutionResult.Fatal(e.Message); }
            CopyCallInputsToEntry(callerPlan, node, caller, call.Entry, child);
            var result = ExecuteChain(call.Plan, call.Entry.Id, FlowSemantics.Out, child, directory, assets, state, ct, out _);
            if (!result.ContinueExecution) return NodeExecutionResult.Fatal(result.Message);
            if (call.Return != null)
                CopyReturnInputsToCallOutputs(call.Plan, call.Return, child, node, caller);
            string message = $"{call.Label}调用完成：{node.Title}";
            Logger.Info(message);
            return NodeExecutionResult.Ok(message, FlowSemantics.Out);
        }
        finally { state.CallStack.Remove(call.Key); }
    }

    private static void CopyCallInputsToEntry(
        GraphExecutionPlan callerPlan,
        GraphRuntimeNode callNode,
        RuntimeContext callerContext,
        GraphRuntimeNode entryNode,
        RuntimeContext childContext)
    {
        var connectedPins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in callerPlan.Index.GetNonExecutionInputs(callNode.Id))
        {
            string entryPinName = MapParameterPin(input.TargetPinName, callNode.Parameters, entryNode.Parameters, connectedPins);
            connectedPins.Add(entryPinName);
            if (input.TargetPinKind == PinKind.Boolean)
                childContext.Set(entryNode.Id, entryPinName, callerContext.ReadBoolean(callerPlan, callNode, input.TargetPinName, false));
            else if (callerContext.TryResolveConnectionRaw(callerPlan, input, out object value))
                childContext.Set(entryNode.Id, entryPinName, value);
        }

        ApplyCallParameterDefaults(callNode, entryNode, childContext, connectedPins);
        ApplyParameterDefaults(entryNode, childContext, entryNode.Id, connectedPins);
    }

    private static NodeExecutionResult ExecuteFunctionReturn(
        GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        if (context.ParallelAncestors.Count != 0)
            return NodeExecutionResult.Fatal("线程分支不能直接返回父函数。请在「全部完成」或「执行失败」后执行「函数返回」。");
        // Read while the return step owns the evaluation scope. The caller copies
        // these results, not a second random sample, when the chain has ended.
        foreach (var input in plan.Index.GetNonExecutionInputs(node.Id))
        {
            if (input.TargetPinKind == PinKind.Boolean)
                context.Set(node.Id, "__return_" + input.TargetPinName, context.ReadBoolean(plan, node, input.TargetPinName, false));
            else if (context.TryResolveConnectionRaw(plan, input, out object value))
                context.Set(node.Id, "__return_" + input.TargetPinName, value);
        }
        context.Set(node.Id, "__returned", true);
        context.Signal = FlowSemantics.Signal(node.NodeKind);
        return NodeExecutionResult.Ok(string.Empty, null);
    }

    private static void CopyReturnInputsToCallOutputs(
        GraphExecutionPlan assetPlan,
        GraphRuntimeNode returnNode,
        RuntimeContext childContext,
        GraphRuntimeNode callNode,
        RuntimeContext callerContext)
    {
        // Only a genuinely unwired legacy return may be evaluated implicitly.
        // A skipped return (or one inside a fork) does not return for the caller.
        if (childContext.Signal != FlowSignal.Return)
        {
            if (assetPlan.Connections.Any(c => c.TargetNodeId == returnNode.Id && c.TargetPinKind == PinKind.Execution))
            {
                if (returnNode.Parameters.Count == 0 && callNode.OutputParameters.Count == 0) return;
                throw new PureNodeEvaluationException($"「{callNode.Title}」本次路径未执行「函数返回」。请将所有需要返回值的路径接到返回节点。");
            }
            childContext.BeginDataEvaluation();
            ExecuteFunctionReturn(assetPlan, returnNode, childContext);
        }
        var connectedPins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in assetPlan.Index.GetNonExecutionInputs(returnNode.Id))
        {
            connectedPins.Add(input.TargetPinName);
            string callOutputPinName = MapParameterPin(input.TargetPinName, returnNode.Parameters, callNode.OutputParameters, null);
            if (childContext.TryGetRaw(returnNode.Id, "__return_" + input.TargetPinName, out object value))
                callerContext.Set(callNode.Id, callOutputPinName, value);
        }

        ApplyReturnDefaults(returnNode, callNode, callerContext, connectedPins);
    }

    private static string MapParameterPin(
        string sourcePinName,
        IReadOnlyList<GraphRuntimeParameter> sourceParameters,
        IReadOnlyList<GraphRuntimeParameter> targetParameters,
        ISet<string>? alreadyMappedTargetPins)
    {
        if (targetParameters.Any(parameter => string.Equals(parameter.Id, sourcePinName, StringComparison.Ordinal)) &&
            alreadyMappedTargetPins?.Contains(sourcePinName) != true)
            return sourcePinName;

        GraphRuntimeParameter? source = sourceParameters.FirstOrDefault(parameter => string.Equals(parameter.Id, sourcePinName, StringComparison.Ordinal));
        if (source is not null)
        {
            GraphRuntimeParameter? byName = targetParameters.FirstOrDefault(parameter =>
                string.Equals(parameter.Name, source.Name, StringComparison.OrdinalIgnoreCase) &&
                alreadyMappedTargetPins?.Contains(parameter.Id) != true);
            if (byName is not null)
                return byName.Id;
        }

        int sourceIndex = source is null ? -1 : GetParameterIndex(sourceParameters, source);
        if (sourceIndex >= 0 && sourceIndex < targetParameters.Count &&
            alreadyMappedTargetPins?.Contains(targetParameters[sourceIndex].Id) != true)
            return targetParameters[sourceIndex].Id;

        return sourcePinName;
    }

    private static int GetParameterIndex(IReadOnlyList<GraphRuntimeParameter> parameters, GraphRuntimeParameter target)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            if (ReferenceEquals(parameters[i], target) ||
                string.Equals(parameters[i].Id, target.Id, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    private static void ApplyParameterDefaults(
        GraphRuntimeNode parameterNode,
        RuntimeContext context,
        string targetNodeId,
        ISet<string>? skippedPins = null)
    {
        foreach (var parameter in parameterNode.Parameters)
        {
            if (skippedPins?.Contains(parameter.Id) == true)
                continue;
            if (context.TryGetRaw(targetNodeId, parameter.Id, out _))
                continue;

            context.Set(targetNodeId, parameter.Id, ConvertParameterDefault(parameter));
        }
    }

    private static void ApplyCallParameterDefaults(
        GraphRuntimeNode callNode,
        GraphRuntimeNode entryNode,
        RuntimeContext childContext,
        ISet<string> connectedEntryPins)
    {
        var mappedPins = new HashSet<string>(connectedEntryPins, StringComparer.Ordinal);
        foreach (var callParameter in callNode.Parameters)
        {
            string entryPinName = MapParameterPin(callParameter.Id, callNode.Parameters, entryNode.Parameters, mappedPins);
            if (connectedEntryPins.Contains(entryPinName) || childContext.TryGetRaw(entryNode.Id, entryPinName, out _))
                continue;

            childContext.Set(entryNode.Id, entryPinName, ConvertParameterDefault(callParameter));
            mappedPins.Add(entryPinName);
        }
    }

    private static void ApplyReturnDefaults(
        GraphRuntimeNode returnNode,
        GraphRuntimeNode callNode,
        RuntimeContext callerContext,
        ISet<string> connectedReturnPins)
    {
        foreach (var returnParameter in returnNode.Parameters)
        {
            if (connectedReturnPins.Contains(returnParameter.Id))
                continue;

            string callOutputPinName = MapParameterPin(returnParameter.Id, returnNode.Parameters, callNode.OutputParameters, null);
            if (callerContext.TryGetRaw(callNode.Id, callOutputPinName, out _))
                continue;

            var callDefault = callNode.OutputParameters.FirstOrDefault(parameter =>
                string.Equals(parameter.Id, callOutputPinName, StringComparison.Ordinal));
            callerContext.Set(callNode.Id, callOutputPinName, ConvertParameterDefault(callDefault ?? returnParameter));
        }
    }

    private static object ConvertParameterDefault(GraphRuntimeParameter parameter)
    {
        string value = parameter.DefaultValue ?? string.Empty;
        var type = GraphParameterDefinition.PinFor(parameter.Type);
        if (GraphParameterDefinition.UsesVariableParser(type))
        {
            try { return RuntimeVariables.Parse(new(parameter.Name, Type: type, Literal: value)); }
            catch (FormatException e) { throw new PureNodeEvaluationException(e.Message); }
        }
        return parameter.Type switch
        {
            GraphParameterType.Boolean => bool.TryParse(value, out bool boolean) && boolean,
            GraphParameterType.Integer or GraphParameterType.Real =>
                GraphParameterDefinition.TryNumber(parameter.Type, value, out var number) ? number :
                    throw new PureNodeEvaluationException($"参数「{parameter.Name}」的默认数值无效。"),
            _ => value,
        };
    }
}
