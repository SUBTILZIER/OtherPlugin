using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

/// <summary>
/// Structured inspector for control-flow and text-only nodes.
/// Nodes that need file/window pickers remain on the legacy provider path.
/// </summary>
internal sealed class ControlFlowInspectorProvider : INodeInspectorProvider
{
    private static readonly InspectorOption[] ScrollActions =
    [
        new(nameof(ScrollWheelAction.Press), "中键按下"),
        new(nameof(ScrollWheelAction.Release), "中键抬起"),
        new(nameof(ScrollWheelAction.ScrollForward), "向前滚动"),
        new(nameof(ScrollWheelAction.ScrollBackward), "向后滚动"),
    ];

    private static readonly InspectorOption[] WhileModes =
    [
        new(nameof(WhileLoopMode.Finite), "有限循环"),
        new(nameof(WhileLoopMode.Infinite), "持续循环"),
    ];

    public bool CanHandle(NodeBaseViewModel node) => node is
        DelayNodeViewModel or IfNodeViewModel or ForLoopNodeViewModel or WhileLoopNodeViewModel or IterationNodeViewModel or
        ScrollWheelNodeViewModel or PrintLogNodeViewModel;

    public void Load(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        inspector.Reset(node);
        InspectorSectionViewModel values = inspector.AddSection("参数");

        switch (node)
        {
            case DelayNodeViewModel delay:
                bool duration = HasConnection(delay, "delay_ms");
                inspector.AddField(values, "delay_ms", "等待时长", InspectorFieldKind.Number,
                    delay.DelayMs.ToString(), isEnabled: !duration, unit: "ms",
                    helpText: duration ? "来自连线 · 毫秒值四舍五入，断开后恢复默认时长。"
                        : "可连接整数或浮点。0 表示不等待。");
                break;

            case IfNodeViewModel branch:
                AddBooleanInput(inspector, values, branch, "condition", "判断条件", branch.ConditionValue);
                break;

            case IterationNodeViewModel iteration:
                if (iteration.NodeKind == NodeKind.ForRange)
                {
                    foreach (var arg in GraphCore.IterationCatalog.RangeInputs)
                        inspector.AddField(values, arg.Name, arg.Label, InspectorFieldKind.Number,
                            iteration.Bound(arg.Name).ToString(), isEnabled: !HasConnection(iteration, arg.Name),
                            // A legacy graph can have zero stored under a connected pin. Validate only what the user edits.
                            number: arg, excludeZero: arg.Name == "step", helpText: arg.Name switch
                            {
                                "last_index" => "包含结束索引。遍历数组请接「数组末尾索引」，不是长度。",
                                "step" => "正数递增，负数递减，不能为 0。方向不符时执行 0 次。",
                                _ => null
                            });
                }
                else if (iteration.IsEach)
                    inspector.AddField(values, "items", "输入数组", InspectorFieldKind.Text, iteration.Items,
                        isEnabled: !HasConnection(iteration, "items"), multiline: true,
                        helpText: "进入时取快照。索引从 0 开始，空数组直接完成。");
                if (iteration.IsLoop)
                    AddBooleanInput(inspector, values, iteration, "end_condition", "结束条件（每轮开始前检查）", iteration.EndCondition);
                else inspector.AddField(values, "help", "控制流", InspectorFieldKind.Text,
                    GraphCore.IterationCatalog.Description(iteration.NodeKind), isEnabled: false, multiline: true);
                break;

            case ForLoopNodeViewModel loop:
                bool linkedCount = HasConnection(loop, "loop_count");
                inspector.AddField(values, "loop_count", "循环次数", InspectorFieldKind.Number,
                    loop.LoopCount.ToString(), isEnabled: !linkedCount,
                    helpText: linkedCount ? "从连线读取一次循环次数。" : "至少 1 次。索引从 0 开始。");
                AddBooleanInput(inspector, values, loop, "end_condition", "结束条件（每轮开始前检查）", loop.EndConditionValue);
                break;

            case WhileLoopNodeViewModel loop:
                AddBooleanInput(inspector, values, loop, "condition", "退出条件（为真时结束）", loop.ConditionValue);
                inspector.AddEnumField(values, "loop_mode", "循环模式", WhileModes, loop.LoopMode.ToString());
                inspector.AddField(values, "max_iterations", "最大次数", InspectorFieldKind.Number,
                    loop.MaxIterations.ToString(), isEnabled: !HasConnection(loop, "max_iterations"),
                    helpText: HasConnection(loop, "max_iterations") ? "上限来自连线，仅在有限循环中生效。"
                        : "达到上限时停止并提示。持续模式忽略此值。");
                break;

            case ScrollWheelNodeViewModel scroll:
                inspector.AddEnumField(values, "scroll_action", "滚轮操作", ScrollActions,
                    scroll.ScrollAction.ToString());
                inspector.AddField(values, "scroll_speed", "滚动速度", InspectorFieldKind.Number,
                    scroll.ScrollSpeed.ToString());
                inspector.AddField(values, "scroll_interval", "触发间隔 (ms)", InspectorFieldKind.Number,
                    scroll.ScrollInterval.ToString());
                inspector.AddField(values, "scroll_duration", "持续时间 (ms)", InspectorFieldKind.Number,
                    scroll.ScrollDuration.ToString(), helpText: "0 表示持续滚动。使用启动热键时请设置终止键或有效运行时限。");
                break;

            case PrintLogNodeViewModel print:
                bool connected = HasConnection(print, "message");
                inspector.AddField(values, "message", "消息内容", InspectorFieldKind.Text,
                    connected ? string.Empty : print.Message,
                    isEnabled: !connected,
                    multiline: !connected,
                    helpText: connected ? "前置输入" : "支持换行，未连接时使用此默认值。");
                break;
        }
    }

    public void Apply(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        switch (node)
        {
            case DelayNodeViewModel delay:
                if (!HasConnection(delay, "delay_ms") && ReadInt(inspector, "delay_ms", out int delayMs))
                    delay.DelayMs = delayMs;
                break;

            case IfNodeViewModel branch:
                if (!HasConnection(branch, "condition") && inspector.Find("condition") is { } branchCondition)
                    branch.ConditionValue = branchCondition.BooleanValue;
                break;

            case IterationNodeViewModel iteration when iteration.IsLoop:
                if (iteration.IsEach)
                {
                    if (!HasConnection(iteration, "items") && inspector.Find("items") is { } items) iteration.Items = items.Value;
                }
                else foreach (var arg in GraphCore.IterationCatalog.RangeInputs)
                    if (ReadInt(inspector, arg.Name, out int n)) iteration.SetBound(arg.Name, n);
                if (!HasConnection(iteration, "end_condition") && inspector.Find("end_condition") is { } flag)
                    iteration.EndCondition = flag.BooleanValue;
                break;

            case ForLoopNodeViewModel loop:
                if (!HasConnection(loop, "loop_count") && ReadInt(inspector, "loop_count", out int loopCount))
                    loop.LoopCount = loopCount;
                if (!HasConnection(loop, "end_condition") && inspector.Find("end_condition") is { } end)
                    loop.EndConditionValue = end.BooleanValue;
                break;

            case WhileLoopNodeViewModel loop:
                if (!HasConnection(loop, "condition") && inspector.Find("condition") is { } whileCondition)
                    loop.ConditionValue = whileCondition.BooleanValue;
                if (Enum.TryParse(inspector.Find("loop_mode")?.SelectedOption, out WhileLoopMode mode))
                    loop.LoopMode = mode;
                if (!HasConnection(loop, "max_iterations") && ReadInt(inspector, "max_iterations", out int maxIterations))
                    loop.MaxIterations = maxIterations;
                break;

            case ScrollWheelNodeViewModel scroll:
                if (Enum.TryParse(inspector.Find("scroll_action")?.SelectedOption, out ScrollWheelAction action))
                    scroll.ScrollAction = action;
                if (ReadInt(inspector, "scroll_speed", out int speed))
                    scroll.ScrollSpeed = speed;
                if (ReadInt(inspector, "scroll_interval", out int interval))
                    scroll.ScrollInterval = interval;
                if (ReadInt(inspector, "scroll_duration", out int duration))
                    scroll.ScrollDuration = duration;
                break;

            case PrintLogNodeViewModel print:
                if (!HasConnection(print, "message") && inspector.Find("message") is { } message)
                    print.Message = message.Value;
                break;
        }
    }

    private static void AddBooleanInput(
        InspectorViewModel inspector,
        InspectorSectionViewModel section,
        NodeBaseViewModel node,
        string pinName,
        string label,
        bool value)
    {
        bool connected = HasConnection(node, pinName);
        inspector.AddField(section, pinName, label, InspectorFieldKind.Boolean,
            booleanValue: value,
            isEnabled: !connected,
            helpText: GraphCore.IterationCatalog.IsLoop(node.NodeKind)
                ? "为真时不执行该轮。「完成」也会在次数用尽或跳出时触发；可用「条件退出」区分。"
                : connected ? "前置输入" : "未连接时使用此默认值");
    }

    private static bool ReadInt(InspectorViewModel inspector, string key, out int value) =>
        int.TryParse(inspector.Find(key)?.Value, out value);

    private static bool HasConnection(NodeBaseViewModel node, string pinName) =>
        node.InputPins.FirstOrDefault(pin => pin.Name == pinName)?.HasConnection == true;
}
