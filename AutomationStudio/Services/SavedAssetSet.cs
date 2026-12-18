using System.Text.Json;

namespace AutomationStudioWpf.Services;

/// <summary>Immutable formal revision. A partial save overlays only the requested
/// IDs, never reads an unrelated script from the live editor and never promotes
/// deletions implicitly. Byte snapshots cannot alias editor models or settings.</summary>
internal sealed class SavedAssetSet
{
    private Dictionary<string, byte[]> _saved = new(StringComparer.Ordinal);

    private static byte[] Freeze(ContentAssetViewModel item) =>
        JsonSerializer.SerializeToUtf8Bytes(GraphLibraryMapper.ToContentAssetModel(item));

    private bool _ambiguous;
    public void Capture(IEnumerable<ContentAssetViewModel> assets)
    {
        var snapshot = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        bool ambiguous = false;
        foreach (var item in assets.Where(a => !a.IsPractice))
            if (string.IsNullOrWhiteSpace(item.Id) || !snapshot.TryAdd(item.Id, Freeze(item))) ambiguous = true;
        _saved = snapshot;
        _ambiguous = ambiguous;
    }

    public bool Matches(ContentAssetViewModel asset) =>
        _saved.TryGetValue(asset.Id, out var bytes) && bytes.AsSpan().SequenceEqual(Freeze(asset));

    public ContentAssetViewModel[] Merge(IEnumerable<ContentAssetViewModel> workspace, ISet<string> selected)
    {
        if (_ambiguous) throw new InvalidOperationException("正式库中存在缺失或重复的资产标识，请先修复并保存全部。");
        var working = workspace.Where(a => !a.IsPractice).ToDictionary(a => a.Id, StringComparer.Ordinal);
        var formal = _saved.ToDictionary(k => k.Key, k => GraphLibraryMapper.ToContentAssetViewModel(
            JsonSerializer.Deserialize<ContentAssetModel>(k.Value)!), StringComparer.Ordinal);
        var oldExports = formal.Values.Where(a => selected.Contains(a.Id) && a.Kind == ContentAssetKind.FunctionLibrary)
            .SelectMany(a => a.Functions).Where(f => f.IsPublicToLibrary).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in selected.ToArray())
        {
            if (!working.TryGetValue(id, out var row)) throw new InvalidOperationException("所选资产已不在工作区。");
            var path = new HashSet<string>(StringComparer.Ordinal) { id };
            while (row.ParentFolderId is { Length: > 0 } folder)
            {
                if (!path.Add(folder) || !working.TryGetValue(folder, out row) || !row.IsFolder)
                    throw new InvalidOperationException("目录已移动或丢失，请先检查资产目录。");
                if (!formal.ContainsKey(folder)) selected.Add(folder);
            }
        }
        foreach (var id in selected)
        {
            var source = working[id];
            if (source.RunEditError is { } issue) throw new InvalidOperationException($"{source.Name}：{issue}");
            var model = GraphLibraryMapper.ToContentAssetModel(source);
            if (source.Kind == ContentAssetKind.Script) model.RunSettings = source.EditingSettings.Clone();
            formal[id] = GraphLibraryMapper.ToContentAssetViewModel(model);
        }
        foreach (var id in selected)
        {
            var item = formal[id];
            if (formal.Values.Any(a => a.Id != id && a.ParentFolderId == item.ParentFolderId &&
                string.Equals(a.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"正式库中已有同名资产「{item.Name}」，请同时保存相关改名或使用保存全部。");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var node = item; node.ParentFolderId is { Length: > 0 } parent; node = formal[parent])
                if (!seen.Add(parent) || !formal.TryGetValue(parent, out var folder) || !folder.IsFolder)
                    throw new InvalidOperationException("单独保存会破坏目录结构，请同时保存相关目录。");
        }
        // Persisted functions can be shared across assets. Do not publish a caller
        // that needs an as-yet-unpublished library, nor break a saved caller.
        var functions = formal.Values.SelectMany(a => a.Functions.Select(f => (owner: a, function: f)))
            .ToLookup(x => x.function.Id, StringComparer.Ordinal);
        foreach (var owner in formal.Values)
        foreach (var graph in owner.EventGraphs.Concat(owner.Functions))
        foreach (var call in graph.Graph.Nodes.Where(n => n.NodeTypeKey == "function_call" && !n.Disabled))
        {
            if (call.FunctionId is not { } target) continue;
            var available = functions[target].Where(x => x.owner == owner ||
                x.owner.Kind == ContentAssetKind.FunctionLibrary && x.function.IsPublicToLibrary).ToList();
            if (available.Count != 1)
            {
                if (selected.Contains(owner.Id) || oldExports.Contains(target))
                    throw new InvalidOperationException($"「{owner.Name}」需要函数「{call.Title}」，请一起保存脚本和相关函数库。");
                continue;
            }
            var (library, definition) = available[0];
            if (library == owner || selected.Contains(owner.Id) == selected.Contains(library.Id)) continue;
            foreach (var endpoint in definition.Graph.Nodes.Where(n => n.NodeTypeKey is "function_entry" or "function_return"))
            {
                var signature = endpoint.NodeTypeKey == "function_entry" ? call.InputParameters : call.OutputParameters;
                if (endpoint.Parameters.Count != signature.Count || endpoint.Parameters.Any(p =>
                    !signature.Any(q => q.Id == p.Id && q.Type == p.Type)))
                    throw new InvalidOperationException($"「{owner.Name}」与「{library.Name}」的参数不同步，请编译后一起保存。");
            }
        }
        return formal.Values.ToArray();
    }
}
