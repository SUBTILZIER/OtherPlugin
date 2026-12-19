using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

internal sealed class FlowInspectorProvider : INodeInspectorProvider
{
    public bool CanHandle(NodeBaseViewModel node) => node is FlowNodeViewModel;
    public void Load(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var flow = (FlowNodeViewModel)node;
        inspector.Reset(flow);
        if (!flow.Fields.Any()) return;
        var section = inspector.AddSection("参数");
        foreach (var f in flow.Fields)
        {
            if (f.Name == "case_0") section = inspector.AddSection("匹配值 · 点节点上的 + / − 增减");
            bool connected = f.Wired && flow.FindPin(f.Name)?.HasConnection == true;
            string value = flow.Default(f.Name);
            var editor = f.Type switch
            {
                PinKind.Boolean => InspectorFieldKind.Boolean,
                PinKind.Integer => InspectorFieldKind.Number,
                _ => InspectorFieldKind.Text
            };
            inspector.AddField(section, f.Name, f.Label, editor, value,
                booleanValue: bool.TryParse(value, out bool b) && b, isEnabled: !connected, number: f.Number,
                helpText: connected ? "来自连线" : f.Name switch
                {
                    "start" => $"−1 自动，或指定第一个出口 0～{flow.Paths - 1}。",
                    "timeout_ms" => "0 表示一直等到条件成立或脚本停止。",
                    "interval_ms" => "最小 10 毫秒。只重新计算纯运算，不重复执行上游动作。",
                    _ => null
                });
        }
    }

    public void Apply(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var flow = (FlowNodeViewModel)node;
        foreach (var f in flow.Fields)
            if (inspector.Find(f.Name) is { IsEnabled: true, IsValid: true } field)
                flow.SetDefault(f.Name, f.Type switch
                {
                    PinKind.Boolean => field.BooleanValue.ToString(),
                    PinKind.Integer => field.NumericValue.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                    _ => field.Value
                });
    }
}
