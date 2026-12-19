using System.IO;

namespace AutomationStudioWpf.Graph;

/// <summary>Stored by value on every reference, so copied nodes and exported
/// subgraphs remain meaningful outside the original editor session.</summary>
public sealed record VariableBinding(
    string Name = "变量", VariableScope Scope = VariableScope.Local,
    PinKind Type = PinKind.String, string Literal = "")
{
    public static string TypeLabel(PinKind type) => type switch
    {
        PinKind.Boolean => "布尔",
        PinKind.Integer => "整数",
        PinKind.Float => "浮点数",
        PinKind.String => "文本",
        PinKind.Vector2D => "坐标",
        PinKind.Color => "颜色",
        PinKind.Rect => "矩形",
        PinKind.Window => "窗口进程",
        PinKind.Image => "图片路径",
        PinKind.Array => "通用数组",
        PinKind.StringArray => "文本数组",
        PinKind.IntegerArray => "整数数组",
        PinKind.FloatArray => "浮点数组",
        PinKind.BooleanArray => "布尔数组",
        PinKind.PointArray => "坐标数组",
        PinKind.ColorArray => "颜色数组",
        PinKind.RectArray => "矩形数组",
        PinKind.ImageArray => "图片路径数组",
        PinKind.WindowArray => "窗口进程数组",
        PinKind.DateTimeArray => "日期时间数组",
        PinKind.DateTime => "日期时间",
        _ => type.ToString(),
    };

    public static string Default(PinKind type) => type switch
    {
        PinKind.Boolean => "False",
        PinKind.Integer => "0",
        PinKind.Float => "0.0",
        PinKind.Vector2D => "0,0",
        PinKind.Color => "#FFFFFF",
        PinKind.Rect => "0,0,100,100",
        _ when ArrayKinds.IsArray(type) => "[]",
        PinKind.DateTime => "2000-01-01T00:00:00Z",
        _ => "",
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string ScopeLabel => Scope == VariableScope.Script ? "脚本" : "局部";
}

public sealed class VariableNodeViewModel : NodeBaseViewModel
{
    private VariableBinding _binding;
    private PinKind? _arrayHint;
    // A hint for creating a *new* typed consumer. Never rewrite the legacy
    // declaration or its pins just because the initial JSON looks homogeneous.
    internal PinKind ArrayHint => Binding.Type == PinKind.Array
        ? _arrayHint ??= Runtime.ArrayValue.Guess(Binding.Literal) : Binding.Type;

    public VariableNodeViewModel(string id, NodeKind kind, VariableBinding? binding = null)
        : base(id, kind switch
        {
            NodeKind.Increment => "变量自增", NodeKind.Decrement => "变量自减",
            NodeKind.SetVariable => "设置变量", _ => "读取变量"
        })
    {
        if (kind is not (NodeKind.GetVariable or NodeKind.SetVariable or NodeKind.Increment or NodeKind.Decrement))
            throw new ArgumentOutOfRangeException(nameof(kind));
        NodeKind = kind;
        _binding = Normalize(binding ?? (IsStep ? new("计数", Type:PinKind.Integer, Literal:"0") : new()));
        if (IsWrite)
        {
            AddInput("exec_in", "", PinKind.Execution);
            AddOutput("exec_out", "", PinKind.Execution);
        }
        MakeValuePins();
        RefreshDescription();
    }

    public override NodeKind NodeKind { get; }
    public override string NodeTypeKey => GraphCore.NodeDescriptorCatalog.Get(NodeKind).TypeKey;
    public bool IsWrite => NodeKind != NodeKind.GetVariable;
    public bool IsStep => NodeKind is NodeKind.Increment or NodeKind.Decrement;
    // The same geometry drives rendering, preview, marquee selection, and
    // connection routing before WPF reports the first measured pin anchors.
    public override double Width => IsWrite ? 222 : 200;
    public override double Height => IsStep ? base.Height : IsWrite ? 90 : 40;
    public string VariableLabel => string.IsNullOrWhiteSpace(Binding.Name) ? "未命名变量" : Binding.Name;

    internal void CenterAt(System.Windows.Point center)
    {
        X = center.X - Width / 2;
        Y = center.Y - Height / 2;
    }

    public override System.Windows.Point GetPinAnchor(PinViewModel pin)
    {
        if (IsStep) return base.GetPinAnchor(pin);
        if (pin.AnchorPoint != default) return pin.AnchorPoint;
        double x = pin.IsInput ? PinAnchorInset : Width - PinAnchorInset;
        double y = IsWrite ? 46 + (pin.IsExecution ? 0 : PinViewModel.PinRowHeight) : Height / 2;
        return new(x, y);
    }

    public bool CanChangeType => !InputPins.Concat(OutputPins).Any(p => p.IsData && p.HasConnection);

    public VariableBinding Binding
    {
        get => _binding;
        set
        {
            var next = Normalize(value);
            bool changedType = next.Type != _binding.Type;
            if (changedType && !CanChangeType)
                throw new InvalidOperationException("先断开变量数据引脚再更改类型。");
            if (next == _binding) return;
            _arrayHint = null;
            bool renamed = next.Name != _binding.Name;
            SetProperty(ref _binding, next);
            if (renamed) OnPropertyChanged(nameof(VariableLabel));
            if (changedType) MakeValuePins();
            RefreshDescription();
        }
    }

    public override void RefreshDescription()
    {
        string name = Binding.Name.Length > 11 ? Binding.Name[..10] + "…" : Binding.Name;
        Description = $"{name}" + (IsStep ? NodeKind == NodeKind.Increment ? "  ++" : "  --" : "")
            + $"\n{Binding.ScopeLabel} · {VariableBinding.TypeLabel(Binding.Type)}";
    }

    private void MakeValuePins()
    {
        RemoveInput("input");
        RemoveOutput("value");
        if (NodeKind == NodeKind.SetVariable) AddInput("input", "新值", _binding.Type);
        AddOutput("value", IsStep ? "新值" : "值", _binding.Type);
    }

    private static VariableBinding Normalize(VariableBinding binding)
    {
        if (binding.Type == PinKind.Execution || !Enum.IsDefined(binding.Type) || !Enum.IsDefined(binding.Scope))
            throw new InvalidDataException("变量类型或作用域无效。");
        return binding with { Name = binding.Name?.Trim() ?? "", Literal = binding.Literal ?? "" };
    }
}
