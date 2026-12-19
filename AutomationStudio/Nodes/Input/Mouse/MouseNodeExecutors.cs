using System.Drawing;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes.Input;
using AutomationStudioWpf.Runtime;
using MouseButton = AutomationStudioWpf.Graph.MouseButton;

namespace AutomationStudioWpf.Nodes.Input.Mouse;

public sealed class MouseClickNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.MouseClick;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        GraphRuntimeNode node = request.Node;
        bool releasing = node.OperationMode == PressReleaseMode.Release;
        if (releasing)
        {
            bool alreadyUp = false;
            request.Gesture(() => alreadyUp = request.Context.Holds.AlreadyReleased(node.MouseButton));
            if (alreadyUp)
            {
                request.Context.Set(node.Id, "result", true);
                return NodeExecutionResult.Ok("失败分支已抬起该鼠标键。");
            }
        }

        NodeExecutionResult MissingPosition(string reason, bool invalid = false)
        {
            request.Context.Set(node.Id, "result", false);
            bool released = false;
            request.Gesture(() =>
            {
                if (!request.Context.Holds.Dragging) return;
                request.Context.Holds.Unwind(request.Adapters, mouseOnly: true);
                released = true;
            });
            if (released) return NodeExecutionResult.Fatal($"{node.Title}：{reason}，已在当前位置抬起本次按住的鼠标键并停止拖动。");
            if (invalid) return NodeExecutionResult.Fatal($"{node.Title}：{reason}");
            Logger.Warn($"{node.Title}：{reason}，跳过点击，继续执行。");
            return NodeExecutionResult.Warn($"已跳过节点：{node.Title} {reason}");
        }
        Point point;
        try
        {
            if (!request.Context.TryResolvePointInput(request.Plan, node, "position", out point, out bool connected))
            {
                if (connected) return MissingPosition("上游坐标缺失");
                if (!node.HasManualPosition) return MissingPosition("缺少点击位置");
                if (!PixelCoordinates.TryCreate(node.PositionX, node.PositionY, out point))
                    return MissingPosition(PixelCoordinates.Error, invalid: true);
            }
        }
        catch (PureNodeEvaluationException e) { return MissingPosition(e.Message, invalid: true); }

        string buttonLabel = node.MouseButton switch
        {
            MouseButton.Left => "左键",
            MouseButton.Right => "右键",
            MouseButton.Middle => "中键",
            MouseButton.XButton1 => "侧键1",
            MouseButton.XButton2 => "侧键2",
            _ => "左键",
        };
        string modeLabel = node.OperationMode switch
        {
            PressReleaseMode.Press => "按下",
            PressReleaseMode.Release => "抬起",
            PressReleaseMode.Click => "点击",
            _ => "点击",
        };

        int interval = Math.Max(1, node.TriggerIntervalMs);
        Logger.Info($"鼠标点击：{buttonLabel} {modeLabel} ({point.X},{point.Y})，触发 {TriggerRepeatRunner.CountLabel(node.TriggerCount)}，间隔 {interval}ms");
        TriggerRepeatRunner.Run(request, interval, () =>
            {
                request.MovePointer(point);
                request.CancellationToken.ThrowIfCancellationRequested();
                request.Adapters.Mouse.ExecuteButton(node.MouseButton, node.OperationMode);
                request.Context.Holds.Button(node.MouseButton, node.OperationMode);
            }, $" · ({point.X},{point.Y})");

        request.Context.Set(node.Id, "result", true);
        return NodeExecutionResult.Ok($"鼠标{buttonLabel}{modeLabel}：({point.X},{point.Y})，触发 {TriggerRepeatRunner.CountLabel(node.TriggerCount)}");
    }
}

public sealed class MouseMoveNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.MouseMove;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        GraphRuntimeNode node = request.Node;
        NodeExecutionResult Missing(string reason, bool invalid = false)
        {
            request.Context.Set(node.Id, "result", false);
            if (request.Context.Holds.Dragging)
            {
                request.Context.Holds.Unwind(request.Adapters, mouseOnly: true);
                return NodeExecutionResult.Fatal($"{node.Title}：{reason}，已在当前位置抬起鼠标并停止拖动。");
            }
            if (invalid) return NodeExecutionResult.Fatal($"{node.Title}：{reason}");
            return NodeExecutionResult.Warn($"已跳过节点：{node.Title} {reason}");
        }
        Point point;
        bool hasPositionInput, hasConnection;
        try { hasPositionInput = request.Context.TryResolvePointInput(request.Plan, node, "position", out point, out hasConnection); }
        catch (PureNodeEvaluationException e) { return Missing(e.Message, invalid: true); }
        if (hasConnection && !hasPositionInput)
        {
            return Missing("上游坐标缺失");
        }

        if (!hasConnection)
        {
            if (!node.HasManualPosition)
            {
                return Missing("缺少目标位置");
            }

            if (!PixelCoordinates.TryCreate(node.PositionX, node.PositionY, out point))
                return Missing(PixelCoordinates.Error, invalid: true);
        }

        Logger.Info($"鼠标移动：({point.X},{point.Y})");
        request.MovePointer(point);
        request.Context.Set(node.Id, "result", true);
        request.Context.Set(node.Id, "position", point);
        return NodeExecutionResult.Ok($"移动完成：{node.Title} -> ({point.X},{point.Y})");
    }
}

public sealed class ScrollWheelNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.ScrollWheel;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        GraphRuntimeNode node = request.Node;
        int speed = node.ScrollSpeed > 0 ? node.ScrollSpeed : 120;
        int interval = node.ScrollInterval > 0 ? node.ScrollInterval : 100;
        int duration = node.ScrollDuration >= 0 ? node.ScrollDuration : 1000;

        if (node.ScrollSpeed <= 0)
            Logger.Warn("滚轮节点：滚动速度无效，将使用默认值 120。");

        Logger.Info($"滚轮：{node.ScrollAction}");
        if (node.ScrollAction is ScrollWheelAction.ScrollForward or ScrollWheelAction.ScrollBackward)
        {
            var timer = global::System.Diagnostics.Stopwatch.StartNew();
            while (duration == 0 || timer.ElapsedMilliseconds < duration)
            {
                request.Gesture(() =>
                {
                    // Device queue time counts against the scroll duration.
                    if (duration != 0 && timer.ElapsedMilliseconds >= duration) return;
                    request.Adapters.Mouse.ScrollOnce(node.ScrollAction, speed, request.CancellationToken);
                    request.Sent();
                });
                long sleep = duration == 0 ? interval : Math.Min(interval, duration - timer.ElapsedMilliseconds);
                if (sleep <= 0) break;
                TriggerRepeatRunner.Wait((int)sleep, request.CancellationToken);
            }
            if (request.CompletedInputs == 0)
            {
                request.Context.Set(node.Id, "result", false);
                return NodeExecutionResult.Fatal($"滚动时限 {duration} ms 已过，等待 {timer.ElapsedMilliseconds} ms，未发送滚轮输入。");
            }
        }
        else request.Gesture(() =>
        {
            if (node.ScrollAction != ScrollWheelAction.Release || !request.Context.Holds.AlreadyReleased(MouseButton.Middle))
                request.Adapters.Mouse.ExecuteScroll(node.ScrollAction, speed, interval, duration, request.CancellationToken);
            request.Context.Holds.Button(MouseButton.Middle,
                node.ScrollAction == ScrollWheelAction.Press ? PressReleaseMode.Press : PressReleaseMode.Release, wheel: true);
        });
        request.Context.Set(node.Id, "result", true);
        return NodeExecutionResult.Ok($"滚轮：{node.ScrollAction}");
    }
}
