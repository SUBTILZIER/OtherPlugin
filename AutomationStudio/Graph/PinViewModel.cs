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
    public string Label => IsExecution && DisplayName is "执行输入" or "执行输出" ? "" : DisplayName;
    private string? _runtimeValue;
    public string? RuntimeValue
    {
        get => _runtimeValue;
        internal set { if (SetProperty(ref _runtimeValue, value)) OnPropertyChanged(nameof(Hint)); }
    }
    public string Hint => $"{(IsInput ? "输入" : "输出")} · {KindLabel}  {DisplayName}" +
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
                OnPropertyChanged(nameof(Hint));
            }
        }
    }
    public PinDirection Direction { get; }
    public PinKind Kind { get; }
    public ExecutionPinRole ExecutionRole { get; }
    public Brush PinBrush { get; }

    public bool IsExecution => Kind == PinKind.Execution;
    public bool IsData => Kind != PinKind.Execution;
    public bool IsInput => Direction == PinDirection.Input;
    public bool IsOutput => Direction == PinDirection.Output;

    public string TriangleGeometry => "M 2 0 L 12 6 L 2 12 Z";
    public Brush PinFillBrush => HasConnection ? PinBrush : Brushes.Transparent;

    public bool HasConnection
    {
        get => _hasConnection;
        set
        {
            if (SetProperty(ref _hasConnection, value))
                OnPropertyChanged(nameof(PinFillBrush));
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
