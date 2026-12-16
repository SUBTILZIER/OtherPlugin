using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Debug;

public sealed class PrintLogNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.PrintLog;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        if (!request.Context.TryResolveStringInput(request.Plan, request.Node, "message", out string message, out bool hasConnection))
        {
            if (hasConnection)
            {
                Logger.Warn("打印日志：消息输入已连接，但上游没有输出。继续执行。");
                return NodeExecutionResult.Warn($"打印日志未执行：{request.Node.Title} 上游消息缺失");
            }

            message = request.Node.PrintLogMessage ?? string.Empty;
        }

        Logger.Print(message);
        return NodeExecutionResult.Ok($"已输出：{message}");
    }
}
