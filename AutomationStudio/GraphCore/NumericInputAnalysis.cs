using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Conservative checks for wired numeric parameters. This pass never
/// samples a random source, executes a node or guesses the value of a variable.</summary>
internal sealed class NumericInputAnalysis(GraphExecutionPlan plan)
{
    private readonly record struct Interval(double Minimum, double Maximum)
    {
        public double? Exact => Minimum == Maximum ? Minimum : null;
        public override string ToString() => Exact is { } value ? $"{value:G8}" : $"{Minimum:G8}～{Maximum:G8}";
    }

    private readonly Dictionary<string, Interval?> _known = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double?> _fixed = new(StringComparer.Ordinal);

    // Control flow requires proof of both availability and the exact number.
    // An interval used by range diagnostics alone doesn't supply that proof.
    internal double? FixedInput(GraphRuntimeNode node, string key)
    {
        if (plan.Index.GetInputConnection(node.Id, key) is not { } wire) return Literal(node, key);
        if (plan.Index.GetNode(wire.SourceNodeId) is not { Disabled: false } source ||
            !PinCompatibility.Accepts(wire.SourcePinKind, wire.TargetPinKind)) return null;
        if (source.NodeKind == NodeKind.Reroute)
        {
            if (wire.SourcePinName != "out" || source.RoutedKind != wire.SourcePinKind ||
                !plan.Index.HasInputConnection(source.Id, "in")) return null;
        }
        else if (wire.SourcePinName != "value" || NumericCatalog.Find(source.NodeKind)?.Output != wire.SourcePinKind)
            return null;

        if (_fixed.TryGetValue(source.Id, out var cached)) return cached;
        if (_visiting.Count >= 128 || !_visiting.Add(source.Id)) return null;
        try { return _fixed[source.Id] = EvaluateFixed(source); }
        finally { _visiting.Remove(source.Id); }
    }

    private double? EvaluateFixed(GraphRuntimeNode node)
    {
        if (node.NodeKind == NodeKind.Reroute) return FixedInput(node, "in");
        if (NumericCatalog.Find(node.NodeKind) is not { Output: PinKind.Integer or PinKind.Float } spec) return null;
        // Match the runtime's lazy Select. Never inspect an unchosen input.
        if (node.NodeKind is NodeKind.SelectInteger or NodeKind.SelectFloat)
        {
            if (plan.Index.HasInputConnection(node.Id, "condition") ||
                Literal(node, "condition") is not double flag || flag is not (0 or 1)) return null;
            var selected = spec.Arguments[flag == 1 ? 1 : 2];
            return FixedInput(node, selected.Name) is double value && selected.Check(value) == null ? value : null;
        }
        Span<double> args = stackalloc double[Math.Max(3, spec.Arguments.Length)];
        args.Clear();
        for (int i = 0; i < spec.Arguments.Length; ++i)
        {
            var arg = spec.Arguments[i];
            if (!arg.Connectable && plan.Index.HasInputConnection(node.Id, arg.Name)) return null;
            if (FixedInput(node, arg.Name) is not double value || arg.Check(value) != null) return null;
            args[i] = value;
        }
        return NumericEvaluator.FixedResult(node, spec, args);
    }

    public double? Literal(GraphRuntimeNode node, string key)
    {
        if (plan.Index.GetInputConnection(node.Id, key) is { } wire) return Bounds(wire.SourceNodeId)?.Exact;
        if (node.NumericInputs?.TryGetValue(key, out var value) == true) return value;
        return NumericCatalog.Find(node.NodeKind)?.Arguments.FirstOrDefault(a => a.Name == key)?.Initial;
    }

    private Interval? Bounds(string id)
    {
        if (_known.TryGetValue(id, out var cached)) return cached;
        if (_visiting.Count >= 128 || !_visiting.Add(id)) return null;
        try
        {
            var node = plan.Index.GetNode(id);
            return _known[id] = node is null ? null : Infer(node);
        }
        finally { _visiting.Remove(id); }
    }

    private Interval? Infer(GraphRuntimeNode node)
    {
        if (node.NodeKind == NodeKind.Reroute)
            return plan.Index.GetInputConnection(node.Id, "in") is { } wire ? Bounds(wire.SourceNodeId) : null;
        if (NumericCatalog.Find(node.NodeKind) is null) return null;
        if (node.NodeKind == NodeKind.IntegerToFloat) return RangeOfInput("input");
        if (node.NodeKind is NodeKind.IntegerConstant or NodeKind.FloatConstant)
            return Literal(node, "literal") is { } value && double.IsFinite(value) ? new(value, value) : null;
        if (node.NodeKind is NodeKind.RandomInteger or NodeKind.RandomFloat or NodeKind.RandomSteppedInteger or NodeKind.StreamFloat or NodeKind.StreamInteger)
        {
            if (Literal(node, "min") is not { } lo || Literal(node, "max") is not { } hi ||
                !double.IsFinite(lo) || !double.IsFinite(hi) || lo > hi) return null;
            if (node.NodeKind is NodeKind.RandomFloat or NodeKind.StreamFloat && hi > lo) hi = Math.BitDecrement(hi);
            if (node.NodeKind == NodeKind.RandomSteppedInteger &&
                Literal(node, "step") is { } step && step >= 1 && double.IsFinite(step))
                hi = lo + Math.Floor((hi - lo) / step) * step;
            return new(lo, hi);
        }
        if (node.NodeKind is NodeKind.SelectInteger or NodeKind.SelectFloat)
        {
            if (!plan.Index.HasInputConnection(node.Id, "condition"))
            {
                string pin = Literal(node, "condition") == 1 ? "a" : "b";
                return RangeOfInput(pin);
            }
            if (RangeOfInput("a") is { } a && RangeOfInput("b") is { } b)
                return new(Math.Min(a.Minimum, b.Minimum), Math.Max(a.Maximum, b.Maximum));
        }
        if (node.NodeKind is NodeKind.MathRound or NodeKind.MathTruncate or NodeKind.MathFloor or NodeKind.MathCeiling &&
            RangeOfInput("input") is { } input)
        {
            double Round(double value) => node.NodeKind switch
            {
                NodeKind.MathRound => Math.Round(value, MidpointRounding.AwayFromZero),
                NodeKind.MathTruncate => Math.Truncate(value),
                NodeKind.MathFloor => Math.Floor(value),
                _ => Math.Ceiling(value),
            };
            return new(Round(input.Minimum), Round(input.Maximum));
        }
        return null;

        Interval? RangeOfInput(string key)
        {
            if (plan.Index.GetInputConnection(node.Id, key) is { } incoming) return Bounds(incoming.SourceNodeId);
            return Literal(node, key) is { } v && double.IsFinite(v) ? new(v, v) : null;
        }
    }

    public void CheckConsumer(GraphRuntimeNode node, ICollection<GraphValidationIssue> issues)
    {
        if (node.Disabled) return;
        switch (node.NodeKind)
        {
            case NodeKind.Delay:
                Check("delay_ms", "等待时长", 0);
                break;
            case NodeKind.ForLoop:
                Check("loop_count", "循环次数", 1);
                break;
            case NodeKind.WhileLoop when node.WhileLoopMode != WhileLoopMode.Infinite:
                Check("max_iterations", "最大次数", 1);
                break;
            case NodeKind.WaitImage or NodeKind.WaitImageDisappear or NodeKind.WaitWindow:
                Check(WaitInputs.Timeout, "超时时间", 0);
                Check(WaitInputs.Interval, "检测间隔", WaitInputs.MinimumInterval(node.NodeKind));
                if (node.NodeKind != NodeKind.WaitWindow) Check(WaitInputs.Threshold, "相似度阈值", 1, 100);
                break;
            case NodeKind.DoN:
                Check("limit", "放行次数", 0);
                break;
            case NodeKind.WaitUntil:
                Check(WaitInputs.Timeout, "超时时间", 0);
                Check(WaitInputs.Interval, "检测间隔", 10);
                break;
            case NodeKind.FindImage:
                Check(WaitInputs.Threshold, "相似度阈值", 1, 100);
                break;
        }

        void Check(string pin, string label, int minimum, int maximum = int.MaxValue)
        {
            if (plan.Index.GetInputConnection(node.Id, pin) is not { } wire) return;
            Interval? known = Bounds(wire.SourceNodeId);
            if (known == null && FixedInput(node, pin) is double exact) known = new(exact, exact);
            if (known is not { } range || range.Minimum >= minimum && range.Maximum <= maximum) return;
            bool invalid = range.Maximum < minimum || range.Minimum > maximum;
            string message = $"「{node.Title}」{label}的来源为 {range}，" +
                (invalid ? "超出" : "可能超出") + $"有效范围 {minimum}～{maximum}。请检查上游或使用「限制范围」。";
            issues.Add(new GraphValidationIssue(invalid ? GraphValidationSeverity.Error : GraphValidationSeverity.Warning, message)
            {
                NodeId = node.Id,
            });
        }
    }
}
