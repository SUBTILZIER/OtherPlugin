using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Common;

internal sealed class SetVariableNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.SetVariable;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        if (request.Node.Variable is not { } variable)
            return NodeExecutionResult.Fatal("缺少变量定义。");
        var context = request.Context;
        context.Remove(request.Node.Id, "value");
        bool hasValue = context.TryResolveInputRaw(request.Plan, request.Node, "input", out var input, out var connected);
        if (!hasValue && connected)
            return NodeExecutionResult.Warn($"未写入「{variable.Name}」：上游没有输出。");
        try
        {
            var value = context.Variables.Write(variable, hasValue ? input : null, request.Node.Id);
            context.Set(request.Node.Id, "value", value);
            return NodeExecutionResult.Ok($"已设置{variable.ScopeLabel}变量：{variable.Name}");
        }
        catch (FormatException ex) { return NodeExecutionResult.Fatal(ex.Message); }
    }
}
