using System.Globalization;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Graph;

public sealed class NumberNodeViewModel : NodeBaseViewModel
{
    private readonly Dictionary<string, double> _defaults = new(StringComparer.Ordinal);

    public NumberNodeViewModel(string id, NumberSpec spec, IReadOnlyDictionary<string, double>? saved = null)
        : base(id, spec.Title)
    {
        Spec = spec;
        foreach (var input in spec.Arguments)
        {
            _defaults[input.Name] = saved?.GetValueOrDefault(input.Name, input.Initial) ?? input.Initial;
            if (input.Connectable) AddInput(input.Name, input.Label, input.Kind);
        }
        AddOutput("value", spec.OutputLabel, spec.Output);
        RefreshDescription();
    }

    public NumberSpec Spec { get; }
    public override NodeKind NodeKind => Spec.Kind;
    public override string NodeTypeKey => Spec.TypeKey;
    public override double Width => IsOperatorCard ? 196 : IsCastCard ? 212 : IsLiteral ? 182 : Spec.Arguments.Length >= 5 ? 268 : 238;
    public bool IsLiteral => Spec.Kind is NodeKind.IntegerConstant or NodeKind.FloatConstant;
    public bool ShowExpression => !IsLiteral && !Spec.Randomized;
    public double Default(string key) => _defaults[key];
    public string DefaultText(string key) => NumberText.Literal(Default(key),
        Spec.Arguments.First(a => a.Name == key).Kind, CultureInfo.CurrentCulture);
    public Dictionary<string, double> Snapshot() => new(_defaults, StringComparer.Ordinal);

    public bool Connected(string name) => InputPins.Any(p => p.Name == name && p.HasConnection);
    public string? ValidationError => Spec.Check(name => Connected(name) ? null : _defaults.GetValueOrDefault(name));

    public bool TrySetDefault(string name, double value)
    {
        if (Spec.Arguments.FirstOrDefault(a => a.Name == name) is not { } arg ||
            Connected(name) || arg.Check(value) is not null) return false;
        if (_defaults[name] == value) return true;
        _defaults[name] = value;
        InputPins.FirstOrDefault(p => p.Name == name)?.UpdateLiteral();
        RefreshDescription();
        return true;
    }

    public override void RefreshDescription()
    {
        string Value(string key) => Connected(key) ? "输入" : DefaultText(key);
        Description = Spec.Kind switch
        {
            NodeKind.IntegerConstant or NodeKind.FloatConstant => Value("literal"),
            NodeKind.RandomInteger or NodeKind.RandomFloat => $"{Value("min")} ～ {Value("max")}",
            NodeKind.RandomChance => Value("chance") + "%",
            NodeKind.RandomSteppedInteger => $"{Value("min")} ～ {Value("max")}  /  {Value("step")}",
            _ => Spec.Symbol,
        };
        OnPropertyChanged(nameof(ValidationError));
    }
}
