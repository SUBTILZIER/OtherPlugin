using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Graph;

public sealed class ValueToolNodeViewModel : NodeBaseViewModel
{
    private Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private ValueInput[] _fields = [];
    public ValueTool Spec { get; private set; }
    public PinKind? ArrayKind => ArrayToolCatalog.Supports(NodeKind)
        ? Spec.Pins.First(p => ArrayKinds.IsTyped(p.Kind)).Kind : null;
    public bool IsMakeArray => NodeKind == NodeKind.MakeArray;
    internal bool CanChangeArrayType => ArrayKind.HasValue &&
        !InputPins.Concat(OutputPins).Any(p => p.HasConnection && IsTypeDependent(p));
    internal bool IsTypeDependent(PinViewModel pin) => ArrayKinds.IsTyped(pin.Kind) ||
        (pin.IsInput ? pin.Name == "item" || IsMakeArray :
            pin.Name == "value" && NodeKind is NodeKind.ArrayGet or NodeKind.ArrayRandom);
    internal bool HasArrayDefaults => Fields.Any(f =>
        (ArrayKinds.IsTyped(f.Kind) || f.Name == "item" || IsMakeArray) && Default(f.Name) != f.Initial);

    internal void ChangeArrayType(PinKind type)
    {
        if (ArrayKind == type) return;
        if (!CanChangeArrayType) throw new InvalidOperationException("断开相关数据线后再更改数组类型。");
        var keep = Fields.Where(a => !ArrayKinds.IsArray(a.Kind) && a.Name != "item" && !IsMakeArray)
            .ToDictionary(a => a.Name, a => Default(a.Name), StringComparer.Ordinal);
        Spec = ArrayToolCatalog.For(NodeKind, type, Fields.Count);
        Build(Spec.Arguments, keep);
        foreach (var input in Spec.Arguments) InputPins.Single(p => p.Name == input.Name).SetDataKind(input.Kind);
        foreach (var output in Spec.Outputs) OutputPins.Single(p => p.Name == output.Name).SetDataKind(output.Kind);
        foreach (var pin in InputPins) pin.UpdateLiteral();
        OnPropertyChanged(nameof(ArrayKind));
        RefreshDescription();
    }

    private bool Resize(int size)
    {
        if (!IsMakeArray || size is < 1 or > ArrayToolCatalog.MaximumPins) return false;
        Spec = ArrayToolCatalog.For(NodeKind, ArrayKind!.Value, size);
        Build(Spec.Arguments, _values);
        RefreshDescription();
        return true;
    }
    public override bool CanRemoveDynamicPin => IsMakeArray && Fields.Count > 1;
    public override string? GetLastDynamicPinName() => CanRemoveDynamicPin ? Fields[^1].Name : null;
    public override bool RemoveLastDynamicPin() => CanRemoveDynamicPin && Resize(Fields.Count - 1);
    public override string RemoveDynamicPinToolTip => "移除最后一个数组元素和连线";
    public override NodeKind NodeKind => Spec.Kind;
    public override string NodeTypeKey => Spec.TypeKey;
    public override double Width => IsOperatorCard ? 208 : IsCastCard ? NodeKind == NodeKind.FloatToText ? 244 : 212 :
        IsFormat ? 326 : NodeKind is NodeKind.MakeColor or NodeKind.ColorLerp or NodeKind.ColorNearlyEqual or NodeKind.SelectColor ? 332 : 284;
    public bool IsFormat => NodeKind == NodeKind.FormatText;
    public override bool CanAddDynamicPin => IsMakeArray ? Fields.Count < ArrayToolCatalog.MaximumPins : Parsed is { Error: null } && Parsed.Names.Count < TextPattern.MaxArguments &&
        Fields.Count < 2 * TextPattern.MaxArguments && Pattern.Length <= TextPattern.MaxLength - 10;
    public override string AddDynamicPinToolTip => IsMakeArray ? "添加数组元素" : "在模板末尾添加一个参数";
    public override bool AddDynamicPin()
    {
        if (!CanAddDynamicPin) return false;
        if (IsMakeArray) return Resize(Fields.Count + 1);
        string name = TextPattern.NextName(Fields.Select(f => f.Label));
        return ChangePattern(Pattern + (Pattern.Length == 0 ? "" : " ") + "{" + name + "}");
    }

    public string Pattern { get; private set; } = "";
    public TextPattern? Parsed { get; private set; }
    public IReadOnlyList<ValueInput> Fields => _fields;
    public IEnumerable<ValueInput> Unused => IsFormat && Parsed is { Error: null }
        ? _fields.Skip(Parsed.Names.Count) : [];

    public ValueToolNodeViewModel(string id, ValueTool spec, string? pattern = null,
        IReadOnlyDictionary<string, string>? saved = null) : base(id, spec.Title)
    {
        Spec = spec;
        foreach (var pin in spec.Outputs) AddOutput(pin.Name, pin.Label, pin.Kind);
        if (IsFormat)
        {
            Pattern = pattern ?? TextPattern.Initial;
            Parsed = TextPattern.Parse(Pattern);
            var retained = saved?.Keys.Where(k => k.StartsWith("arg_", StringComparison.Ordinal)
                && TextPattern.IsName(k[4..])).Select(k => k[4..]) ?? [];
            Build(ActiveNames().Concat(retained).Distinct(StringComparer.Ordinal)
                .Take(TextPattern.MaxArguments * 2).Select(ValueToolCatalog.Argument).ToArray(), saved);
        }
        else Build(spec.Arguments, saved);
        RefreshDescription();
    }

    private IEnumerable<string> ActiveNames() => Parsed is { Error: null } ? Parsed.Names : [];

    // Pin identity follows the parameter name, never the position in the sentence.
    // Incomplete edits leave existing wires intact. An unused wired argument stays
    // visible until the user restores its name or explicitly removes it.
    internal bool ChangePattern(string text, bool dropUnused = false)
    {
        if (!IsFormat || (text == Pattern && !dropUnused)) return false;
        var parsed = TextPattern.Parse(text);
        if (parsed.Error is null)
        {
            var keep = _fields.Where(a => !dropUnused && (Connected(a.Name) || Default(a.Name).Length > 0));
            var next = parsed.Names.Concat(keep.Select(a => a.Label)).Distinct(StringComparer.Ordinal)
                .Select(ValueToolCatalog.Argument).ToArray();
            if (next.Length > TextPattern.MaxArguments * 2) return false;
            bool changed = Parsed?.Error is not null || Parsed?.Names.Count != parsed.Names.Count || !_fields.SequenceEqual(next);
            Parsed = parsed;
            if (changed) Build(next, _values);
        }
        Pattern = text;
        Parsed = parsed;
        RefreshDescription();
        return true;
    }

    private void Build(ValueInput[] fields, IReadOnlyDictionary<string, string>? saved)
    {
        _fields = fields;
        _values = fields.ToDictionary(f => f.Name, f => saved?.GetValueOrDefault(f.Name) ?? f.Initial, StringComparer.Ordinal);
        var old = InputPins.ToDictionary(p => p.Name, StringComparer.Ordinal);
        for (int i = InputPins.Count - 1; i >= 0; i--)
            if (!_values.ContainsKey(InputPins[i].Name)) InputPins.RemoveAt(i);
        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            if (!old.TryGetValue(f.Name, out var pin)) pin = InsertInput(i, f.Name, f.Label, f.Kind);
            else if (InputPins[i] != pin) InputPins.Move(InputPins.IndexOf(pin), i);
            if (IsFormat)
                pin.UpdateDisplayName(i < Parsed!.Names.Count && Parsed.Error is null ? f.Label : "未用 · " + f.Label);
            pin.AnchorPoint = default;
        }
        OnPropertyChanged(nameof(Height));
    }

    public string Default(string key) => _values[key];

    internal string SummaryFor(string key)
    {
        string text = _values.GetValueOrDefault(key, "");
        if (FindPin(key)?.Kind == PinKind.Float && double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var real))
            return NumberText.Float(real, culture:System.Globalization.CultureInfo.CurrentCulture);
        if (text.Length == 0) return "输入";
        return (text.Length <= 32 ? text : text[..32] + "…").ReplaceLineEndings("↵");
    }
    public Dictionary<string, string> Snapshot() => new(_values, StringComparer.Ordinal);
    public bool Connected(string name) => InputPins.Any(p => p.Name == name && p.HasConnection);

    internal void SetDefault(string key, string value)
    {
        if (!_values.TryGetValue(key, out var old) || value == old || Connected(key)) return;
        _values[key] = value;
        InputPins.FirstOrDefault(p => p.Name == key)?.UpdateLiteral();
        RefreshDescription();
    }

    public override void RefreshDescription()
    {
        string summary = IsFormat ? Pattern : Spec.Symbol;
        if (ArrayKind is { } array)
            summary = VariableBinding.TypeLabel(array) + (IsMakeArray ? $" · {Fields.Count} 项" : "");
        if (Parsed?.Error is not null) summary = "模板有误";
        Description = summary.Length == 0 ? Spec.Symbol : summary.ReplaceLineEndings(" ↵ ");
        OnPropertyChanged(nameof(Pattern));
        OnPropertyChanged(nameof(Parsed));
        OnPropertyChanged(nameof(CanAddDynamicPin));
        OnPropertyChanged(nameof(CanRemoveDynamicPin));
    }
}
