using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

/// <summary>Lifetime is one consuming action. A child action (e.g. a loop body)
/// temporarily replaces the observer, so it cannot overwrite its parent's inputs.</summary>
internal sealed record ComparisonSample(string Left, string Right, string Symbol, PinKind Type, bool Result)
{
    public string Expression => $"{Left} {Symbol} {Right} → {Result}";
    public string Detail => $"A / B · {VariableBinding.TypeLabel(Type)}     {Left} {Symbol} {Right}     →     布尔  {Result}";
}

internal sealed class DebugInputCapture : IDisposable
{
    private readonly RuntimeContext _context;
    private readonly DebugInputCapture? _parent;
    private readonly string _consumer;
    private readonly ExecutionJournal.Run _run;
    internal Dictionary<string, long>? SampleOrder { get; private set; }
    internal readonly Dictionary<string, string> Inputs = new(StringComparer.Ordinal);
    internal Dictionary<string, string>? Calculations { get; private set; }
    internal Dictionary<string, string>? Titles { get; private set; }
    internal Dictionary<string, ComparisonSample>? Comparisons { get; private set; }

    public void Compared(GraphRuntimeNode source, GraphCore.BlueprintOperator op, object a, object b, bool result)
    {
        if (Comparisons is { Count: >= 24 } && !Comparisons.ContainsKey(source.Id)) return;
        static string Show(object value) => value is string s ? System.Text.Json.JsonSerializer.Serialize(
            DebugValues.Preview(s), QuotedText) : DebugValues.Preview(value);
        (Comparisons ??= new(StringComparer.Ordinal))[source.Id] = new(Show(a), Show(b), op.Symbol, op.Type, result);
    }

    private static readonly System.Text.Json.JsonSerializerOptions QuotedText = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public DebugInputCapture(RuntimeContext context, string consumer, ExecutionJournal.Run run)
    {
        _run = run;
        _context = context;
        _parent = context.Observation;
        _consumer = consumer;
        context.Observation = this;
    }

    public void Read(GraphRuntimeConnection wire, object value)
    {
        if (wire.TargetNodeId == _consumer && (Inputs.Count < 16 || Inputs.ContainsKey(wire.TargetPinName)))
            Inputs[wire.TargetPinName] = DebugValues.Preview(value);
    }

    public void Computed(GraphRuntimeNode source)
    {
        var tool = GraphCore.ValueToolCatalog.Find(source.NodeKind);
        if (!NodeTraits.IsPure(source.NodeKind) ||
            (Calculations is { Count: >= 24 } && !Calculations.ContainsKey(source.Id))) return;
        var key = source.NodeKind is NodeKind.Compare or NodeKind.BooleanAnd or NodeKind.BooleanOr or NodeKind.BooleanNot
            ? "result" : "value";
        string display;
        if (Comparisons?.TryGetValue(source.Id, out var expression) == true)
            display = expression.Expression;
        else if (tool is { Outputs.Length: > 1 })
        {
            display = string.Join(" · ", tool.Outputs.Select(p => $"{p.Label}: " +
                (_context.TryGetRaw(source.Id, p.Name, out var v) ? DebugValues.Preview(v) : "无值")));
        }
        else if (_context.TryGetRaw(source.Id, key, out var value))
        {
            display = source.NodeKind == NodeKind.FormatText && value is string text
                ? (text.Length <= 512 ? text : text[..512] + "…") : DebugValues.Preview(value);
        }
        else return;
        (Calculations ??= new(StringComparer.Ordinal))[source.Id] = display;
        (SampleOrder ??= new(StringComparer.Ordinal))[source.Id] = _run.NextSampleOrder();
        (Titles ??= new(StringComparer.Ordinal))[source.Id] = source.Title;
    }

    public void Dispose() => _context.Observation = _parent;
}

/// <summary>Text-only, bounded diagnostics. No evaluation and no retained contexts or images.</summary>
internal sealed record DebugValues(IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyDictionary<string, string> Outputs, IReadOnlyList<string> Variables)
{
    internal IReadOnlyDictionary<string, string>? MathValues { get; init; }
    private IReadOnlyDictionary<string, long>? SampleOrder { get; init; }
    internal IReadOnlyDictionary<string, string>? MathTitles { get; init; }
    internal IReadOnlyDictionary<string, ComparisonSample>? Comparisons { get; init; }
    internal IReadOnlyDictionary<string, string>? Labels { get; init; }

    public static DebugValues Capture(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, bool before)
    {
        var capture = before ? null : context.Observation;
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var wire in plan.Index.GetNonExecutionInputs(node.Id).Take(16))
        {
            if (!before)
            {
                // Never look up a previous iteration's cached value for an input
                // skipped by short-circuiting, disabled nodes or a failed action.
                inputs[wire.TargetPinName] = capture?.Inputs.GetValueOrDefault(wire.TargetPinName) ?? "未读取";
                continue;
            }
            var input = wire;
            for (int i = 0; i < 256 && plan.Index.GetNode(input.SourceNodeId)?.NodeKind == NodeKind.Reroute; i++)
            {
                if (plan.Index.GetInputConnection(input.SourceNodeId, "in") is not { } prior) break;
                input = prior;
            }
            var upstream = plan.Index.GetNode(input.SourceNodeId);
            inputs[wire.TargetPinName] = upstream is not null && !NodeTraits.IsPure(upstream.NodeKind) &&
                context.TryGetRaw(input.SourceNodeId, input.SourcePinName, out var value) ? Preview(value) : "待求值";
        }
        if (!node.Disabled)
        {
            if (node.NodeKind == NodeKind.Delay) inputs.TryAdd("delay_ms", Preview(node.DelayMs));
            if (GraphCore.FlowCatalog.Find(node.NodeKind) is { } flow)
                foreach (var setting in flow.Settings.Where(f => f.Wired))
                    inputs.TryAdd(setting.Name,Preview(node.ValueInputs?.GetValueOrDefault(setting.Name) ?? setting.Initial));
            if (GraphCore.WaitInputs.IsWait(node.NodeKind))
            {
                inputs.TryAdd(GraphCore.WaitInputs.Timeout, Preview(GraphCore.WaitInputs.TimeoutOrDefault(node.Number)));
                inputs.TryAdd(GraphCore.WaitInputs.Interval, Preview(GraphCore.WaitInputs.IntervalOrDefault(node.NodeKind, node.Number2)));
                if (node.NodeKind != NodeKind.WaitWindow)
                    inputs.TryAdd(GraphCore.WaitInputs.Threshold, Preview(GraphCore.WaitInputs.ThresholdOrDefault(node.Number3)));
            }
            if (node.NodeKind == NodeKind.FindImage)
                inputs.TryAdd(GraphCore.WaitInputs.Threshold, Preview(GraphCore.WaitInputs.ThresholdOrDefault(node.SimilarityThresholdPercent)));
            if (node.NodeKind == NodeKind.ForRange)
                foreach (var input in GraphCore.IterationCatalog.RangeInputs)
                    inputs.TryAdd(input.Name, NumberText.Literal(node.NumericInputs?.GetValueOrDefault(input.Name, input.Initial) ?? input.Initial, input.Kind));
            if (node.NodeKind == NodeKind.ForEachLoop)
                inputs.TryAdd("items", Preview(node.ValueInputs?.GetValueOrDefault("items") ?? "[]"));
            if (node.NodeKind is NodeKind.ForEachLoop or NodeKind.ForRange or NodeKind.ForLoop)
                inputs.TryAdd("end_condition", Preview(node.ConditionValue));
            if (node.NodeKind == NodeKind.ForLoop) inputs.TryAdd("loop_count", Preview(Math.Max(1, node.LoopCount)));
            if (node.NodeKind == NodeKind.WhileLoop && node.WhileLoopMode == WhileLoopMode.Finite)
                inputs.TryAdd("max_iterations", Preview(node.MaxIterations > 0 ? node.MaxIterations : 10000));
            if (node.NodeKind is NodeKind.If or NodeKind.WhileLoop) inputs.TryAdd("condition", Preview(node.ConditionValue));
        }
        var outputs = before || node.Disabled ? new Dictionary<string, string>() :
            context.GetNodeOutputs(node.Id).Where(p => !p.Key.StartsWith("__", StringComparison.Ordinal)).Take(16)
                .ToDictionary(p => p.Key, p => Preview(p.Value), StringComparer.Ordinal);
        return new(inputs, outputs, context.Variables.Preview())
        {
            Labels = node.PinLabels,
            MathValues = capture?.Calculations,
            SampleOrder = capture?.SampleOrder,
            MathTitles = capture?.Titles,
            Comparisons = capture?.Comparisons,
        };
    }

    // Rows are ordered by entry, not by evaluation: the loop row precedes
    // the body but may contain the very last check that stopped it.
    internal static Dictionary<string, (long Order, string Text, ComparisonSample? Comparison)> LatestSamples(
        IEnumerable<ExecutionStep> steps)
    {
        var latest = new Dictionary<string, (long Order, string Text, ComparisonSample? Comparison)>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (step.Values is not { MathValues: { } values } capture) continue;
            foreach (var (id, text) in values)
            {
                long order = capture.SampleOrder?.GetValueOrDefault(id) ?? step.RunStep;
                if (latest.TryGetValue(id, out var prior) && prior.Order > order) continue;
                latest[id] = (order, text, capture.Comparisons?.GetValueOrDefault(id));
            }
        }
        return latest;
    }

    internal static string Preview(object value)
    {
        string text = RuntimeContext.FormatValue(value);
        if (text.Length > 128) text = text[..128] + "…";
        return text.ReplaceLineEndings(" ");
    }

    public string Describe()
    {
        var lines = new List<string>();
        string Pins(IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string>? names) =>
            string.Join("  ·  ", values.Select(p => $"{names?.GetValueOrDefault(p.Key) ?? p.Key}: {p.Value}"));
        if (Inputs.Count > 0) lines.Add("输入    " + Pins(Inputs, Labels));
        if (Outputs.Count > 0) lines.Add("输出    " + Pins(Outputs, Labels));
        if (MathValues?.Count > 0)
        {
            foreach (var (id, value) in MathValues)
            {
                var label = MathTitles?.GetValueOrDefault(id) ?? id;
                lines.Add("计算    " + label + "    " + (Comparisons?.GetValueOrDefault(id)?.Detail ?? value));
            }
        }
        if (Variables.Count > 0) lines.Add("变量    " + string.Join("  ·  ", Variables));
        return string.Join(Environment.NewLine, lines);
    }
}
