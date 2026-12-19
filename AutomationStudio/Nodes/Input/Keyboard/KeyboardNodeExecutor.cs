using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes.Input;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Input.Keyboard;

public sealed class KeyboardNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.Keyboard;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Node.Key))
        {
            request.Context.Set(request.Node.Id, "result", false);
            Logger.Warn("键盘：未设置按键，跳过并继续执行。");
            return NodeExecutionResult.Warn($"已跳过节点：{request.Node.Title} 缺少按键");
        }

        if (KeyboardKeys.Canonical(request.Node.Key) is not { } key)
            return NodeExecutionResult.Fatal($"键盘：不支持的按键「{request.Node.Key}」。");

        int interval = Math.Max(1, request.Node.TriggerIntervalMs);
        Logger.Info($"键盘：{key} {request.Node.OperationMode}，触发 {TriggerRepeatRunner.CountLabel(request.Node.TriggerCount)}，间隔 {interval}ms");
        TriggerRepeatRunner.Run(
            request,
            interval,
            () =>
            {
                if (request.Node.OperationMode == PressReleaseMode.Click)
                    request.Adapters.Keyboard.ExecuteKey(key, PressReleaseMode.Click);
                else
                    KeyChordNodeExecutor.ExecuteChord(request, [key], request.Node.OperationMode);
            });

        request.Context.Set(request.Node.Id, "result", true);
        string action = request.Node.OperationMode switch
        {
            PressReleaseMode.Click => "点击",
            PressReleaseMode.Press => "按下",
            _ => "抬起"
        };
        return NodeExecutionResult.Ok($"已向前台发送 {key} · {action}，触发 {TriggerRepeatRunner.CountLabel(request.Node.TriggerCount)}");
    }
}
