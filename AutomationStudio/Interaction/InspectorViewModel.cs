using System.Collections.ObjectModel;
using System.Globalization;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

public enum InspectorFieldKind
{
    Text,
    Number,
    Boolean,
    Enum,
}

public sealed record InspectorOption(string Value, string Label);

public sealed class InspectorFieldViewModel : ObservableObject
{
    private string _value = string.Empty;
    private bool _booleanValue;
    private string? _selectedOption;
    private bool _isEnabled = true;
    private bool _isValid = true;

    internal InspectorFieldViewModel(string key, string label, InspectorFieldKind kind)
    {
        Key = key;
        Label = label;
        Kind = kind;
    }

    public string Key { get; }
    public PinViewModel? ColorPin { get; internal set; }

    public string Label { get; }

    public InspectorFieldKind Kind { get; }

    public bool IsTextLike => Kind is InspectorFieldKind.Text or InspectorFieldKind.Number;

    public bool IsBoolean => Kind == InspectorFieldKind.Boolean;

    public bool IsEnum => Kind == InspectorFieldKind.Enum;

    public GraphCore.NumberInput? Number { get; init; }
    public string NumericFormat => Number?.Kind == Graph.PinKind.Float ? "Float" : "G";
    public bool IntegerOnly => Number?.Integer ??
        (Kind == InspectorFieldKind.Number && Key is not ("position_x" or "position_y"));
    public double Minimum => Number?.Min ?? (!IntegerOnly ? int.MinValue :
        Key is "loop_count" or "max_iterations" or "scroll_interval" or "trigger_interval" ? 1 : 0);
    public double Maximum => Number?.Max ?? int.MaxValue;
    public double Step => Number is { Integer: false } ? .1 : 1d;
    public string Unit { get; init; } = string.Empty;

    public ObservableCollection<InspectorOption> Options { get; } = [];

    public bool IsMultiline { get; init; }
    public bool ExcludeZero { get; init; }

    private string? _helpText;
    public string? HelpText { get => _helpText; init => _helpText = value; }

    public string? SourceCaption { get; private set; }
    public string? SourceKey { get; private set; }
    public bool Linked => SourceKey is not null;

    internal void SetSource(string inputName, PinViewModel output)
    {
        SourceKey = inputName;
        if (inputName == "position" && output.Name == "center" &&
            output.Owner.NodeKind is NodeKind.FindImage or NodeKind.WaitImage)
            SetProperty(ref _helpText, "未找到图片时跳过本次鼠标操作，不使用手填坐标。", nameof(HelpText));
        string value = output.Owner switch
        {
            NumberNodeViewModel { IsLiteral: true } n => n.DefaultText("literal"),
            NumberNodeViewModel { Spec.Randomized: true } n => n.Description,
            VariableNodeViewModel v => v.Binding.Name,
            _ => output.DisplayName,
        };
        string name = string.IsNullOrWhiteSpace(output.Owner.Title) ? "路由点" : output.Owner.Title;
        SourceCaption = string.IsNullOrWhiteSpace(value) ? name : $"{name}  /  {value}";
        OnPropertyChanged(nameof(SourceCaption));
        OnPropertyChanged(nameof(SourceKey));
        OnPropertyChanged(nameof(Linked));
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    public bool IsValid { get => _isValid; private set => SetProperty(ref _isValid, value); }
    public string ValidationMessage => IsValid ? string.Empty : _validationError ?? "请输入有效数字";
    private string? _validationError;

    internal void SetFeedback(string hint, string? error)
    {
        _validationError = error;
        IsValid = error == null;
        SetProperty(ref _helpText, error ?? hint, nameof(HelpText));
        OnPropertyChanged(nameof(ValidationMessage));
    }

    public double NumericValue
    {
        get => double.TryParse(_value, NumberStyles.Float, CultureInfo.CurrentCulture, out var n) && double.IsFinite(n) ? n : 0;
        set { if (Kind == InspectorFieldKind.Number) Value = value.ToString(CultureInfo.CurrentCulture); }
    }

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                IsValid = Kind != InspectorFieldKind.Number ||
                    (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) &&
                     double.IsFinite(number) && (!ExcludeZero || number != 0) && Number?.Check(number) is null);
                OnPropertyChanged(nameof(NumericValue));
                OnPropertyChanged(nameof(ValidationMessage));
                Changed?.Invoke(this);
            }
        }
    }

    public bool BooleanValue
    {
        get => _booleanValue;
        set
        {
            if (SetProperty(ref _booleanValue, value))
                Changed?.Invoke(this);
        }
    }

    public string? SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (SetProperty(ref _selectedOption, value))
                Changed?.Invoke(this);
        }
    }

    internal event Action<InspectorFieldViewModel>? Changed;

    internal void SetText(string value, bool notify = false)
    {
        if (notify)
        {
            Value = value;
            return;
        }

        _value = value;
        OnPropertyChanged(nameof(Value));
    }

    internal void SetBoolean(bool value, bool notify = false)
    {
        if (notify)
        {
            BooleanValue = value;
            return;
        }

        _booleanValue = value;
        OnPropertyChanged(nameof(BooleanValue));
    }

    internal void SetOptions(IEnumerable<InspectorOption> options, string? selectedOption)
    {
        Options.Clear();
        foreach (InspectorOption option in options)
            Options.Add(option);

        _selectedOption = selectedOption;
        OnPropertyChanged(nameof(SelectedOption));
    }
}

public sealed class InspectorSectionViewModel : ObservableObject
{
    private readonly Action<string, bool>? _saveState;
    private bool _isExpanded;
    internal InspectorSectionViewModel(string title, string schemaKey, Func<string, bool?>? loadState, Action<string, bool>? saveState)
    {
        Title = title;
        SchemaKey = schemaKey;
        _saveState = saveState;
        _isExpanded = loadState?.Invoke(schemaKey) ?? (!title.Contains("高级", StringComparison.OrdinalIgnoreCase)
            && !title.Contains("调试", StringComparison.OrdinalIgnoreCase)
            && !title.Contains("advanced", StringComparison.OrdinalIgnoreCase)
            && !title.Contains("debug", StringComparison.OrdinalIgnoreCase));
    }

    public string Title { get; }
    public string SchemaKey { get; }
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (SetProperty(ref _isExpanded, value)) _saveState?.Invoke(SchemaKey, value); }
    }
    public string DisplayTitle => Title;

    public ObservableCollection<InspectorFieldViewModel> Fields { get; } = [];
}

// WPF falls back to PropertyDescriptor.AddValueChanged for plain CLR
// sources. The descriptor then retains the section callbacks and closed
// editor surface. Implement INotifyPropertyChanged even for get-only lists.
public sealed class InspectorViewModel : ObservableObject
{
    public ObservableCollection<InspectorSectionViewModel> Sections { get; } = [];

    private NodeBaseViewModel? _node;
    private bool _structured;
    public NodeBaseViewModel? Node { get => _node; private set => SetProperty(ref _node, value); }
    private string _schemaKey = "default";
    private Func<string, bool?>? _loadSectionState;
    private Action<string, bool>? _saveSectionState;
    private Func<NodeBaseViewModel, string>? _schemaKeyResolver;

    public bool IsStructured { get => _structured; private set => SetProperty(ref _structured, value); }

    internal void ConfigureSectionStateStore(Func<string, bool?>? loadState, Action<string, bool>? saveState)
    {
        _loadSectionState = loadState;
        _saveSectionState = saveState;
    }

    internal void ConfigureSchemaKeyResolver(Func<NodeBaseViewModel, string>? resolver) => _schemaKeyResolver = resolver;

    internal event Action<InspectorFieldViewModel>? FieldChanged;

    internal void Reset(NodeBaseViewModel? node)
    {
        foreach (InspectorSectionViewModel section in Sections)
        {
            foreach (InspectorFieldViewModel field in section.Fields)
                field.Changed -= OnFieldChanged;
        }

        Sections.Clear();
        Node = node;
        _schemaKey = node is null ? "default" : _schemaKeyResolver?.Invoke(node) ?? node.GetType().FullName ?? "default";
        IsStructured = false;
    }

    internal InspectorSectionViewModel AddSection(string title)
    {
        var key = $"{_schemaKey}:{title}";
        var section = new InspectorSectionViewModel(title, key, _loadSectionState, _saveSectionState);
        Sections.Add(section);
        return section;
    }

    internal InspectorFieldViewModel AddField(
        InspectorSectionViewModel section,
        string key,
        string label,
        InspectorFieldKind kind,
        string value = "",
        bool booleanValue = false,
        bool isEnabled = true,
        bool multiline = false,
        string? helpText = null,
        GraphCore.NumberInput? number = null,
        string unit = "",
        bool excludeZero = false)
    {
        var field = new InspectorFieldViewModel(key, label, kind)
        {
            IsEnabled = isEnabled,
            IsMultiline = multiline,
            Number = number,
            Unit = unit,
            ExcludeZero = excludeZero,
            HelpText = helpText,
        };
        field.SetText(value);
        field.SetBoolean(booleanValue);
        field.Changed += OnFieldChanged;
        section.Fields.Add(field);
        IsStructured = true;
        return field;
    }

    internal InspectorFieldViewModel AddEnumField(
        InspectorSectionViewModel section,
        string key,
        string label,
        IEnumerable<InspectorOption> options,
        string? selectedOption,
        bool isEnabled = true,
        string? helpText = null)
    {
        InspectorFieldViewModel field = AddField(
            section,
            key,
            label,
            InspectorFieldKind.Enum,
            isEnabled: isEnabled,
            helpText: helpText);
        field.SetOptions(options, selectedOption);
        return field;
    }

    internal InspectorFieldViewModel? Find(string key) =>
        Sections.SelectMany(section => section.Fields)
            .FirstOrDefault(field => string.Equals(field.Key, key, StringComparison.Ordinal));

    private void OnFieldChanged(InspectorFieldViewModel field)
    {
        if (!field.IsValid)
        {
            var section = Sections.FirstOrDefault(item => item.Fields.Contains(field));
            if (section is not null)
                section.IsExpanded = true;
        }
        FieldChanged?.Invoke(field);
    }
}

public interface INodeInspectorProvider
{
    bool CanHandle(NodeBaseViewModel node);

    void Load(NodeBaseViewModel node, InspectorViewModel inspector);

    void Apply(NodeBaseViewModel node, InspectorViewModel inspector);
}
