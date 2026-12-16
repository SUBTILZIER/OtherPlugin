using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Graph;

public sealed class IterationNodeViewModel : NodeBaseViewModel
{
    private readonly Dictionary<string, int> _bounds = new(StringComparer.Ordinal);
    private bool _endCondition;
    private string _items;
    public override NodeKind NodeKind { get; }
    public override string NodeTypeKey => NodeDescriptorCatalog.Get(NodeKind).TypeKey;
    public override double Width => IsLoop ? 314 : 176;
    public bool IsLoop => NodeKind is NodeKind.ForRange or NodeKind.ForEachLoop;
    public bool IsEach => NodeKind == NodeKind.ForEachLoop;
    public PinKind? ArrayKind { get; private set; }
    internal bool CanChangeArrayType => IsEach && FindPin("items")?.HasConnection == false && FindPin("item")?.HasConnection == false;
    public string Items
    {
        get => _items;
        set { if (SetProperty(ref _items, value)) RefreshDescription(); }
    }

    public bool EndCondition
    {
        get => _endCondition;
        set { if (SetProperty(ref _endCondition, value)) RefreshDescription(); }
    }

    public IterationNodeViewModel(string id, NodeKind kind, PinKind? type = null,
        IReadOnlyDictionary<string, double>? bounds = null, string? items = null)
        : base(id, NodePresentationCatalog.Get(kind).DisplayName)
    {
        if (!IterationCatalog.IsControl(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        NodeKind = kind;
        _items = items ?? "[]";
        if (IsEach) ArrayKind = type ?? PinKind.StringArray;
        if (kind == NodeKind.ForRange)
        {
            foreach (var input in IterationCatalog.RangeInputs)
            {
                double number = bounds?.GetValueOrDefault(input.Name, input.Initial) ?? input.Initial;
                if (input.Check(number) is { } reason) throw new FormatException(reason);
                _bounds[input.Name] = (int)number;
            }
        }
        foreach (var pin in IterationCatalog.Pins(kind, ArrayKind ?? PinKind.StringArray))
        {
            if (pin.Direction == PinDirection.Input) AddInput(pin.Name, pin.Label, pin.Kind);
            else AddOutput(pin.Name, pin.Label, pin.Kind);
        }
        RefreshDescription();
    }

    internal void ChangeArrayType(PinKind kind)
    {
        if (ArrayKind == kind) return;
        if (!CanChangeArrayType) throw new InvalidOperationException("请先断开数组与当前元素的连线。");
        var element = ArrayKinds.Element(kind);
        FindPin("items")!.SetDataKind(kind);
        FindPin("item")!.SetDataKind(element);
        ArrayKind = kind;
        Items = "[]";
        OnPropertyChanged(nameof(ArrayKind));
        RefreshDescription();
    }

    internal int Bound(string key) => _bounds[key];
    internal void SetBound(string key, int n)
    {
        if (_bounds[key] == n || FindPin(key)?.HasConnection == true) return;
        _bounds[key] = n;
        FindPin(key)?.UpdateLiteral();
        RefreshDescription();
    }
    internal Dictionary<string, double>? Numbers() => _bounds.Count == 0 ? null :
        _bounds.ToDictionary(p => p.Key, p => (double)p.Value, StringComparer.Ordinal);
    internal Dictionary<string, string>? Values() => IsEach ? new() { ["items"] = Items } : null;

    public override void RefreshDescription()
    {
        string Show(string key) => FindPin(key)?.HasConnection == true ? "连线" : Bound(key).ToString();
        Description = NodeKind switch
        {
            NodeKind.ForRange => $"{Show("first_index")} → {Show("last_index")}\n步长 {Show("step")}",
            NodeKind.ForEachLoop => VariableBinding.TypeLabel(ArrayKind!.Value) + "\n逐项遍历",
            NodeKind.LoopBreak => "跳出当前循环",
            _ => "进入下一轮"
        };
    }
}
