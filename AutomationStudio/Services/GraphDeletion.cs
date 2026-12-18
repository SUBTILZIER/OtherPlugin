using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

/// <summary>A single function or auxiliary event graph, independent of its live canvas.</summary>
internal sealed record RemovedGraph(string OwnerId, int Index, GraphLibraryItem Item)
{
    internal GraphAssetKind Kind => Item.Graph.AssetKind;
    internal string Caption => (Kind == GraphAssetKind.Function ? "函数" : "事件图") + " · " + Item.Name;

    internal static RemovedGraph Capture(ContentAssetViewModel owner, GraphListItemViewModel item, int index)
    {
        if (index < 0 || item.Kind == GraphAssetKind.EventGraph && item.EntryRole == GraphEntryRole.MainEvent)
            throw new InvalidOperationException("主事件图需要通过工作区保护副本恢复。");
        var copy = GraphLibraryMapper.ToItems([item]).Single();
        copy.Graph.AssetKind = item.Kind;
        return new(owner.Id, index, copy);
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(OwnerId) || Index < 0 || Item?.Graph == null ||
            string.IsNullOrWhiteSpace(Item.Id) || string.IsNullOrWhiteSpace(Item.Name) ||
            Item.Graph.Nodes == null || Item.Graph.Connections == null ||
            !(Kind == GraphAssetKind.Function ||
              Kind == GraphAssetKind.EventGraph && Item.EntryRole == GraphEntryRole.AuxiliaryEvent))
            throw new InvalidOperationException("图表回收记录不完整。");
    }

    internal GraphListItemViewModel Restore(ContentAssetViewModel owner, IEnumerable<ContentAssetViewModel> workspace)
    {
        Validate();
        if (owner.Id != OwnerId || owner.IsFolder ||
            Kind == GraphAssetKind.EventGraph && owner.Kind != ContentAssetKind.Script)
            throw new InvalidOperationException("请先恢复原脚本或函数库。");
        if (workspace.SelectMany(a => a.Functions.Concat(a.EventGraphs)).Any(g => g.Id == Item.Id))
            throw new InvalidOperationException("该图表编号已存在，已保留现有图表。");
        if (Kind == GraphAssetKind.EventGraph)
        {
            var ids = GraphReferences.EventIds(Item.Graph.Nodes);
            if (owner.EventGraphs.SelectMany(g => g.Graph.Nodes)
                .Any(n => n.NodeTypeKey == "custom_event" && n.CustomEventId != null && ids.Contains(n.CustomEventId)))
                throw new InvalidOperationException("存在相同编号的自定义事件，已保留现有图表。");
        }
        var copy = new GraphListItemViewModel
        {
            Id = Item.Id, Kind = Kind, Name = Item.Name, IsPublicToLibrary = Item.IsPublicToLibrary,
            Graph = GraphModelCopyMapper.Copy(Item.Graph)
        };
        if (Kind == GraphAssetKind.EventGraph) copy.EntryRole = GraphEntryRole.AuxiliaryEvent;
        var peers = Kind == GraphAssetKind.Function ? owner.Functions : owner.EventGraphs;
        int suffix = 0;
        while (peers.Any(g => string.Equals(g.Name, copy.Name, StringComparison.OrdinalIgnoreCase)))
            copy.Name = $"{Item.Name}（恢复 {++suffix}）";
        copy.Graph.Name = copy.Name;
        if (Kind == GraphAssetKind.Function && copy.Name != Item.Name)
            FunctionEntryTitle.Apply(copy.Graph, copy.Name);
        copy.IsCompileDirty = copy.IsDirty = true;
        return copy;
    }
}

internal sealed class GraphDeletionEdit(RemovedGraph graph, Guid? receipt)
{
    internal RemovedGraph Graph { get; } = graph;
    internal Guid? Receipt { get; set; } = receipt;
    internal long Bytes => JsonSerializer.SerializeToUtf8Bytes(Graph).LongLength * 2;
}

internal static class GraphReferences
{
    internal static HashSet<string> EventIds(IEnumerable<NodeFileModel> nodes) =>
        nodes.Where(n => n.NodeTypeKey == "custom_event" && !string.IsNullOrWhiteSpace(n.CustomEventId))
            .Select(n => n.CustomEventId!).ToHashSet(StringComparer.Ordinal);

    // Check raw IDs, including disabled calls and unsaved edits. Public functions
    // may be called by other assets; custom events are local to their owner.
    internal static List<GraphValidationIssue> Find(IEnumerable<ContentAssetViewModel> workspace,
        ContentAssetViewModel owner, GraphListItemViewModel target, bool externalOnly = false,
        IReadOnlySet<string>? removingNodes = null)
    {
        var issues = new List<GraphValidationIssue>();
        bool function = removingNodes == null && target.Kind == GraphAssetKind.Function;
        var events = EventIds(target.Graph.Nodes.Where(n => removingNodes == null || removingNodes.Contains(n.Id)));
        if (!function && events.Count == 0) return issues;
        foreach (var asset in workspace)
        {
            if (externalOnly && asset.Id == owner.Id) continue;
            if (!function && asset.Id != owner.Id) continue;
            foreach (var graph in asset.EventGraphs.Concat(asset.Functions))
            foreach (var node in graph.Graph.Nodes)
            {
                if (asset.Id == owner.Id && graph.Id == target.Id &&
                    (removingNodes == null || removingNodes.Contains(node.Id))) continue;
                bool usesFunction = function && node.NodeTypeKey == "function_call" && node.FunctionId == target.Id;
                bool usesEvent = node.NodeTypeKey == "custom_event_call" && node.CustomEventId != null &&
                                 asset.Id == owner.Id && events.Contains(node.CustomEventId);
                if (!usesFunction && !usesEvent) continue;
                string action = externalOnly ? "取消公开" : "删除";
                issues.Add(new GraphValidationIssue(GraphValidationSeverity.Warning,
                    $"{node.NodeNumber} 此处调用{(usesFunction ? "函数" : "事件图")}「{target.Name}」" +
                    $"{(node.Disabled ? "（调用已禁用）" : "")}，请先移除或改接调用，再{action}。")
                {
                    AssetId = asset.Id, GraphId = graph.Id, NodeId = node.Id
                });
            }
        }
        return issues;
    }
}
