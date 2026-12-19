using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

/// <summary>
/// Structured inspector for input nodes whose fields are pure node state.
/// Device side effects remain in the existing runtime adapters.
/// </summary>
internal sealed class InputNodeInspectorProvider : INodeInspectorProvider
{
    private static readonly InspectorOption[] KeyOptions =
    [
        new("", "未设置"),
        .. KeyboardKeys.Names.Select(name => new InspectorOption(name, name switch
        {
            "Control" => "Control (Ctrl)", "Escape" => "Escape (Esc)", "DeleteKey" => "Delete",
            _ when name.Length == 2 && name[0] == 'D' => $"{name[1]}  ·  {name}",
            _ => name
        }))
    ];

    private static readonly InspectorOption[] OperationModes =
    [
        new(nameof(PressReleaseMode.Press), "按下"),
        new(nameof(PressReleaseMode.Release), "抬起"),
        new(nameof(PressReleaseMode.Click), "点击"),
    ];

    private static readonly InspectorOption[] MouseButtons =
    [
        new(nameof(MouseButton.Left), "左键"),
        new(nameof(MouseButton.Right), "右键"),
        new(nameof(MouseButton.Middle), "中键"),
        new(nameof(MouseButton.XButton1), "侧键1"),
        new(nameof(MouseButton.XButton2), "侧键2"),
    ];

    public bool CanHandle(NodeBaseViewModel node) => node is
        KeyboardNodeViewModel or MouseClickNodeViewModel or MouseMoveNodeViewModel or KeyChordNodeViewModel;

    public void Load(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        inspector.Reset(node);
        InspectorSectionViewModel values = inspector.AddSection("参数");

        switch (node)
        {
            case KeyboardNodeViewModel keyboard:
                var selected = string.IsNullOrWhiteSpace(keyboard.Key) ? "" : KeyboardKeys.Canonical(keyboard.Key);
                inspector.AddEnumField(values, "key", "按键", KeyOptions, selected);
                AddOperationMode(inspector, values, keyboard.OperationMode);
                AddRepeatFields(inspector, values, keyboard);
                break;

            case MouseClickNodeViewModel mouse:
                AddOperationMode(inspector, values, mouse.OperationMode);
                inspector.AddEnumField(values, "button", "鼠标按钮", MouseButtons,
                    mouse.MouseButton.ToString());
                AddPositionFields(inspector, values, mouse, "position");
                AddRepeatFields(inspector, values, mouse);
                break;

            case MouseMoveNodeViewModel move:
                AddPositionFields(inspector, values, move, "position");
                break;

            case KeyChordNodeViewModel chord:
                inspector.AddField(values, "chord", "组合键", InspectorFieldKind.Text, chord.Chord);
                AddOperationMode(inspector, values, chord.OperationMode);
                AddRepeatFields(inspector, values, chord);
                break;
        }
        UpdateKeyboardHints(node, inspector);
    }

    public void Apply(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        switch (node)
        {
            case KeyboardNodeViewModel keyboard:
                // A legacy invalid value has no selected item. Keep it visible as an error until repaired.
                if (inspector.Find("key")?.SelectedOption is { } key &&
                    (key.Length == 0 || KeyboardKeys.Canonical(key) != null))
                    keyboard.Key = key;
                ApplyOperationMode(keyboard, inspector);
                ApplyRepeatFields(keyboard, inspector);
                break;

            case MouseClickNodeViewModel mouse:
                ApplyOperationMode(mouse, inspector);
                if (Enum.TryParse(inspector.Find("button")?.SelectedOption, out MouseButton button))
                    mouse.MouseButton = button;
                ApplyPositionFields(mouse, inspector);
                ApplyRepeatFields(mouse, inspector);
                break;

            case MouseMoveNodeViewModel move:
                ApplyPositionFields(move, inspector);
                break;

            case KeyChordNodeViewModel chord:
                chord.Chord = inspector.Find("chord")?.Value.Trim() ?? string.Empty;
                ApplyOperationMode(chord, inspector);
                ApplyRepeatFields(chord, inspector);
                break;
        }
        UpdateKeyboardHints(node, inspector);
    }

    private static void UpdateKeyboardHints(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        if (node is KeyboardNodeViewModel keyboard)
            inspector.Find("key")?.SetFeedback("发送到当前前台窗口。展开列表后可键入键名定位。", KeyboardKeys.KeyError(keyboard.Key));
        else if (node is KeyChordNodeViewModel chord)
            inspector.Find("chord")?.SetFeedback("例如 Ctrl+C、Ctrl+Shift+Esc。", KeyboardKeys.ParseChord(chord.Chord, out _));
        else return;

        var input = (InputNodeBase)node;
        inspector.Find("operation_mode")?.SetFeedback(input.OperationMode switch
        {
            PressReleaseMode.Click => "每次按下并抬起。连续输入请用「点击」。",
            PressReleaseMode.Press => "只按下，不在两次触发之间抬起。连续输入请改用「点击」。",
            _ => "释放此前按下的键，不产生新的按下动作。"
        }, null);
    }

    private static void AddOperationMode(InspectorViewModel inspector, InspectorSectionViewModel section, PressReleaseMode mode) =>
        inspector.AddEnumField(section, "operation_mode", "操作模式", OperationModes, mode.ToString());

    private static void ApplyOperationMode(InputNodeBase node, InspectorViewModel inspector)
    {
        if (Enum.TryParse(inspector.Find("operation_mode")?.SelectedOption, out PressReleaseMode mode))
            node.OperationMode = mode;
    }

    private static void AddRepeatFields(InspectorViewModel inspector, InspectorSectionViewModel section, InputNodeBase node)
    {
        inspector.AddField(section, "trigger_count", "触发次数", InspectorFieldKind.Number,
            node.TriggerCount.ToString(), helpText: "0 表示持续触发，即使脚本只运行一次。使用启动热键时请设置终止键或有效运行时限。");
        inspector.AddField(section, "trigger_interval", "触发间隔 (ms)", InspectorFieldKind.Number,
            node.TriggerIntervalMs.ToString(), helpText: "只在两次触发之间等待。");
    }

    private static void ApplyRepeatFields(InputNodeBase node, InspectorViewModel inspector)
    {
        if (int.TryParse(inspector.Find("trigger_count")?.Value, out int count))
            node.TriggerCount = count;
        if (int.TryParse(inspector.Find("trigger_interval")?.Value, out int interval))
            node.TriggerIntervalMs = Math.Max(1, interval);
    }

    private static void AddPositionFields(InspectorViewModel inspector, InspectorSectionViewModel section, NodeBaseViewModel node, string pinName)
    {
        bool connected = node.InputPins.FirstOrDefault(pin => pin.Name == pinName)?.HasConnection == true;
        double x;
        double y;
        switch (node)
        {
            case MouseClickNodeViewModel mouse:
                x = mouse.PositionX;
                y = mouse.PositionY;
                break;
            case MouseMoveNodeViewModel move:
                x = move.PositionX;
                y = move.PositionY;
                break;
            default:
                return;
        }

        string? help = connected ? "前置输入" : null;
        inspector.AddField(section, "position_x", connected ? "位置" : "坐标 X", InspectorFieldKind.Number,
            x.ToString("G"), isEnabled: !connected, helpText: help);
        inspector.AddField(section, "position_y", "坐标 Y", InspectorFieldKind.Number,
            y.ToString("G"), isEnabled: !connected, helpText: help);
    }

    private static void ApplyPositionFields(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        if (node.InputPins.FirstOrDefault(pin => pin.Name == "position")?.HasConnection == true)
            return;

        if (!Controls.NumericUpDown.TryParseFinite(inspector.Find("position_x")?.Value ?? "", out double x) ||
            !Controls.NumericUpDown.TryParseFinite(inspector.Find("position_y")?.Value ?? "", out double y))
            return;

        switch (node)
        {
            case MouseClickNodeViewModel mouse:
                mouse.PositionX = x;
                mouse.PositionY = y;
                break;
            case MouseMoveNodeViewModel move:
                move.PositionX = x;
                move.PositionY = y;
                break;
        }
    }
}
