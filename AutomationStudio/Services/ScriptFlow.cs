using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

// Symbolic execution shared by compile, configured preflight and continuous
// input detection. Only fold constants: never run a node, adapter or PRNG.
internal static partial class ScriptFlow
{
    internal static bool WaitCannotComplete(GraphExecutionPlan plan, GraphRuntimeNode node) =>
        !node.Disabled && node.NodeKind == NodeKind.WaitUntil && Whole(plan, node, WaitInputs.Timeout, 5000) == 0 &&
        (plan.Index.HasInputConnection(node.Id, "condition") ? ConstantFlag(plan, node, "condition") == false :
            !bool.TryParse(node.ValueInputs?.GetValueOrDefault("condition"), out bool value) || !value);

    internal static string? Inspect(GraphExecutionPlan main, RuntimeAssetLibrary assets, out LoopBounds? bounds)
    {
        bounds = null;
        if (main.Index.FirstNode(NodeKind.Start) is not { } start) return null;
        var proof = new LoopBounds(main, assets);
        var issue = new PathAnalysis(assets, proof).Inspect(main, start.Id);
        if (issue == null) bounds = proof;
        return issue;
    }

    internal static string? KnownPath(GraphExecutionPlan plan, GraphRuntimeNode node) =>
        SelectedPath(plan, node, null);

    internal static bool? WiredFlag(GraphExecutionPlan plan, GraphRuntimeNode node, string pin) =>
        plan.Index.HasInputConnection(node.Id, pin) ? ConstantFlag(plan, node, pin) : null;

    internal static long? KnownLoopCount(GraphExecutionPlan plan, GraphRuntimeNode node) =>
        PathAnalysis.LoopCount(plan, node, out _, out _);

    internal static int? KnownGateLimit(GraphExecutionPlan plan, GraphRuntimeNode node) =>
        Whole(plan, node, "limit", 3) is int limit && limit >= 0 ? limit : null;

    // A later command re-enters a shared gate and invalidates values from its
    // previous invocation. Stop at the first consumer; a possible success, or
    // incomplete exploration, is never enough to prove an invalid graph.
    private sealed class GateRead(string gate, string consumer)
    {
        internal readonly string Gate = gate;
        internal readonly string Consumer = consumer;
        internal bool Reached;
    }

    internal static bool NeverPassedBefore(GraphExecutionPlan plan, string gate, string consumer)
    {
        var read = new GateRead(gate, consumer);
        var walk = new PathAnalysis(null, null, read);
        foreach (var node in plan.Nodes)
            if (node.NodeKind is NodeKind.Start or NodeKind.FunctionEntry or NodeKind.CustomEvent &&
                walk.Inspect(plan, node.Id) != null)
                return false;
        return read.Reached;
    }

    private static string? SelectedPath(GraphExecutionPlan plan, GraphRuntimeNode node, IndexCursor? indices)
    {
        if (node.NodeKind == NodeKind.If)
            return ConstantFlag(plan, node, "condition", indices) is bool choice ? FlowSemantics.Branch(choice) : null;
        if (FlowCatalog.Find(node.NodeKind) is not { IsSwitch: true } spec) return null;
        if (spec.Validate(plan, node) != null) return null;
        var fields = spec.Defaults(node.ValueInputs);
        bool numeric = node.NodeKind == NodeKind.SwitchInteger;
        int? number = numeric ? Whole(plan, node, "selection", 0) : null;
        if (numeric && number == null && IndexCursor.SourceOf(indices, plan, node, "selection") is { } index)
        {
            number = checked((int)index.Value);
            for (int i = 0; i < spec.Count(fields); i++)
                index.Watch(int.Parse(fields[FlowSpec.Case(i)], System.Globalization.CultureInfo.InvariantCulture));
        }
        string? text = numeric ? null : Text(plan, node, "selection", fields["selection"]);
        if (number == null && text == null) return null;
        return spec.Match(spec.Count(fields), key => fields[key], number, text).Pin;
    }

    private static int? Whole(GraphExecutionPlan plan, GraphRuntimeNode node, string pin, int fallback)
    {
        if (!plan.Index.HasInputConnection(node.Id, pin))
            return node.ValueInputs?.GetValueOrDefault(pin) is not { } raw ? fallback :
                int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                    out int result) ? result : null;
        if (Number(plan, node, pin) is not double value ||
            value < int.MinValue || value > int.MaxValue || value != Math.Truncate(value)) return null;
        return (int)value;
    }

    private static GraphRuntimeNode? Source(GraphExecutionPlan plan, GraphRuntimeNode node, string pin) =>
        Source(plan, node, pin, out _);

    private static GraphRuntimeNode? Source(GraphExecutionPlan plan, GraphRuntimeNode node, string pin, out string? output)
    {
        output = null;
        for (int depth = 0; depth < 128; depth++)
        {
            if (plan.Index.GetInputConnection(node.Id, pin) is not { } edge ||
                plan.Index.GetNode(edge.SourceNodeId) is not { Disabled: false } source) return null;
            if (source.NodeKind != NodeKind.Reroute) { output = edge.SourcePinName; return source; }
            node = source;
            pin = "in";
        }
        return null;
    }

    private static double? Number(GraphExecutionPlan plan, GraphRuntimeNode node, string pin) =>
        new NumericInputAnalysis(plan).FixedInput(node, pin);

    private static string? Text(GraphExecutionPlan plan, GraphRuntimeNode node, string pin, string fallback)
    {
        if (!plan.Index.HasInputConnection(node.Id, pin)) return node.ValueInputs?.GetValueOrDefault(pin) ?? fallback;
        if (Source(plan, node, pin) is { NodeKind: NodeKind.TextLiteral } literal &&
            !plan.Index.HasInputConnection(literal.Id, "text"))
            return literal.ValueInputs?.GetValueOrDefault("text") ?? "";
        return null;
    }

    private static bool? ConstantFlag(GraphExecutionPlan plan, GraphRuntimeNode node, string pin,
        IndexCursor? indices = null, int depth = 0)
    {
        if (depth >= 32) return null;
        if (!plan.Index.HasInputConnection(node.Id, pin)) return node.NodeKind == NodeKind.BooleanNot ? node.Flag : node.ConditionValue;
        if (Source(plan, node, pin) is not { } producer) return null;
        if (producer.NodeKind == NodeKind.BooleanNot) return !ConstantFlag(plan, producer, "value", indices, depth + 1);
        if (producer.NodeKind == NodeKind.BooleanLiteral && !plan.Index.HasInputConnection(producer.Id, "input"))
        {
            string literal = producer.ValueInputs?.GetValueOrDefault("input") ?? "False";
            return literal.Trim() switch { "1" => true, "0" => false, _ => bool.TryParse(literal, out bool b) ? b : null };
        }
        if (BlueprintOperator.Find(producer.NodeKind) is not { } op) return null;
        if (op.Type is PinKind.Integer or PinKind.Float)
        {
            var left = IndexCursor.SourceOf(indices, plan, producer, "a");
            var right = IndexCursor.SourceOf(indices, plan, producer, "b");
            if (left != null && right != null) return left == right ? op.Test(0) : null;
            if ((left?.Value ?? Number(plan, producer, "a")) is not double a ||
                (right?.Value ?? Number(plan, producer, "b")) is not double bValue ||
                !double.IsFinite(a) || !double.IsFinite(bValue)) return null;
            left?.Watch(bValue);
            right?.Watch(a);
            return op.Test(op.Type == PinKind.Integer ? ((int)a).CompareTo((int)bValue) : a.CompareTo(bValue));
        }
        if (op.Type == PinKind.String && Text(plan, producer, "a", "") is string lhs &&
            Text(plan, producer, "b", "") is string rhs)
            return op.Test(string.Compare(lhs, rhs, op.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        return null;
    }
}
