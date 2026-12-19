using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Dependencies of one data evaluation, not simply all connected pins.
/// Unknown choices must not become compile errors, nor be assumed safe when
/// starting mid-graph without the values from any previous actions.</summary>
internal sealed class DataInputReads(GraphExecutionPlan plan)
{
    internal NumericInputAnalysis Numbers { get; } = new(plan);

    // The iteration publishes the current index/item (and running count) before
    // testing its condition, never before reading the collection or loop bounds.
    internal static bool LoopTest(GraphRuntimeNode node, string pin, GraphRuntimeConnection source) =>
        source.SourceNodeId == node.Id && IterationCatalog.IsLoop(node.NodeKind) &&
        pin == FlowSemantics.Condition(node.NodeKind) && source.SourcePinName is "index" or "item" or "count";

    internal IEnumerable<GraphRuntimeConnection> Sources(GraphRuntimeConnection input, bool includeConditional = false)
    {
        if (plan.Index.GetNode(input.TargetNodeId) is { } target && Reads(target, input.TargetPinName) == false)
            yield break;
        var pending = new Stack<GraphRuntimeConnection>();
        var seen = new HashSet<(string Id, string Pin)>();
        pending.Push(input);
        while (pending.TryPop(out var wire))
        {
            if (!seen.Add((wire.SourceNodeId, wire.SourcePinName))) continue;
            var source = plan.Index.GetNode(wire.SourceNodeId);
            if (source is null || source.NodeKind != NodeKind.Reroute && !NodeTraits.IsPure(source.NodeKind))
            {
                yield return wire;
                continue;
            }
            foreach (var upstream in plan.Index.GetNonExecutionInputs(source.Id))
                if (Reads(source, upstream.TargetPinName) ?? includeConditional)
                    pending.Push(upstream);
        }
    }

    internal GraphRuntimeConnection Origin(GraphRuntimeConnection wire)
    {
        for (int i = 0; i < 256 && plan.Index.GetNode(wire.SourceNodeId)?.NodeKind == NodeKind.Reroute; i++)
        {
            if (plan.Index.GetInputConnection(wire.SourceNodeId, "in") is not { } prior) break;
            wire = prior;
        }
        return wire;
    }

    internal bool Computed(GraphRuntimeConnection input) =>
        plan.Index.GetNode(Origin(input).SourceNodeId) is { } source && NodeTraits.IsPure(source.NodeKind);

    // true = required, false = inactive, null = decided at runtime.
    internal bool? Reads(GraphRuntimeNode node, string pin)
    {
        switch (node.NodeKind)
        {
            case NodeKind.WhileLoop when pin == "max_iterations":
                return node.WhileLoopMode != WhileLoopMode.Infinite;
            case NodeKind.ForRange or NodeKind.ForEachLoop when pin == FlowSemantics.Condition(node.NodeKind):
                // Bounds are read on entry. No first pass means no condition sample.
                try { return ScriptFlow.KnownLoopCount(plan, node) != 0; }
                catch (FormatException) { return null; }
            case NodeKind.FormatText:
                // Unused placeholders deliberately keep their wires for undo and
                // subsequent edits. Escaped braces aren't placeholders.
                var pattern = node.Pattern ?? TextPattern.Parse(node.Text ?? "");
                return pattern.Error == null ? pattern.Names.Any(n => TextPattern.Pin(n) == pin) : null;
            case NodeKind.ArrayShuffle when pin == "seed":
                return Flag(node, "seeded", false);
            case NodeKind.ArraySet or NodeKind.ArrayInsert when pin == "item":
                return ReadsElement(node);
            case NodeKind.SelectInteger or NodeKind.SelectFloat or NodeKind.SelectBoolean or
                NodeKind.SelectText or NodeKind.SelectArray or NodeKind.SelectPoint or NodeKind.SelectColor or
                NodeKind.SelectRect or NodeKind.SelectImage or NodeKind.SelectWindowValue or NodeKind.SelectDate:
                if (pin == "condition") return true;
                if (Flag(node, "condition", true) is not bool a) return null;
                return pin == (node.NodeKind == NodeKind.SelectArray ? a ? "items" : "other" : a ? "a" : "b");
            default:
                return true;
        }
    }

    private bool? Flag(GraphRuntimeNode node, string pin, bool fallback)
    {
        if (plan.Index.HasInputConnection(node.Id, pin)) return ScriptFlow.WiredFlag(plan, node, pin);
        if (node.NodeKind is NodeKind.SelectInteger or NodeKind.SelectFloat)
            return (node.NumericInputs?.GetValueOrDefault(pin, 1) ?? 1) == 1;
        if (node.ValueInputs?.GetValueOrDefault(pin) is not string raw) return fallback;
        return raw.Trim() switch { "0" => false, "1" => true, _ => bool.TryParse(raw, out bool b) ? b : null };
    }

    private bool? ReadsElement(GraphRuntimeNode node)
    {
        int index;
        if (plan.Index.HasInputConnection(node.Id, "index"))
        {
            if (Numbers.FixedInput(node, "index") is not double n || !double.IsInteger(n) ||
                n is < int.MinValue or > int.MaxValue) return null;
            index = (int)n;
        }
        else if (!int.TryParse(node.ValueInputs?.GetValueOrDefault("index") ?? "0", NumberStyles.Integer,
            CultureInfo.InvariantCulture, out index)) return null;
        if (index < 0) return false;
        if (index == 0 && node.NodeKind == NodeKind.ArrayInsert) return true;
        return Length(node) is int count ? ArrayToolCatalog.ValidIndex(node.NodeKind, index, count) : null;
    }

    // Follow only sources whose length is fixed without reading their elements.
    // A variable, for example, can change between two visits to the same node.
    private int? Length(GraphRuntimeNode node)
    {
        for (int depth = 0; depth < 128; depth++)
        {
            if (plan.Index.GetInputConnection(node.Id, "items") is not { } input)
            {
                try
                {
                    return ArrayValue.Parse(node.ArrayKind ?? PinKind.StringArray,
                        node.ValueInputs?.GetValueOrDefault("items") ?? "[]").Count;
                }
                catch (FormatException) { return null; } // The field validator reports malformed JSON.
            }
            var wire = Origin(input);
            if (wire.SourcePinName != "value" ||
                plan.Index.GetNode(wire.SourceNodeId) is not { Disabled: false } source) return null;
            if (source.NodeKind == NodeKind.ArrayClear) return 0;
            if (source.NodeKind == NodeKind.MakeArray)
                return source.ValueInputs is { Count: > 0 } values ? values.Count : 2;
            if (source.NodeKind is not (NodeKind.ArrayLiteral or NodeKind.ArrayReverse or
                NodeKind.ArrayShuffle or NodeKind.ArraySort or NodeKind.ArraySwap or NodeKind.ArraySet)) return null;
            node = source;
        }
        return null;
    }
}
