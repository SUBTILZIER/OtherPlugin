using System.Globalization;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Graph;

internal sealed class FlowNodeViewModel : NodeBaseViewModel
{
    internal FlowSpec Spec { get; }
    private readonly Dictionary<string, string> _values;
    internal int Paths => Spec.Count(_values);
    internal IEnumerable<FlowField> Fields => Spec.Fields(Paths);
    public override NodeKind NodeKind => Spec.Kind;
    public override string NodeTypeKey => Spec.TypeKey;
    public override double Width => Spec.IsSwitch ? 286 : NodeKind == NodeKind.WaitUntil ? 304 : 232;
    public override bool CanAddDynamicPin => Spec.Dynamic && Paths < FlowSpec.MaxPaths;
    public override bool CanRemoveDynamicPin => Spec.Dynamic && Paths > Spec.Minimum;
    public override string AddDynamicPinToolTip => Spec.IsSwitch ? "添加匹配值 · 在属性中编辑" : "添加执行出口";
    public override string RemoveDynamicPinToolTip => "删除最后一个出口及其连线";

    internal FlowNodeViewModel(string id, FlowSpec spec, IReadOnlyDictionary<string, string>? saved = null)
        : base(id, spec.Title)
    {
        Spec = spec;
        _values = spec.Defaults(saved);
        foreach (var p in spec.Pins(_values))
            if (p.Direction == PinDirection.Input) AddInput(p.Name, p.Label, p.Kind);
            else AddOutput(p.Name, p.Label, p.Kind, p.ExecutionRole);
        RefreshDescription();
    }

    internal Dictionary<string, string> Snapshot() => new(_values, StringComparer.Ordinal);
    internal string Default(string key) => _values[key];
    internal void SetDefault(string key, string value)
    {
        if (key == FlowSpec.Size || !_values.TryGetValue(key, out var old) || old == value || FindPin(key)?.HasConnection == true) return;
        _values[key] = value;
        if (Spec.IsSwitch && key.StartsWith("case_", StringComparison.Ordinal))
            foreach (var p in Spec.Pins(_values).Where(p => p.Direction == PinDirection.Output))
                FindPin(p.Name)?.UpdateDisplayName(p.Label);
        FindPin(key)?.UpdateLiteral();
        RefreshDescription();
    }

    public override bool AddDynamicPin() => CanAddDynamicPin && Resize(Paths + 1);
    public override bool RemoveLastDynamicPin() => CanRemoveDynamicPin && Resize(Paths - 1);
    public override string? GetLastDynamicPinName() => CanRemoveDynamicPin ? FlowSpec.Path(Paths - 1) : null;

    private bool Resize(int count)
    {
        int old = Paths;
        _values[FlowSpec.Size] = count.ToString(CultureInfo.InvariantCulture);
        if (count < old)
        {
            RemoveOutput(FlowSpec.Path(count));
            _values.Remove(FlowSpec.Case(count));
            if (NodeKind == NodeKind.MultiGate && int.TryParse(_values["start"], out int start) && start >= count)
                _values["start"] = "-1";
        }
        else
        {
            if (Spec.IsSwitch)
            {
                var existing = Enumerable.Range(0, old).Select(i => _values[FlowSpec.Case(i)]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                int i = old;
                string name;
                do { name = NodeKind == NodeKind.SwitchInteger ? i.ToString(CultureInfo.InvariantCulture) : $"选项{i + 1}"; i++; }
                while (existing.Contains(name));
                _values[FlowSpec.Case(old)] = name;
            }
            var path = Spec.Pins(_values).First(p => p.Name == FlowSpec.Path(old));
            AddOutput(path.Name, path.Label, path.Kind);
            OutputPins.Move(OutputPins.Count - 1, old);
        }
        foreach (var pin in OutputPins) pin.AnchorPoint = default;
        OnPropertyChanged(nameof(Height));
        OnPropertyChanged(nameof(CanAddDynamicPin));
        OnPropertyChanged(nameof(CanRemoveDynamicPin));
        RefreshDescription();
        return true;
    }

    public override void RefreshDescription()
    {
        bool Flag(string key) => bool.TryParse(Default(key), out var value) && value;
        Description = NodeKind switch
        {
            NodeKind.Sequence => $"依次执行 {Paths} 路",
            NodeKind.SwitchInteger => "INT",
            NodeKind.SwitchString => Flag("ignore_case") ? "忽略大小写" : "逐字匹配",
            NodeKind.Gate or NodeKind.DoOnce => Flag("closed") ? "初始关闭" : "初始开启",
            NodeKind.DoN => "限制次数",
            NodeKind.FlipFlop => "A ⇄ B",
            NodeKind.MultiGate => (Flag("random") ? "随机" : "顺序") + (Flag("loop") ? " · 循环" : " · 单轮"),
            NodeKind.WaitUntil => "轮询",
            _ => ""
        };
    }
}
