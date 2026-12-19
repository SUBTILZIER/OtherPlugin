using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

public sealed class GraphCallReferenceSyncResult
{
    public int UpdatedCallNodes { get; set; }
    public int RemovedConnections { get; set; }
    public HashSet<string> ChangedAssetIds { get; } = [];
    internal HashSet<string> ChangedGraphIds { get; } = [];
}

public sealed class GraphCallReferenceSyncService
{
    private readonly CallableGraphResolver _callableResolver;
    private readonly CustomEventResolver _customEventResolver;

    public GraphCallReferenceSyncService(CallableGraphResolver callableResolver, CustomEventResolver? customEventResolver = null)
    {
        _callableResolver = callableResolver;
        _customEventResolver = customEventResolver ?? new CustomEventResolver();
    }

    public GraphCallReferenceSyncResult Sync(IEnumerable<ContentAssetViewModel> assets)
    {
        var assetList = assets.Where(asset => asset.Kind != ContentAssetKind.Folder).ToList();
        GraphDependencyIndex index = new GraphDependencyIndexBuilder().Build(GraphWorkspaceSnapshotFactory.Create(assetList));
        return Sync(assetList, index);
    }

    internal GraphCallReferenceSyncResult Sync(
        IReadOnlyList<ContentAssetViewModel> assetList,
        GraphDependencyIndex index)
    {

        var result = new GraphCallReferenceSyncResult();
        foreach (var asset in assetList)
        {
            var functions = _callableResolver.ResolveFunctions(index, asset.Id)
                .ToDictionary(item => item.Id, StringComparer.Ordinal);
            var customEvents = _customEventResolver.Resolve(index, asset.Id)
                .ToDictionary(item => item.Id, StringComparer.Ordinal);

            foreach (GraphListItemViewModel item in asset.EventGraphs.Concat(asset.Functions))
            {
                int updated = SyncGraph(item.Graph, functions, customEvents, out int removed);
                result.UpdatedCallNodes += updated;
                result.RemovedConnections += removed;
                if (updated > 0 || removed > 0)
                {
                    result.ChangedAssetIds.Add(asset.Id);
                    result.ChangedGraphIds.Add(item.Id);
                }
            }
        }

        return result;
    }

    public GraphCallReferenceSyncResult SyncGraph(
        IEnumerable<ContentAssetViewModel> assets,
        ContentAssetViewModel owner,
        GraphFileModel graph)
    {
        var assetList = assets.Where(asset => asset.Kind != ContentAssetKind.Folder).ToList();
        GraphDependencyIndex index = new GraphDependencyIndexBuilder().Build(GraphWorkspaceSnapshotFactory.Create(assetList));
        return SyncGraph(assetList, owner, graph, index);
    }

    internal GraphCallReferenceSyncResult SyncGraph(
        IReadOnlyList<ContentAssetViewModel> assetList,
        ContentAssetViewModel owner,
        GraphFileModel graph,
        GraphDependencyIndex index)
    {
        var functions = _callableResolver.ResolveFunctions(index, owner.Id)
            .ToDictionary(item => item.Id, StringComparer.Ordinal);
        var customEvents = _customEventResolver.Resolve(index, owner.Id)
            .ToDictionary(item => item.Id, StringComparer.Ordinal);

        var result = new GraphCallReferenceSyncResult();
        result.UpdatedCallNodes = SyncGraph(graph, functions, customEvents, out int removed);
        result.RemovedConnections = removed;
        if (result.UpdatedCallNodes > 0 || result.RemovedConnections > 0)
        {
            result.ChangedAssetIds.Add(owner.Id);
            GraphListItemViewModel? item = owner.EventGraphs.Concat(owner.Functions)
                .FirstOrDefault(candidate => ReferenceEquals(candidate.Graph, graph));
            if (item is not null)
                result.ChangedGraphIds.Add(item.Id);
        }

        return result;
    }

    // Synchronize a detached candidate before history/paste is applied. The editor
    // can reject the whole candidate if any existing endpoint would be lost.
    internal static int SyncGraph(
        GraphFileModel graph,
        IReadOnlyDictionary<string, CallableGraphItem> functions,
        IReadOnlyDictionary<string, CallableCustomEventItem> customEvents,
        out int removedConnections, ISet<string>? changedCalls = null, bool syncTitles = true)
    {
        int updated = 0;
        var invalidPins = new HashSet<(string NodeId, string PinName, bool Output)>();
        Dictionary<string, NodeFileModel>? renamed = null;
        foreach (var node in graph.Nodes)
        {
            bool changed;
            string title;
            if (node.NodeTypeKey == "function_call" && !string.IsNullOrWhiteSpace(node.FunctionId) &&
                functions.TryGetValue(node.FunctionId, out var function))
            {
                var inputs = GetParameterFiles(function.Graph, "function_entry");
                var outputs = GetParameterFiles(function.Graph, "function_return");
                changed = ReplaceParameters(node, inputs, outputs, invalidPins);
                title = function.Name;
            }
            else if (node.NodeTypeKey == "custom_event_call" && !string.IsNullOrWhiteSpace(node.CustomEventId) &&
                     customEvents.TryGetValue(node.CustomEventId, out var customEvent))
            {
                changed = ReplaceParameters(node, customEvent.Parameters, [], invalidPins);
                title = customEvent.Name;
            }
            else continue;

            if (syncTitles && node.Title != title)
            {
                node.Title = title;
                (renamed ??= new(StringComparer.Ordinal))[node.Id] = node;
                changed = true;
            }
            if (!changed) continue;
            updated++;
            changedCalls?.Add(node.Id);
        }
        if (renamed != null)
            foreach (var jump in graph.Nodes)
                if (jump.TargetNodeId is { } target && renamed.TryGetValue(target, out var call))
                {
                    jump.TargetNodeTitle = call.Title;
                    jump.TargetNodeNumber = call.NodeNumber;
                }

        int before = graph.Connections.Count;
        if (invalidPins.Count > 0)
            graph.Connections = graph.Connections
                .Where(conn => !invalidPins.Contains((conn.SourceNodeId, conn.SourcePinName, true)) &&
                               !invalidPins.Contains((conn.TargetNodeId, conn.TargetPinName, false)))
                .ToList();
        removedConnections = before - graph.Connections.Count;
        return updated;
    }

    private static bool ReplaceParameters(
        NodeFileModel node,
        IReadOnlyList<GraphParameterFileModel> inputs,
        IReadOnlyList<GraphParameterFileModel> outputs,
        HashSet<(string NodeId, string PinName, bool Output)> invalidPins)
    {
        bool inputChanged = ReplaceParameterSide(node, node.InputParameters, inputs, invalidPins, output: false);
        bool outputChanged = ReplaceParameterSide(node, node.OutputParameters, outputs, invalidPins, output: true);
        return inputChanged || outputChanged;
    }

    private static bool ReplaceParameterSide(
        NodeFileModel node,
        List<GraphParameterFileModel> current,
        IReadOnlyList<GraphParameterFileModel> signature,
        HashSet<(string NodeId, string PinName, bool Output)> invalidPins,
        bool output)
    {
        var merged = MergeParameters(current, signature, preserveDefaultValue: !output);
        if (SameParameters(current, merged)) return false;
        MarkInvalidPins(node, current, signature, invalidPins, output);
        current.Clear();
        current.AddRange(merged);
        return true;
    }

    private static List<GraphParameterFileModel> MergeParameters(
        IReadOnlyList<GraphParameterFileModel> current,
        IReadOnlyList<GraphParameterFileModel> signature,
        bool preserveDefaultValue)
    {
        var currentById = current
            .GroupBy(parameter => parameter.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var merged = new List<GraphParameterFileModel>();
        foreach (var parameter in signature)
        {
            var next = CloneParameter(parameter);
            if (preserveDefaultValue &&
                currentById.TryGetValue(parameter.Id, out var old) &&
                ToPinKind(old.Type) == ToPinKind(parameter.Type))
            {
                next.DefaultValue = old.DefaultValue;
            }

            merged.Add(next);
        }

        return merged;
    }

    private static void MarkInvalidPins(
        NodeFileModel node,
        IReadOnlyList<GraphParameterFileModel> current,
        IReadOnlyList<GraphParameterFileModel> signature,
        HashSet<(string NodeId, string PinName, bool Output)> invalidPins,
        bool output)
    {
        var nextById = signature
            .GroupBy(parameter => parameter.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var old in current)
        {
            if (!nextById.TryGetValue(old.Id, out var next) || ToPinKind(old.Type) != ToPinKind(next.Type))
                invalidPins.Add((node.Id, old.Id, output));
        }
    }

    private static List<GraphParameterFileModel> GetParameterFiles(GraphFileModel graph, string nodeTypeKey) =>
        graph.Nodes
            .Where(node => node.NodeTypeKey == nodeTypeKey)
            .SelectMany(node => node.Parameters)
            .ToList();

    private static GraphParameterFileModel CloneParameter(GraphParameterFileModel parameter) => new()
    {
        Id = parameter.Id,
        Name = parameter.Name,
        Type = parameter.Type,
        DefaultValue = parameter.DefaultValue,
    };

    private static bool SameParameters(IReadOnlyList<GraphParameterFileModel> left, IReadOnlyList<GraphParameterFileModel> right) =>
        left.Count == right.Count &&
        left.Zip(right).All(pair => pair.First.Id == pair.Second.Id &&
                                    pair.First.Name == pair.Second.Name &&
                                    pair.First.Type == pair.Second.Type &&
                                    pair.First.DefaultValue == pair.Second.DefaultValue);

    private static PinKind ToPinKind(GraphParameterType type) => GraphParameterDefinition.PinFor(type);

}
