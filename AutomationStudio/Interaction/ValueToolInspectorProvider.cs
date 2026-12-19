using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

internal sealed class ValueToolInspectorProvider : INodeInspectorProvider
{
    public bool CanHandle(NodeBaseViewModel node) => node is ValueToolNodeViewModel;

    public void Load(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var tool = (ValueToolNodeViewModel)node;
        inspector.Reset(node);
        if (tool.Fields.Count == 0) return;
        var group = inspector.AddSection(tool.IsFormat ? "参数" : "输入");
        foreach (var arg in tool.Fields)
        {
            bool linked = tool.Connected(arg.Name);
            var kind = arg.Kind switch
            {
                PinKind.Integer or PinKind.Float => InspectorFieldKind.Number,
                PinKind.Boolean => InspectorFieldKind.Boolean,
                _ => InspectorFieldKind.Text
            };
            var value = tool.Default(arg.Name);
            if (arg.Kind == PinKind.Float && double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double real))
                value = NumberText.Float(real, culture: System.Globalization.CultureInfo.CurrentCulture);
            var label = tool.InputPins.First(p => p.Name == arg.Name).DisplayName;
            string? help = linked ? null : arg.Kind switch
            {
                PinKind.Vector2D => "X, Y · 例如 320, 180",
                PinKind.Rect => "X, Y, 宽, 高",
                PinKind.Array => "连接数组或填写 JSON 数组",
                _ when ArrayKinds.IsTyped(arg.Kind) => "可逐项编辑，也可填写 " + ArrayKinds.Sample(arg.Kind),
                _ => null,
            };
            var field = inspector.AddField(group, arg.Name, label, kind, value, booleanValue: value == "1" ||
                bool.TryParse(value, out var flag) && flag, isEnabled: !linked, multiline: arg.Multiline,
                number: arg.Number, helpText: help);
            if (arg.Kind == PinKind.Color) field.ColorPin = tool.FindPin(arg.Name);
        }
    }

    public void Apply(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var tool = (ValueToolNodeViewModel)node;
        foreach (var arg in tool.Fields)
        {
            if (tool.Connected(arg.Name) || inspector.Find(arg.Name) is not { IsEnabled: true, IsValid: true } field) continue;
            string value = arg.Kind switch
            {
                PinKind.Boolean => field.BooleanValue.ToString(),
                PinKind.Float => double.TryParse(tool.Default(arg.Name), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var current) && current == field.NumericValue
                    ? tool.Default(arg.Name) : NumberText.Float(field.NumericValue),
                _ => field.Value
            };
            tool.SetDefault(arg.Name, value);
        }
    }
}
