using System.Collections.ObjectModel;
using Point = System.Windows.Point;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Graph;

public abstract class NodeBaseViewModel : ObservableObject
{
    public const double GridStep = 20;
    public const double NodeWidth = 280;
    public const double HeaderHeight = 36;
    public const double PinAreaTopPadding = 8;
    public const double PinAnchorInset = 14;

    private double _costWidth;
    public double CostWidth { get => _costWidth; internal set => SetProperty(ref _costWidth, value); }
    private string? _executionHint;
    public string? ExecutionHint { get => _executionHint; internal set => SetProperty(ref _executionHint, value); }

    private string _executionLabel = string.Empty;
    public string ExecutionLabel
    {
        get => _executionLabel;
        internal set => SetProperty(ref _executionLabel, value);
    }

    private GraphAnnotation? _annotation;
    private bool _disabled;
    private bool _breakpoint;
    public GraphAnnotation? Annotation { get => _annotation; set => SetProperty(ref _annotation, value); }
    public bool CanDisable => NodeKind is not (NodeKind.Reroute or NodeKind.ToDo) &&
        InputPins.Count(p => p.IsExecution) == 1 && OutputPins.Count(p => p.IsExecution) == 1 &&
        OutputPins.Any(p => p.Name == "exec_out" && p.IsExecution);
    public bool CanBreak => NodeKind is not (NodeKind.Reroute or NodeKind.Start or NodeKind.FunctionEntry or NodeKind.CustomEvent) &&
        InputPins.Any(p => p.IsExecution);
    public bool Disabled { get => _disabled; set => SetProperty(ref _disabled, value && CanDisable); }
    public bool Breakpoint { get => _breakpoint; set => SetProperty(ref _breakpoint, value && CanBreak); }

    private string _title = string.Empty;
    private double _x;
    private double _y;
    private bool _isSelected;
    private string _description = string.Empty;
    private string _nodeNumber = string.Empty;

    protected NodeBaseViewModel(string id, string title)
    {
        Id = id;
        _title = title;
    }

    public string Id { get; init; }

    public string NodeNumber
    {
        get => _nodeNumber;
        set
        {
            if (SetProperty(ref _nodeNumber, value))
            {
                OnPropertyChanged(nameof(HasNodeNumber));
            }
        }
    }

    public bool HasNodeNumber => !string.IsNullOrWhiteSpace(NodeNumber);

    public virtual bool CanAddDynamicPin => CanAddVariadicInput;

    public virtual bool CanRemoveDynamicPin => CanRemoveVariadicInput;

    public virtual string AddDynamicPinToolTip => "添加输入";

    public virtual string RemoveDynamicPinToolTip => "删除最后一个输入";

    public virtual bool CanAddVariadicInput => false;

    public virtual bool CanRemoveVariadicInput => false;

    public abstract NodeKind NodeKind { get; }
    public bool IsOperatorCard => BlueprintOperator.Find(NodeKind) is not null ||
        NodeKind is NodeKind.BooleanXor or NodeKind.BooleanNand or NodeKind.BooleanNor;
    public bool IsCastCard => NodeKind is NodeKind.IntegerToFloat or NodeKind.IntegerToBoolean or NodeKind.BooleanToInteger
        or NodeKind.IntegerToText or NodeKind.FloatToText or NodeKind.BooleanToText or NodeKind.MathRound
        or NodeKind.MathFloor or NodeKind.MathCeiling or NodeKind.MathTruncate or NodeKind.MillisecondsToSeconds;
    public bool IsCompactCard => IsOperatorCard || IsCastCard;
    public string OperatorSymbol => BlueprintOperator.Find(NodeKind)?.Symbol switch
    {
        ">=" => "≥", "<=" => "≤", "!=" => "≠",
        { } symbol => symbol,
        _ => NodeKind switch
        {
            NodeKind.MathRound => "四舍五入", NodeKind.MathFloor => "向下取整",
            NodeKind.MathCeiling => "向上取整", NodeKind.MathTruncate => "向零取整",
            NodeKind.IntegerToFloat => "INT → FLOAT", NodeKind.MillisecondsToSeconds => "ms → s",
            _ => NumericCatalog.Find(NodeKind)?.Symbol ?? ValueToolCatalog.Find(NodeKind)?.Symbol ?? ""
        }
    };
    public string OperatorType => BlueprintOperator.Find(NodeKind) switch
    {
        { Type: PinKind.Integer } => "INT", { Type: PinKind.Float } => "FLOAT",
        { Type: PinKind.String, IgnoreCase: true } => "忽略大小写",
        { Type: PinKind.String } => "文本 · 严格", _ => "BOOL"
    };

    public abstract string NodeTypeKey { get; }

    public virtual bool CanDelete => NodeDescriptorCatalog.Get(NodeKind).CanDelete;

    public virtual double Width => NodeKind switch
    {
        NodeKind.Delay => 212,
        NodeKind.If => 208,
        NodeKind.PrintLog => 236,
        NodeKind.FindImage => 266,
        _ => NodeWidth,
    };

    public virtual double Height
    {
        get
        {
            int rows = Math.Max(InputPins.Count, OutputPins.Count);
            if (IsCompactCard) return 12 + rows * PinViewModel.PinRowHeight;
            return HeaderHeight + PinAreaTopPadding + rows * PinViewModel.PinRowHeight + 12;
        }
    }

    public ObservableCollection<PinViewModel> InputPins { get; } = [];

    public ObservableCollection<PinViewModel> OutputPins { get; } = [];

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public double X
    {
        get => _x;
        set => SetProperty(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => SetProperty(ref _y, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string Description
    {
        get => _description;
        protected set
        {
            if (SetProperty(ref _description, value))
                OnPropertyChanged(nameof(EditHint));
        }
    }

    public string EditHint => InlineNodeValue.Hint(this);
    public string PresentationKey => NodePresentationCatalog.Get(NodeKind).ThemeResourceKey;

    public abstract void RefreshDescription();

    public virtual bool AddVariadicInput() => false;

    public virtual bool RemoveLastVariadicInput() => false;

    public virtual bool AddDynamicPin() => AddVariadicInput();

    public virtual string? GetLastDynamicPinName() => null;

    public virtual bool RemoveLastDynamicPin() => RemoveLastVariadicInput();

    public virtual Point GetPinAnchor(PinViewModel pin)
    {
        if (pin.AnchorPoint != default)
        {
            return pin.AnchorPoint;
        }

        var pinList = pin.Direction == PinDirection.Input ? InputPins : OutputPins;
        int verticalIndex = 0;
        foreach (var p in pinList)
        {
            if (p == pin) break;
            verticalIndex++;
        }

        double y = HeaderHeight + PinAreaTopPadding + verticalIndex * PinViewModel.PinRowHeight + PinViewModel.PinRowHeight / 2.0;
        if (IsCompactCard) y = pin.IsOutput ? Height / 2 : 6 + (verticalIndex + .5) * PinViewModel.PinRowHeight;
        double x = pin.Direction == PinDirection.Input ? PinAnchorInset : Width - PinAnchorInset;
        return new Point(x, y);
    }

    public PinViewModel? FindPin(string pinName)
    {
        return OutputPins.FirstOrDefault(pin => pin.Name == pinName)
            ?? InputPins.FirstOrDefault(pin => pin.Name == pinName);
    }

    protected PinViewModel AddInput(string name, string displayName, PinKind kind)
    {
        PinViewModel pin = new(this, name, displayName, PinDirection.Input, kind);
        InputPins.Add(pin);
        return pin;
    }

    protected PinViewModel InsertInput(int index, string name, string displayName, PinKind kind)
    {
        PinViewModel pin = new(this, name, displayName, PinDirection.Input, kind);
        InputPins.Insert(Math.Clamp(index, 0, InputPins.Count), pin);
        return pin;
    }

    protected void RemoveInput(string name)
    {
        var pin = InputPins.FirstOrDefault(p => p.Name == name);
        if (pin is not null)
            InputPins.Remove(pin);
    }

    protected PinViewModel AddOutput(string name, string displayName, PinKind kind)
    {
        PinViewModel pin = new(this, name, displayName, PinDirection.Output, kind);
        OutputPins.Add(pin);
        return pin;
    }

    protected PinViewModel AddOutput(string name, string displayName, PinKind kind, ExecutionPinRole executionRole)
    {
        PinViewModel pin = new(this, name, displayName, PinDirection.Output, kind, executionRole);
        OutputPins.Add(pin);
        return pin;
    }

    protected void RemoveOutput(string name)
    {
        var pin = OutputPins.FirstOrDefault(p => p.Name == name);
        if (pin is not null)
            OutputPins.Remove(pin);
    }
}
