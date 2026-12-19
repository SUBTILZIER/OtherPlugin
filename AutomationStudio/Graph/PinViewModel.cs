using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace AutomationStudioWpf.Graph;

public sealed class PinViewModel : ObservableObject
{
    public const double PinRowHeight = 28;
    public const double PinIconSize = 12;

    private bool _hasConnection;
    private bool? _canLink;
    public bool? CanLink
    {
        get => _canLink;
        internal set => SetProperty(ref _canLink, value);
    }
    private bool _offerRounding;
    public bool OfferRounding
    {
        get => _offerRounding;
        internal set { if (SetProperty(ref _offerRounding, value)) OnPropertyChanged(nameof(Hint)); }
    }
    private bool _offerParsing;
    public bool OfferParsing
    {
        get => _offerParsing;
        internal set { if (SetProperty(ref _offerParsing, value)) OnPropertyChanged(nameof(Hint)); }
    }

    public bool HasColorInput => IsInput && Kind == PinKind.Color &&
        Owner is ValueToolNodeViewModel or VariableNodeViewModel or FunctionReturnNodeViewModel or
            FunctionCallNodeViewModel or CustomEventCallNodeViewModel;
    public bool ShowsLiteral => IsInput && !HasConnection && (Owner is NumberNodeViewModel or ValueToolNodeViewModel ||
        Owner is FlowNodeViewModel && IsData ||
        Owner.NodeKind == NodeKind.ForRange && Kind == PinKind.Integer);
    public string LiteralText => !ShowsLiteral ? "" : Owner switch
    {
        NumberNodeViewModel n => Kind == PinKind.Boolean ? n.Default(Name) == 1 ? "True" : "False" : n.DefaultText(Name),
        FlowNodeViewModel flow => flow.Default(Name),
        ValueToolNodeViewModel tool => _channelPreview?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? tool.SummaryFor(Name),
        IterationNodeViewModel n => n.Bound(Name).ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => ""
    };

    internal void UpdateLiteral()
    {
        OnPropertyChanged(nameof(HasColorInput));
        OnPropertyChanged(nameof(ShowsLiteral));
        OnPropertyChanged(nameof(LiteralText));
    }

    public string Label => IsExecution && DisplayName is "执行输入" or "执行输出" ? "" : DisplayName;
    // Display only: a color draft is never a runtime output or persisted literal.
    private byte? _channelPreview;
    public string CardLabel => _channelPreview is { } value ? $"{Label}  {value}" : Label;
    internal void SetChannelPreview(byte? value)
    {
        if (_channelPreview == value) return;
        _channelPreview = value;
        OnPropertyChanged(IsInput ? nameof(LiteralText) : nameof(CardLabel));
    }

    private string? _runtimeValue;
    public string? RuntimeValue
    {
        get => _runtimeValue;
        internal set { if (SetProperty(ref _runtimeValue, value)) OnPropertyChanged(nameof(Hint)); }
    }
    public string Hint => $"{(IsInput ? "输入" : "输出")} · {KindLabel}  {DisplayName}" +
        (Name == GraphCore.IterationCatalog.ConditionExit && GraphCore.IterationCatalog.IsLoop(Owner.NodeKind)
            ? "\n在「完成」后读取。条件为真退出时为 True；自然结束或跳出循环时为 False。" : "") +
        (OfferRounding ? "\n松开后选择取整方式" : "") +
        (OfferParsing ? "\n松开后可插入文本转换节点" : "") +
        (RuntimeValue is null ? "" : $"\n最近值  {RuntimeValue}");
    private Point _anchorPoint;
    private string _displayName;

    public PinViewModel(
        NodeBaseViewModel owner,
        string name,
        string displayName,
        PinDirection direction,
        PinKind kind,
        ExecutionPinRole executionRole = ExecutionPinRole.Normal)
    {
        Owner = owner;
        Name = name;
        _displayName = displayName;
        Direction = direction;
        Kind = kind;
        ExecutionRole = executionRole;
        PinBrush = executionRole switch
        {
            ExecutionPinRole.Completion => PinBrushes.CompletionExecution,
            ExecutionPinRole.Failure => PinBrushes.FailureExecution,
            _ => PinBrushes.ForKind(kind),
        };
    }

    public NodeBaseViewModel Owner { get; }
    public string Name { get; }
    public string DisplayName
    {
        get => _displayName;
        private set
        {
            if (SetProperty(ref _displayName, value))
            {
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(CardLabel));
                OnPropertyChanged(nameof(Hint));
            }
        }
    }
    public PinDirection Direction { get; }
    public PinKind Kind { get; private set; }
    public ExecutionPinRole ExecutionRole { get; }
    public Brush PinBrush { get; private set; }

    // A drag still points at this exact object during first-wire type inference.
    internal void SetDataKind(PinKind kind)
    {
        if (Kind == kind) return;
        if (kind == PinKind.Execution || IsExecution || HasConnection)
            throw new InvalidOperationException("请先断开相关数据线再切换元素类型。");
        Kind = kind;
        PinBrush = PinBrushes.ForKind(kind);
        foreach (string key in new[] { nameof(Kind), nameof(KindLabel), nameof(IsArray), nameof(Hint), nameof(PinBrush), nameof(PinFillBrush) })
            OnPropertyChanged(key);
        UpdateLiteral();
    }

    public bool IsExecution => Kind == PinKind.Execution;
    public bool IsData => Kind != PinKind.Execution;
    public bool IsArray => ArrayKinds.IsArray(Kind);
    public bool IsInput => Direction == PinDirection.Input;
    public bool IsOutput => Direction == PinDirection.Output;

    public string TriangleGeometry => "M 2 0 L 12 6 L 2 12 Z";
    public Brush PinFillBrush => HasConnection ? PinBrush : Brushes.Transparent;

    // Presentation only. The pin stays addressable while loading and validating old graphs.
    public bool IsShownOnCard => Owner is not FindImageNodeViewModel find || Name != "matches" ||
        find.MaxMatches > 1 || HasConnection;

    internal void NotifyCardVisibility() => OnPropertyChanged(nameof(IsShownOnCard));

    public bool HasConnection
    {
        get => _hasConnection;
        set
        {
            if (SetProperty(ref _hasConnection, value))
            {
                OnPropertyChanged(nameof(PinFillBrush));
                if (Name == "matches" && Owner is FindImageNodeViewModel { MaxMatches: 1 } find)
                    find.UpdateMatchPinVisibility();
                if (IsInput && Owner is NumberNodeViewModel or ValueToolNodeViewModel or IterationNodeViewModel or FlowNodeViewModel) UpdateLiteral();
            }
        }
    }

    public Point AnchorPoint
    {
        get => _anchorPoint;
        set => SetProperty(ref _anchorPoint, value);
    }

    internal void UpdateDisplayName(string displayName) => DisplayName = displayName;

    public string KindLabel => Kind switch
    {
        PinKind.Execution => "执行",
        PinKind.Boolean => "布尔",
        PinKind.String => "文本",
        PinKind.Vector2D => "Vector2D",
        _ => VariableBinding.TypeLabel(Kind),
    };

}
