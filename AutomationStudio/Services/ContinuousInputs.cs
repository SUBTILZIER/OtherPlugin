using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

// Inspect execution paths, not data links or every node on the canvas.
// Never evaluate a condition, draw a sample, or start an adapter here.
internal static class ContinuousInputs
{
    internal static bool Candidate(ContentAssetViewModel asset) =>
        asset.EventGraphs.Concat(asset.Functions).Any(g => g.Graph.Nodes.Any(Candidate));

    internal static bool Candidate(NodeFileModel n)
    {
        if (n.Disabled || n.TriggerCount != 0 && n.ScrollDuration != 0 &&
            n.WhileLoopMode == null && n.ScrollAction == null) return false;
        return NodeDescriptorCatalog.FromTypeKey(n.NodeTypeKey) switch
        {
            NodeKind.MouseClick or NodeKind.Keyboard or NodeKind.KeyChord => n.TriggerCount == 0 &&
                !string.Equals(n.NodeTypeKey, "mouse_double_click", StringComparison.OrdinalIgnoreCase),
            NodeKind.ScrollWheel => n.ScrollDuration == 0 &&
                (!Enum.TryParse<ScrollWheelAction>(n.ScrollAction, true, out var action) ||
                    action is ScrollWheelAction.ScrollForward or ScrollWheelAction.ScrollBackward),
            NodeKind.WhileLoop => Enum.TryParse<WhileLoopMode>(n.WhileLoopMode ?? n.ScrollAction, true, out var mode) &&
                mode == WhileLoopMode.Infinite,
            _ => false
        };
    }

    internal static bool NeedsStop(ScriptRunSettings settings) =>
        (settings.LoopMode != ScriptLoopMode.Duration ||
            settings.DurationHours == 0 && settings.DurationMinutes == 0 && settings.DurationSeconds == 0) &&
        (HotkeyAddress.Resolve(settings.StopHotkey) == null ||
            ScriptHotkeyService.SameHotkey(settings.StartHotkey, settings.StopHotkey));

    internal static string Message(string name, string node) =>
        $"「{name}」中的「{node}」可能持续发送输入。请设置独立的终止热键，或改为按时长运行。";

    internal static string? Find(GraphWorkspaceReadModel model, string assetId)
    {
        if (model.DependencyIndex.GetMainEvent(assetId) == null) return null;
        if (!model.GetMainEventReachability(assetId).GraphIds.Any(id =>
            model.DependencyIndex.FindGraph(id)?.Nodes.Any(n => n.PotentialContinuousInput) == true)) return null;
        var preflight = model.ConfiguredPlan(assetId);
        if (preflight.MainPlan is not { } main || preflight.AssetLibrary is not { } assets ||
            main.Index.FirstNode(NodeKind.Start) is not { } start) return null;

        var edges = new Dictionary<string, ILookup<string, GraphRuntimeConnection>>(StringComparer.Ordinal);
        var seen = new HashSet<(string Graph, string Id, bool Repeating)>();
        var pending = new Queue<(GraphExecutionPlan Plan, string Id, bool Repeating)>();
        pending.Enqueue((main, start.Id, false));
        while (pending.TryDequeue(out var path))
        {
            var (plan, id, repeating) = path;
            if (!seen.Add((plan.GraphId, id, repeating)) || plan.Index.GetNode(id) is not { } n) continue;
            if (!edges.TryGetValue(plan.GraphId, out var links))
                edges[plan.GraphId] = links = IterationValidation.ExecutionRoutes(plan)
                    .ToLookup(c => c.SourceNodeId, StringComparer.Ordinal);
            if (n.Disabled)
            {
                if (plan.Index.GetExecutionConnection(id, "exec_out") is { } skip)
                    pending.Enqueue((plan, skip.TargetNodeId, repeating));
                continue;
            }

            bool sends = n.NodeKind switch
            {
                NodeKind.Keyboard => !string.IsNullOrWhiteSpace(n.Key),
                NodeKind.KeyChord => !string.IsNullOrWhiteSpace(n.Text),
                NodeKind.MouseClick => n.HasManualPosition || plan.Index.HasInputConnection(id, "position"),
                NodeKind.ScrollWheel => true,
                _ => false
            };
            bool unlimited = n.NodeKind == NodeKind.ScrollWheel
                ? n.ScrollDuration == 0 && n.ScrollAction is ScrollWheelAction.ScrollForward or ScrollWheelAction.ScrollBackward
                : n.TriggerCount == 0;
            if (sends && (unlimited || repeating)) return string.IsNullOrWhiteSpace(n.Title) ? n.NodeKind.ToString() : n.Title;

            if (n.NodeKind == NodeKind.FunctionCall && n.FunctionId is { } fn &&
                assets.Functions.TryGetValue(fn, out var function) && function.Index.FirstNode(NodeKind.FunctionEntry) is { } entry)
                pending.Enqueue((function, entry.Id, repeating));
            if (n.NodeKind == NodeKind.CustomEventCall && n.CustomEventId is { } eventId &&
                assets.CustomEvents.TryGetValue(eventId, out var target))
                pending.Enqueue((target.Plan, target.EntryNodeId, repeating));
            if (n.NodeKind == NodeKind.ToDo && plan.Index.StaticJump(n) is null)
                foreach (var candidate in plan.Nodes.Where(c => NodeTraits.IsToDoTarget(c.NodeKind)))
                    pending.Enqueue((plan, candidate.Id, repeating));

            if (n.NodeKind == NodeKind.DoN && Whole(plan, n, "limit", 3) == 0) continue;
            string? selected = SelectedPath(plan, n);
            foreach (var edge in links[id])
            {
                if (selected != null && edge.SourcePinName != selected) continue;
                bool body = edge.SourcePinName == "exec_loop_body";
                if (body && ConstantFlag(plan, n, n.NodeKind == NodeKind.WhileLoop ? "condition" : "end_condition") == true)
                    continue;
                if (body && n.NodeKind == NodeKind.ForEachLoop && !plan.Index.HasInputConnection(id, "items") &&
                    ArrayValue.Parse(n.ArrayKind ?? PinKind.StringArray, n.ValueInputs?.GetValueOrDefault("items") ?? "[]").Count == 0)
                    continue;
                if (body && n.NodeKind == NodeKind.ForRange &&
                    IterationCatalog.RangeInputs.All(arg => !plan.Index.HasInputConnection(id, arg.Name)))
                {
                    int Bound(int i)
                    {
                        var arg = IterationCatalog.RangeInputs[i];
                        return (int)(n.NumericInputs?.GetValueOrDefault(arg.Name, arg.Initial) ?? arg.Initial);
                    }
                    if (Bound(2) != 0 && IterationCatalog.Count(Bound(0), Bound(1), Bound(2)) == 0) continue;
                }
                bool again = body && n.NodeKind == NodeKind.WhileLoop && n.WhileLoopMode == WhileLoopMode.Infinite &&
                    !AlwaysBreaks(plan, edge.TargetNodeId);
                pending.Enqueue((plan, edge.TargetNodeId, repeating || again));
            }
        }
        return null;
    }

    // Prove a one-shot loop only on a deterministic path. A conditional
    // exit, nested loop, jump or call must not exempt an input from the guard.
    private static bool AlwaysBreaks(GraphExecutionPlan plan, string id)
    {
        for (int i = 0; i < 128; i++)
        {
            if (plan.Index.GetNode(id) is not { } node) return false;
            if (!node.Disabled && node.NodeKind == NodeKind.LoopBreak) return true;
            string? pin = node.Disabled ? "exec_out" : node.NodeKind switch
            {
                NodeKind.Keyboard or NodeKind.KeyChord or NodeKind.MouseClick or NodeKind.MouseMove or
                NodeKind.ScrollWheel or NodeKind.PrintLog or NodeKind.Delay => "exec_out",
                _ => SelectedPath(plan, node)
            };
            if (pin == null || plan.Index.GetExecutionConnection(id, pin) is not { } next) return false;
            id = next.TargetNodeId;
        }
        return false;
    }

    private static string? SelectedPath(GraphExecutionPlan plan, GraphRuntimeNode node)
    {
        if (node.NodeKind == NodeKind.If)
            return ConstantFlag(plan, node, "condition") is bool choice ? choice ? "exec_true" : "exec_false" : null;
        if (FlowCatalog.Find(node.NodeKind) is not { IsSwitch: true } spec) return null;
        if (spec.Validate(plan, node) != null) return null;
        var fields = spec.Defaults(node.ValueInputs);
        bool numeric = node.NodeKind == NodeKind.SwitchInteger;
        int? number = numeric ? Whole(plan, node, "selection", 0) : null;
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

    private static GraphRuntimeNode? Source(GraphExecutionPlan plan, GraphRuntimeNode node, string pin)
    {
        for (int depth = 0; depth < 128; depth++)
        {
            if (plan.Index.GetInputConnection(node.Id, pin) is not { } edge ||
                plan.Index.GetNode(edge.SourceNodeId) is not { Disabled: false } source) return null;
            if (source.NodeKind != NodeKind.Reroute) return source;
            node = source;
            pin = "in";
        }
        return null;
    }

    private static double? Number(GraphExecutionPlan plan, GraphRuntimeNode node, string pin)
    {
        if (plan.Index.HasInputConnection(node.Id, pin) &&
            Source(plan, node, pin)?.NodeKind is not (NodeKind.IntegerConstant or NodeKind.FloatConstant))
            return null;
        return new NumericInputAnalysis(plan).Literal(node, pin);
    }

    private static string? Text(GraphExecutionPlan plan, GraphRuntimeNode node, string pin, string fallback)
    {
        if (!plan.Index.HasInputConnection(node.Id, pin)) return node.ValueInputs?.GetValueOrDefault(pin) ?? fallback;
        if (Source(plan, node, pin) is { NodeKind: NodeKind.TextLiteral } literal &&
            !plan.Index.HasInputConnection(literal.Id, "text"))
            return literal.ValueInputs?.GetValueOrDefault("text") ?? "";
        return null;
    }

    private static bool? ConstantFlag(GraphExecutionPlan plan, GraphRuntimeNode node, string pin, int depth = 0)
    {
        if (depth >= 32) return null;
        if (!plan.Index.HasInputConnection(node.Id, pin)) return node.NodeKind == NodeKind.BooleanNot ? node.Flag : node.ConditionValue;
        if (Source(plan, node, pin) is not { } producer) return null;
        if (producer.NodeKind == NodeKind.BooleanNot) return !ConstantFlag(plan, producer, "value", depth + 1);
        if (producer.NodeKind == NodeKind.BooleanLiteral && !plan.Index.HasInputConnection(producer.Id, "input"))
        {
            string literal = producer.ValueInputs?.GetValueOrDefault("input") ?? "False";
            return literal.Trim() switch { "1" => true, "0" => false, _ => bool.TryParse(literal, out bool b) ? b : null };
        }
        if (BlueprintOperator.Find(producer.NodeKind) is not { } op) return null;
        if (op.Type is PinKind.Integer or PinKind.Float &&
            Number(plan, producer, "a") is double a && Number(plan, producer, "b") is double bValue &&
            double.IsFinite(a) && double.IsFinite(bValue))
            return op.Test(op.Type == PinKind.Integer ? ((int)a).CompareTo((int)bValue) : a.CompareTo(bValue));
        if (op.Type == PinKind.String && Text(plan, producer, "a", "") is string lhs &&
            Text(plan, producer, "b", "") is string rhs)
            return op.Test(string.Compare(lhs, rhs, op.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        return null;
    }
}
