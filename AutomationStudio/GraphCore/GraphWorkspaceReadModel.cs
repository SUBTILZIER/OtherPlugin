using System.Collections.Concurrent;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.GraphCore;

internal sealed class GraphWorkspaceReadModel
{
    // A configured start receives a fresh immutable model. Repeated iterations of
    // that start can share the plans, never a RuntimeContext or execution result.
    private readonly ConcurrentDictionary<string, GraphExecutionPreflightResult> _configured = new(StringComparer.Ordinal);

    internal GraphExecutionPreflightResult ConfiguredPlan(string assetId) =>
        _configured.GetOrAdd(assetId, static (id, model) => new GraphExecutionPreflightService().Prepare(model, id), this);

    private readonly ConcurrentDictionary<string, GraphReachabilityResult> _mainEventReachabilityByAssetId = new(StringComparer.Ordinal);

    private GraphWorkspaceReadModel(
        GraphWorkspaceSnapshot snapshot,
        GraphDependencyIndex dependencyIndex)
    {
        Snapshot = snapshot;
        DependencyIndex = dependencyIndex;
    }

    public GraphWorkspaceSnapshot Snapshot { get; }

    public GraphDependencyIndex DependencyIndex { get; }

    public GraphReachabilityResult GetMainEventReachability(string assetId)
    {
        return _mainEventReachabilityByAssetId.GetOrAdd(
            assetId,
            static (id, index) => index.GetMainEventReachability(id),
            DependencyIndex);
    }

    public static GraphWorkspaceReadModel Create(IEnumerable<ContentAssetViewModel> assets)
    {
        GraphWorkspaceSnapshot snapshot = GraphWorkspaceSnapshotFactory.Create(assets);
        return new GraphWorkspaceReadModel(snapshot, new GraphDependencyIndexBuilder().Build(snapshot));
    }

    internal static GraphWorkspaceReadModel From(
        GraphWorkspaceSnapshot snapshot,
        GraphDependencyIndex dependencyIndex) =>
        new(snapshot, dependencyIndex);
}
