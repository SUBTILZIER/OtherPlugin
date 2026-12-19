using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    // Read definition pins from the live surface of every open library. Never
    // commit an unrelated inspector or change the formal workspace to resolve a call.
    private bool AlignCalls(ContentAssetViewModel owner, GraphListItemViewModel item, GraphFileModel candidate,
        ISet<string>? changed = null, GraphFileModel? before = null)
    {
        var needed = candidate.Nodes.Where(n => n.NodeTypeKey == "function_call")
            .Select(n => n.FunctionId).ToHashSet(StringComparer.Ordinal);
        bool eventsNeeded = candidate.Nodes.Any(n => n.NodeTypeKey == "custom_event_call");
        if (needed.Count == 0 && !eventsNeeded) return true;
        var functions = new Dictionary<string, CallableGraphItem>(StringComparer.Ordinal);
        var events = new Dictionary<string, CallableCustomEventItem>(StringComparer.Ordinal);
        foreach (var asset in ReferenceScope(owner))
        {
            bool local = asset == owner;
            if (!local && (needed.Count == 0 || asset.Kind != ContentAssetKind.FunctionLibrary)) continue;
            var session = _editorSessions.FirstOrDefault(s => s.ContentAsset == asset);
            var active = session == null ? null : GetSessionActiveAssetController(session)?.ActiveItem;
            GraphFileModel Signature(GraphListItemViewModel graph)
            {
                if (local && graph.Id == item.Id) return candidate;
                if (graph != active) return graph.Graph;
                return new GraphFileModel
                {
                    Nodes = session!.Nodes.OfType<ParameterNodeBaseViewModel>().Select(NodeSerializer.ToFileModel).ToList(),
                };
            }
            if (needed.Count > 0)
                foreach (var function in session?.FunctionListItems ?? asset.Functions)
                    if (needed.Contains(function.Id) && (local || function.IsPublicToLibrary))
                        functions.TryAdd(function.Id, new(function.Id, function.Name, asset.Name, Signature(function)));
            if (!local || !eventsNeeded) continue;
            // A restored graph is not in the collection yet. Include events
            // restored together with their calls, using the proposed definition.
            var items = (session?.GraphListItems ?? asset.EventGraphs).Where(g => g.Id != item.Id);
            if (item.Kind == GraphAssetKind.EventGraph) items = items.Append(item);
            foreach (var graph in items)
                AddEvents(events, graph, Signature(graph), asset.Name);
        }

        var issue = GraphReferenceGuard.AlignCalls(candidate, before, functions, events, changed);
        if (issue == null) return true;
        SetStatus($"「{item.Name}」{issue}");
        return false;
    }

    private static void RefreshCallPins(IReadOnlyList<NodeBaseViewModel> nodes, GraphFileModel candidate,
        ISet<string> changed)
    {
        if (changed.Count == 0) return;
        var byId = candidate.Nodes.Where(n => changed.Contains(n.Id)).ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (!byId.TryGetValue(node.Id, out var file)) continue;
            switch (node, NodeSerializer.FromFileModel(file))
            {
                case (FunctionCallNodeViewModel call, FunctionCallNodeViewModel next):
                    call.ConfigurePins(next.InputParameters, next.OutputParameters);
                    break;
                case (CustomEventCallNodeViewModel call, CustomEventCallNodeViewModel next):
                    call.ConfigurePins(next.InputParameters);
                    break;
            }
        }
    }

    // A single definition edit can affect several sessions and also callers in
    // closed assets or parked graphs. Restrict the update to those definitions.
    private void RefreshDependentCalls(EditorSessionViewModel source)
    {
        if (GetSessionActiveAssetController(source)?.ActiveItem is not { } item) return;
        var owner = source.ContentAsset;
        var signature = new GraphFileModel
        {
            Nodes = source.Nodes.OfType<ParameterNodeBaseViewModel>().Select(NodeSerializer.ToFileModel).ToList()
        };
        var functions = new Dictionary<string, CallableGraphItem>(StringComparer.Ordinal);
        var events = new Dictionary<string, CallableCustomEventItem>(StringComparer.Ordinal);
        if (item.Kind == GraphAssetKind.Function)
            functions.Add(item.Id, new(item.Id, item.Name, owner.Name, signature));
        else
            AddEvents(events, item, signature, owner.Name);
        if (functions.Count + events.Count == 0) return;

        bool IsCaller(NodeFileModel n) =>
            n.NodeTypeKey == "function_call" && n.FunctionId != null && functions.ContainsKey(n.FunctionId) ||
            n.NodeTypeKey == "custom_event_call" && n.CustomEventId != null && events.ContainsKey(n.CustomEventId);
        bool Align(GraphFileModel candidate, ISet<string> changed) =>
            GraphReferenceGuard.AlignCalls(candidate, null, functions, events, changed) == null;

        foreach (var asset in ReferenceScope(owner))
        {
            if (asset != owner && (owner.Kind != ContentAssetKind.FunctionLibrary ||
                item.Kind != GraphAssetKind.Function || !item.IsPublicToLibrary)) continue;
            var session = _editorSessions.FirstOrDefault(s => s.ContentAsset == asset);
            var active = session == null ? null : GetSessionActiveAssetController(session)?.ActiveItem;
            if (session != null) RefreshCalls(session, Align);
            foreach (var caller in (session?.GraphListItems ?? asset.EventGraphs).Concat(session?.FunctionListItems ?? asset.Functions))
            {
                if (caller == active || !caller.Graph.Nodes.Any(IsCaller)) continue;
                var copy = GraphModelCopyMapper.Copy(caller.Graph);
                var changed = new HashSet<string>(StringComparer.Ordinal);
                if (!Align(copy, changed) || changed.Count == 0) continue;
                session?.CommandService?.RebaseCallMetadata(caller, copy);
                caller.Graph = copy;
                caller.IsDirty = caller.IsCompileDirty = asset.IsDirty = true;
                session?.RefreshDirtyState();
            }
        }
    }

    private static void AddEvents(Dictionary<string, CallableCustomEventItem> events, GraphListItemViewModel graph,
        GraphFileModel model, string owner)
    {
        foreach (var entry in model.Nodes.Where(n => n.NodeTypeKey == "custom_event"))
        {
            string id = string.IsNullOrWhiteSpace(entry.CustomEventId) ? entry.Id : entry.CustomEventId;
            events.TryAdd(id, new(id, entry.Title, owner, entry.Parameters, graph.Id, model));
        }
    }

    private void RefreshCalls(EditorSessionViewModel session, Func<GraphFileModel, ISet<string>, bool>? reconcile = null)
    {
        if (session.SurfaceContext is not { IsConfigured: true } context ||
            GetSessionActiveAssetController(session)?.ActiveItem is not { } active ||
            !session.Nodes.Any(n => n is FunctionCallNodeViewModel or CustomEventCallNodeViewModel)) return;

        var candidate = new GraphFileModel
        {
            Nodes = session.Nodes.Where(n => n is FunctionCallNodeViewModel or CustomEventCallNodeViewModel
                or ParameterNodeBaseViewModel).Select(NodeSerializer.ToFileModel).ToList(),
            Connections = session.EditorService.Connections.Where(c =>
                    c.SourcePin.Owner is FunctionCallNodeViewModel ||
                    c.TargetPin.Owner is FunctionCallNodeViewModel or CustomEventCallNodeViewModel)
                .Select(c => new ConnectionFileModel
                {
                    SourceNodeId = c.SourcePin.Owner.Id, SourcePinName = c.SourcePin.Name,
                    TargetNodeId = c.TargetPin.Owner.Id, TargetPinName = c.TargetPin.Name
                }).ToList(),
        };
        var changed = new HashSet<string>(StringComparer.Ordinal);
        bool valid = reconcile?.Invoke(candidate, changed) ?? AlignCalls(session.ContentAsset, active, candidate, changed);
        if (!valid || changed.Count == 0) return;
        RunWithSurfaceContext(session, () =>
        {
            RefreshCallPins(session.Nodes, candidate, changed);
            if (!context.Surface.HasPendingInput && session.Nodes.FirstOrDefault(n => n.IsSelected) is { } selected && changed.Contains(selected.Id))
                context.InspectorController.LoadNode(selected);
            active.IsDirty = active.IsCompileDirty = true;
            MarkSessionDirty(session);
        });
    }
}
