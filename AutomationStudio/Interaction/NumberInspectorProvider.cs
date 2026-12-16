using System.Globalization;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

internal sealed class NumberInspectorProvider : INodeInspectorProvider
{
    public bool CanHandle(NodeBaseViewModel node) => node is NumberNodeViewModel;

    public void Load(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var number = (NumberNodeViewModel)node;
        inspector.Reset(node);
        var group = inspector.AddSection(number.IsLiteral ? "常量" : "输入");
        foreach (var input in number.Spec.Arguments)
        {
            bool linked = number.Connected(input.Name);
            bool toggle = input.Kind == PinKind.Boolean;
            inspector.AddField(group, input.Name, input.Label, toggle ? InspectorFieldKind.Boolean : InspectorFieldKind.Number,
                number.DefaultText(input.Name), booleanValue: toggle && number.Default(input.Name) == 1, isEnabled: !linked,
                helpText: linked ? "来自连线 · 断开后恢复默认值" : null, number: input);
        }
    }

    public void Apply(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var number = (NumberNodeViewModel)node;
        foreach (var arg in number.Spec.Arguments)
        {
            if (number.Connected(arg.Name) || inspector.Find(arg.Name) is not { IsEnabled: true, IsValid: true } field)
                continue;
            if (arg.Kind == PinKind.Boolean)
                number.TrySetDefault(arg.Name, field.BooleanValue ? 1 : 0);
            else if (double.TryParse(field.Value, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
                number.TrySetDefault(arg.Name, value);
        }
    }
}
