using System.ComponentModel;
using System.Globalization;
using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Color = System.Windows.Media.Color;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private readonly HashSet<ColorField> _colorFields = [];
    private PinViewModel? _draftPin;
    private Color? _draftColor;

    internal void RegisterColorField(ColorField field) => _colorFields.Add(field);
    internal void UnregisterColorField(ColorField field) => _colorFields.Remove(field);

    internal void RefreshColors()
    {
        foreach (var field in _colorFields.ToArray()) field.Refresh();
    }

    internal void PreviewColor(PinViewModel pin, Color? color)
    {
        if (color is null && pin != _draftPin) return;
        _draftPin = color is null ? null : pin;
        _draftColor = color;
        if (pin.Owner is ValueToolNodeViewModel { NodeKind: NodeKind.MakeColor } make)
        {
            make.FindPin("r")?.SetChannelPreview(color?.R);
            make.FindPin("g")?.SetChannelPreview(color?.G);
            make.FindPin("b")?.SetChannelPreview(color?.B);
        }
        foreach (var field in _colorFields.ToArray())
            if (field.Watches(pin)) field.Refresh();
    }

    internal void CloseNodeColors()
    {
        foreach (var field in _colorFields.ToArray()) field.ClosePicker();
    }

    internal Color? DraftColor(PinViewModel? pin) => pin != null && pin == _draftPin ? _draftColor : null;

    internal static GraphParameterDefinition? ColorParameter(PinViewModel pin) => pin.Owner switch
    {
        ParameterNodeBaseViewModel definition => definition.Parameters.FirstOrDefault(p => p.Id == pin.Name),
        FunctionCallNodeViewModel call => call.InputParameters.FirstOrDefault(p => p.Id == pin.Name),
        CustomEventCallNodeViewModel call => call.InputParameters.FirstOrDefault(p => p.Id == pin.Name),
        _ => null
    };

    internal bool ColorLocked(PinViewModel pin) =>
        pin.Kind != PinKind.Color || pin.IsInput && pin.HasConnection ||
        pin.Owner is ValueToolNodeViewModel { NodeKind: NodeKind.MakeColor } make && make.InputPins.Any(p => p.HasConnection) ||
        pin.Owner is VariableNodeViewModel { IsWrite: false } read && DefinitionFor(read.Binding) != null;

    internal PinViewModel? ColorSource(PinViewModel pin) =>
        pin.IsInput && pin.HasConnection && Session != null
            ? NumericSourceBuilder.SourcePin(Session.EditorService, pin.Owner, pin.Name) : null;

    // Passive preview must not execute an upstream tool (not even a random node).
    internal (Color? Color, string Hint) ReadColor(PinViewModel pin, PinViewModel? source)
    {
        bool linked = pin.IsInput && pin.HasConnection;
        if (linked && source is null) return (null, "来自连线 · 暂无颜色");
        var target = source ?? pin;
        if (DraftColor(target) is { } draft) return (draft, linked ? "上游预览" : "");
        var owner = target.Owner;
        if (owner is ValueToolNodeViewModel { NodeKind: NodeKind.MakeColor } make &&
            !make.InputPins.Any(p => p.HasConnection))
        {
            if (byte.TryParse(make.Default("r"), out var r) && byte.TryParse(make.Default("g"), out var g) &&
                byte.TryParse(make.Default("b"), out var b))
                return (Color.FromRgb(r, g, b), linked ? "来自连线" : "");
            return (null, "通道范围 0–255");
        }
        if ((linked || owner.NodeKind == NodeKind.MakeColor) &&
            FramePaint.TryRgb(target.RuntimeValue ?? pin.RuntimeValue, out var recent))
            return (recent, "上次运行");
        if (linked)
        {
            if (owner is VariableNodeViewModel { IsWrite: false } read &&
                FramePaint.TryRgb((DefinitionFor(read.Binding) ?? read.Binding).Literal, out var initial))
                return (initial, "初始值");
            if (owner is VariableNodeViewModel { IsWrite: true } write &&
                write.FindPin("input") is { HasConnection: false } input)
            {
                if (DraftColor(input) is { } pending) return (pending, "上游预览");
                if (FramePaint.TryRgb(write.Binding.Literal, out var literal)) return (literal, "上游默认值");
            }
            if (owner is ParameterNodeBaseViewModel && FramePaint.TryRgb(ColorParameter(target)?.DefaultValue, out var parameter))
                return (parameter, "参数默认值");
            return (null, "来自连线 · 等待运行");
        }
        if (owner.NodeKind == NodeKind.MakeColor) return (null, "通道已连线 · 等待运行");
        string? text = owner switch
        {
            ValueToolNodeViewModel tool when tool.Fields.Any(f => f.Name == pin.Name) => tool.Default(pin.Name),
            VariableNodeViewModel variable => (variable.IsWrite ? variable.Binding :
                DefinitionFor(variable.Binding) ?? variable.Binding).Literal,
            _ => ColorParameter(pin)?.DefaultValue
        };
        return FramePaint.TryRgb(text, out var rgb) ? (rgb, "") : (null, "请输入 #RRGGBB");
    }

    internal bool CommitColor(PinViewModel pin, Color color)
    {
        if (IsExecutionFrozen || SurfaceContext is not { } context || Session is not { } session ||
            ColorLocked(pin) || !session.Nodes.Contains(pin.Owner) || pin.Owner.FindPin(pin.Name) != pin) return false;
        var text = AppThemeService.ToHex(color);
        var node = pin.Owner;
        Action? apply = node switch
        {
            ValueToolNodeViewModel { NodeKind: NodeKind.MakeColor } make => () =>
            {
                make.SetDefault("r", color.R.ToString(CultureInfo.InvariantCulture));
                make.SetDefault("g", color.G.ToString(CultureInfo.InvariantCulture));
                make.SetDefault("b", color.B.ToString(CultureInfo.InvariantCulture));
            },
            ValueToolNodeViewModel tool when pin.IsInput => () => tool.SetDefault(pin.Name, text),
            VariableNodeViewModel variable => () => variable.Binding = variable.Binding with { Literal = text },
            _ when ColorParameter(pin) is { } parameter => () => parameter.DefaultValue = text,
            _ => null
        };
        if (apply == null) return false;
        if (!node.IsSelected) context.SelectNode(node);
        bool changed = context.InspectorController.ApplyExternal(node, apply);
        RefreshColors();
        return changed;
    }
}
