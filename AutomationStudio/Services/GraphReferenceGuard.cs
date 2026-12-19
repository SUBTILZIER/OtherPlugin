using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

/// <summary>History belongs to one graph. Before replacing it, compare the proposed
/// bindings with the other graphs as they are now, not as they were at capture time.</summary>
internal static class GraphReferenceGuard
{
    internal static string? Check(GraphFileModel before, GraphFileModel after,
        IEnumerable<GraphListItemViewModel> others, Func<string, bool> functionExists)
    {
        var peers = others.ToArray();
        if (CheckVariables(before, after, peers) is { } error) return error;

        var oldEvents = GraphReferences.EventIds(before.Nodes);
        var nextEvents = GraphReferences.EventIds(after.Nodes);
        var added = nextEvents.Except(oldEvents).ToHashSet(StringComparer.Ordinal);
        var oldCalls = before.Nodes.Where(IsCall).Select(CallKey).ToHashSet();
        var calls = after.Nodes.Where(n => IsCall(n) && !oldCalls.Contains(CallKey(n))).ToList();
        if (added.Count == 0 && calls.Count == 0) return null;
        if (added.Count != 0 && after.AssetKind == GraphAssetKind.Function)
            return "自定义事件只能放在事件图中。";
        var external = GraphReferences.EventIds(peers.SelectMany(p => p.Graph.Nodes));
        if (external.Overlaps(added)) return "其他图表中已有相同编号的自定义事件。";
        foreach (var call in calls)
        {
            if (call.NodeTypeKey == "function_call")
            {
                if (string.IsNullOrWhiteSpace(call.FunctionId) || !functionExists(call.FunctionId))
                    return $"函数「{call.Title}」已删除或未公开。请先恢复目标函数。";
            }
            else if (string.IsNullOrWhiteSpace(call.CustomEventId) ||
                !(nextEvents.Contains(call.CustomEventId) || external.Contains(call.CustomEventId)))
                return $"找不到自定义事件「{call.Title}」。请先恢复目标事件。";
        }
        return null;

        static bool IsCall(NodeFileModel node) => node.NodeTypeKey is "function_call" or "custom_event_call";
        static (string, string, string?) CallKey(NodeFileModel n) =>
            (n.Id, n.NodeTypeKey, n.NodeTypeKey == "function_call" ? n.FunctionId : n.CustomEventId);
    }

    internal static bool SignaturesDiffer(GraphFileModel before, GraphFileModel after)
    {
        static IEnumerable<(string Node, string Id, string Name, GraphParameterType Type, string Default)> Signature(
            GraphFileModel graph) =>
            graph.Nodes.Where(n => n.NodeTypeKey is "function_entry" or "function_return" or "custom_event")
                .SelectMany(n => n.Parameters.Select(p => (n.Id, p.Id, p.Name, p.Type, p.DefaultValue)));
        return !Signature(before).SequenceEqual(Signature(after));
    }

    internal readonly record struct RemovedPin(string? EventId, bool Output, string Id, string Label, string DefaultValue);

    // Mirror the compiler's ID/type rule. A label change or a reorder is harmless;
    // a missing pin or incompatible type would remove the caller's wire at compile.
    internal static IEnumerable<RemovedPin> RemovedPins(GraphFileModel before, GraphFileModel after)
    {
        foreach (var node in before.Nodes.Where(n =>
            n.NodeTypeKey is "function_entry" or "function_return" or "custom_event" && n.Parameters.Count > 0))
        {
            var replacement = after.Nodes.FirstOrDefault(n => n.NodeTypeKey == node.NodeTypeKey &&
                (n.NodeTypeKey != "custom_event" || n.CustomEventId == node.CustomEventId));
            if (replacement is null) continue; // Whole event deletions have their own reference guard.
            foreach (var pin in node.Parameters)
                if (!replacement.Parameters.Any(p => p.Id == pin.Id &&
                    GraphParameterDefinition.PinFor(p.Type) == GraphParameterDefinition.PinFor(pin.Type)))
                    yield return new(node.CustomEventId, node.NodeTypeKey == "function_return", pin.Id, pin.Name, pin.DefaultValue);
        }
    }

    internal static bool IsWired(GraphFileModel caller, string functionId, RemovedPin pin)
    {
        foreach (var call in caller.Nodes)
        {
            if (Matches(call, functionId, pin) && caller.Connections.Any(w => pin.Output
                ? w.SourceNodeId == call.Id && w.SourcePinName == pin.Id
                : w.TargetNodeId == call.Id && w.TargetPinName == pin.Id)) return true;
        }
        return false;
    }

    private static bool Matches(NodeFileModel call, string functionId, RemovedPin pin) =>
        pin.EventId is { } eventId
            ? call.NodeTypeKey == "custom_event_call" && call.CustomEventId == eventId
            : call.NodeTypeKey == "function_call" && call.FunctionId == functionId;

    // A local literal on a disconnected call is still user data. No command
    // on the definition's stack owns that other graph's input override.
    internal static bool HasOverride(GraphFileModel graph, string functionId, RemovedPin pin) =>
        !pin.Output && graph.Nodes.Any(call => Matches(call, functionId, pin) &&
            call.InputParameters.Any(p => p.Id == pin.Id && Default(p) != pin.DefaultValue));

    private static string Default(GraphParameterFileModel parameter) =>
        parameter.Type != GraphParameterType.String && string.IsNullOrWhiteSpace(parameter.DefaultValue)
            ? GraphParameterDefinition.DefaultValueForType(parameter.Type) : parameter.DefaultValue;

    internal static string? AlignCalls(GraphFileModel candidate, GraphFileModel? before,
        IReadOnlyDictionary<string, CallableGraphItem> functions, IReadOnlyDictionary<string, CallableCustomEventItem> events,
        ISet<string>? changed)
    {
        // Sync only the proposed copy. Do not publish even a partial repair
        // if this operation would lose a wire or a restored input value.
        var restored = new List<(NodeFileModel Call, GraphParameterFileModel Pin)>();
        if (before != null)
        {
            var current = before.Nodes.ToLookup(n => n.Id, StringComparer.Ordinal);
            foreach (var call in candidate.Nodes.Where(n => n.NodeTypeKey is "function_call" or "custom_event_call"))
            {
                var existing = current[call.Id].FirstOrDefault(old => old.NodeTypeKey == call.NodeTypeKey &&
                    old.FunctionId == call.FunctionId && old.CustomEventId == call.CustomEventId);
                foreach (var pin in call.InputParameters)
                {
                    // An unrelated parked command may contain an obsolete pin.
                    // Only a new caller or a changed literal is restoring input data.
                    if (existing == null || existing.InputParameters.Any(p => p.Id == pin.Id &&
                        p.Type == pin.Type && p.DefaultValue != pin.DefaultValue))
                        restored.Add((call, pin));
                }
            }
        }

        // Navigation/undo must not override a user-edited call caption.
        GraphCallReferenceSyncService.SyncGraph(candidate, functions, events, out var removed, changed, syncTitles: false);
        if (removed != 0) return $"调用参数已删除或改型，{removed} 条连线无法恢复。请先还原函数或自定义事件的参数。";
        foreach (var (call, pin) in restored)
            if (!call.InputParameters.Any(p => p.Id == pin.Id &&
                GraphParameterDefinition.PinFor(p.Type) == GraphParameterDefinition.PinFor(pin.Type)))
                return $"「{call.Title}」的输入「{pin.Name}」已改变，无法保留原值。请先还原参数。";
        return null;
    }

    // Do not reject unrelated edits to legacy graphs with existing validation errors.
    // Local variables with identical names in other graphs are independent.
    internal static string? CheckVariables(GraphFileModel before, GraphFileModel after,
        IEnumerable<GraphListItemViewModel> peers)
    {
        static IEnumerable<VariableBinding> Bindings(GraphFileModel graph) =>
            (graph.Variables ?? []).Concat(graph.Nodes.Select(n => n.Variable).OfType<VariableBinding>());

        static (string, VariableScope, PinKind) Key(VariableBinding b) =>
            (b.Name.ToUpperInvariant(), b.Scope, b.Type);
        var previous = Bindings(before).Select(Key).ToHashSet();
        var next = Bindings(after).ToLookup(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var removed = (before.Variables ?? []).Where(v => v.Scope == VariableScope.Script).Select(Key).ToHashSet();
        removed.ExceptWith((after.Variables ?? []).Select(Key));
        var introduced = next.SelectMany(group => group).Where(v => previous.Add(Key(v))).ToArray();
        if (removed.Count == 0 && introduced.Length == 0) return null;

        foreach (var value in introduced)
            if (next[value.Name].Any(b => b.Scope == value.Scope && b.Type != value.Type))
                return $"本图中的{value.ScopeLabel}变量「{value.Name}」类型不一致。";

        var newShared = introduced.Where(b => b.Scope == VariableScope.Script)
            .ToLookup(v => v.Name, StringComparer.OrdinalIgnoreCase);
        if (removed.Count == 0 && newShared.Count == 0) return null;
        foreach (var peer in peers)
        {
            foreach (var binding in Bindings(peer.Graph).Where(b => b.Scope == VariableScope.Script))
            {
                if (removed.Contains(Key(binding)))
                    return $"「{peer.Name}」仍引用脚本变量「{binding.Name}」。请先移除或改接引用。";
                if (newShared[binding.Name].Any(v => v.Type != binding.Type))
                    return $"脚本变量「{binding.Name}」在「{peer.Name}」中为{VariableBinding.TypeLabel(binding.Type)}，类型不一致。";
            }
        }
        return null;
    }
}
