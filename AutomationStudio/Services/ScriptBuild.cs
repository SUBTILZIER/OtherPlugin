using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

/// <summary>One pre-run compilation policy for F5, configured starts, global hotkeys and the runner.
/// Resolve calls using the real visibility index; compile only the reachable graphs on detached data.
/// Browsing, trial runs and background starts may never repair user files or disconnect wires.</summary>
internal static class ScriptBuild
{
    internal static GraphCompileResult Prepare(GraphWorkspaceReadModel workspace, string scriptId)
    {
        GraphCompileResult Error(string message, string? graph = null, string? node = null, string? asset = null) =>
            new()
            {
                Issues = [new GraphValidationIssue(GraphValidationSeverity.Error, message)
                    { AssetId = asset ?? scriptId, GraphId = graph, NodeId = node }]
            };

        var index = workspace.DependencyIndex;
        var owner = index.FindAsset(scriptId);
        if (owner?.Kind != ContentAssetKind.Script ||
            owner.EventGraphs.Count(g => g.EntryRole == GraphEntryRole.MainEvent) != 1)
            return Error("要运行的脚本必须有唯一的主事件图。");

        var reachable = index.GetMainEventReachability(scriptId);
        var ids = reachable.GraphIds;
        if (ids.Count == 0) return Error("主事件图不存在或编号冲突。");
        var invalid = index.CallEdges
            .Where(e => !e.Disabled && ids.Contains(e.SourceGraphId) && e.TargetGraphId is null)
            .Select(edge =>
            {
                var graph = index.FindGraph(edge.SourceGraphId);
                var call = graph?.Nodes.FirstOrDefault(n => n.Id == edge.SourceNodeId);
                string kind = edge.Kind == GraphCallKind.Function ? "函数" : "事件";
                string label = string.IsNullOrWhiteSpace(call?.Title) ? kind + "调用" : call.Title;
                string path = $"{index.FindAsset(edge.SourceAssetId)?.Name} / {graph?.Name}";
                return new GraphValidationIssue(GraphValidationSeverity.Error,
                    $"{path}: 「{label}」找不到可见的{kind}，请检查调用目标和公开状态。")
                    { AssetId = edge.SourceAssetId, GraphId = edge.SourceGraphId, NodeId = edge.SourceNodeId };
            }).ToArray();
        if (invalid.Length != 0) return new GraphCompileResult { Issues = invalid };

        var owners = new List<ContentAssetViewModel>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var assets = workspace.Snapshot.Assets;
        foreach (var asset in assets)
        {
            var graphs = asset.Graphs.Where(g => ids.Contains(g.Id)).ToArray();
            if (graphs.Length == 0) continue;
            if (assets.Count(a => a.Id == asset.Id) != 1)
                return Error($"依赖资产编号冲突：{asset.Name}。");
            var copy = new ContentAssetViewModel { Id = asset.Id, Kind = asset.Kind, Name = asset.Name };
            foreach (var graph in graphs)
            {
                if (!visited.Add(graph.Id)) return Error($"依赖图表编号冲突：{graph.Name}。");
                var item = new GraphListItemViewModel
                {
                    Id = graph.Id, Name = graph.Name, Kind = graph.Kind,
                    Graph = graph.ToMutableModel(), IsPublicToLibrary = graph.IsPublicToLibrary,
                    EntryRole = graph.EntryRole ?? GraphEntryRole.MainEvent
                };
                if (graph.Kind == GraphAssetKind.Function) copy.Functions.Add(item);
                else copy.EventGraphs.Add(item);
            }
            owners.Add(copy);
        }

        // The standard compiler may normalize legacy models on the copy. A signature
        // change that would cut an existing wire must be reviewed in the editor first.
        var result = new GraphCompileService().Compile(owners);
        if (result.RemovedConnections != 0)
        {
            var edited = owners.SelectMany(a => a.EventGraphs.Concat(a.Functions), (a,g) => (a,g))
                .FirstOrDefault(p => index.FindGraph(p.g.Id)?.Connections.Count > p.g.Graph.Connections.Count);
            return Error($"依赖参数变更会移除 {result.RemovedConnections} 条连线，已取消运行。请先编译并核对受影响的连线。",
                edited.g?.Id, asset: edited.a?.Id);
        }
        return result;
    }
}

// Formal binding snapshots have no editable graphs. Carry the result of the
// real preflight rather than "checking" an empty script when refreshing hooks.
internal readonly record struct ScriptActivation(string? ContinuousInput, string? InvalidGraph)
{
    internal static ScriptActivation Check(GraphWorkspaceReadModel model, string id, bool hasStart)
    {
        if (model.DependencyIndex.GetMainEvent(id) == null) return default;
        if (hasStart && !model.ConfiguredPlan(id).Success)
        {
            // A legacy graph may need normalization on the detached copy.
            // Use the same repair policy as a configured run, never edit it.
            var build = ScriptBuild.Prepare(model, id);
            if (build.Success && build.ReadModel != null) model = build.ReadModel;
            var issues = build.Success ? model.ConfiguredPlan(id).Issues : build.Issues;
            if (issues.FirstOrDefault(i => i.Severity == GraphValidationSeverity.Error) is { } problem)
                return new(null, problem.Message);
        }
        return new(ContinuousInputs.Find(model, id), null);
    }
}

/// <summary>Private copy of the last committed scripts and graph bodies. A draft can
/// suppress a live binding immediately, but can never arm a new binding.</summary>
internal sealed class PublishedWorkspace
{
    private Dictionary<string, ContentAssetViewModel> _scripts = new(StringComparer.Ordinal);
    private GraphWorkspaceReadModel? _model;

    internal void Publish(IEnumerable<ContentAssetViewModel> assets)
    {
        var rows = assets.ToArray();
        var model = GraphWorkspaceReadModel.Create(rows);
        var scripts = new Dictionary<string, ContentAssetViewModel>(StringComparer.Ordinal);
        foreach (var group in rows.Where(a => a.Kind == ContentAssetKind.Script && !a.IsPractice).GroupBy(a => a.Id, StringComparer.Ordinal))
        {
            if (group.Count() != 1 || string.IsNullOrWhiteSpace(group.Key)) continue;
            var source = group.First();
            scripts.Add(source.Id, new ContentAssetViewModel
            {
                Id = source.Id, Name = source.Name, Kind = source.Kind, ParentFolderId = source.ParentFolderId,
                IsScriptEnabled = source.IsScriptEnabled, RunSettings = source.RunSettings.Clone(),
                PublishedCheck = ScriptActivation.Check(model, source.Id,
                    source.IsScriptEnabled && source.RunSettings.StartHotkey.IsConfigured)
            });
        }
        _model = model;
        _scripts = scripts;
    }

    internal ContentAssetViewModel? Find(string? id) => id is null ? null : _scripts.GetValueOrDefault(id);

    // The switch gates global input, not the user's explicit decision to run a saved graph.
    internal ContentAssetViewModel? Saved(ContentAssetViewModel? working) =>
        working is { Kind: ContentAssetKind.Script, IsPractice: false } ? Find(working.Id) : null;

    internal ContentAssetViewModel? Enabled(ContentAssetViewModel? working) =>
        working?.IsScriptEnabled == true && Saved(working) is { IsScriptEnabled: true } saved ? saved : null;

    internal IEnumerable<ContentAssetViewModel> Bindings(IEnumerable<ContentAssetViewModel> working) =>
        working.Select(Enabled).OfType<ContentAssetViewModel>().DistinctBy(a => a.Id);

    internal GraphCompileResult? Prepare(ContentAssetViewModel saved) =>
        _model is not null && ReferenceEquals(Find(saved.Id), saved)
            ? ScriptBuild.Prepare(_model, saved.Id) : null;
}
