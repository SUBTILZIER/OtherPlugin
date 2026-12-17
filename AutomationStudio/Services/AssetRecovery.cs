using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Services;

internal sealed record AssetPlace(string Id, string Name, string? Parent)
{
    internal static AssetPlace Of(ContentAssetViewModel asset) => new(asset.Id, asset.Name, asset.ParentFolderId);
}

internal sealed record TrashBatch(Guid Id, DateTimeOffset DeletedAt, string Location,
    List<ContentAssetModel> Items, List<AssetPlace> PromotedChildren,
    Dictionary<string, ScriptRunEdit>? PendingEdits = null, Dictionary<string, AssetPlace>? PromotedAs = null, RemovedGraph? Graph = null)
{
    internal string Caption => Graph?.Caption ?? (Items.Count == 1 ? Items[0].Name : $"{Items[0].Name} 等 {Items.Count} 项");
}

/// <summary>Keep one independent, atomically published snapshot per delete. Only user-confirmed
/// permanent deletion, or a completed save after restore, removes a snapshot.</summary>
internal sealed class AssetRecovery
{
    private readonly string _folder;
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 96 };
    private readonly HashSet<Guid> _restored = [];

    internal AssetRecovery(string libraryPath) =>
        _folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(libraryPath))!, "RecycleBin");

    private string FileFor(Guid id) => Path.Combine(_folder, $"{id:N}.json");

    internal TrashBatch Store(IReadOnlyList<ContentAssetViewModel> items, string location,
        IEnumerable<ContentAssetViewModel> children, Dictionary<string, ScriptRunEdit>? pending = null,
        Dictionary<string, AssetPlace>? promotedAs = null)
    {
        if (items.Count == 0 || items.Any(a => a.IsPractice)) throw new InvalidOperationException("没有可回收的个人资产。");
        var batch = new TrashBatch(Guid.NewGuid(), DateTimeOffset.Now, location,
            items.Select(GraphLibraryMapper.ToContentAssetModel).ToList(), children.Select(AssetPlace.Of).ToList(), pending, promotedAs);
        AtomicJsonFileStore.Write(FileFor(batch.Id), batch, Json);
        return batch;
    }

    internal Guid StoreGraph(RemovedGraph graph, string location)
    {
        graph.Validate();
        var batch = new TrashBatch(Guid.NewGuid(), DateTimeOffset.Now, location, [], [], Graph: graph);
        AtomicJsonFileStore.Write(FileFor(batch.Id), batch, Json);
        return batch.Id;
    }

    internal static Dictionary<string, AssetPlace> PlanPromotions(IEnumerable<ContentAssetViewModel> assets,
        ContentAssetDeletionPlan plan)
    {
        var all = assets.ToList();
        var occupied = all.Where(a => !plan.DeleteIds.Contains(a.Id) && !plan.ReparentById.ContainsKey(a.Id))
            .Select(a => (a.ParentFolderId ?? "") + "\n" + a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, AssetPlace>();
        foreach (var item in all.Where(a => !plan.DeleteIds.Contains(a.Id) && plan.ReparentById.ContainsKey(a.Id)))
        {
            string? parent = plan.ReparentById[item.Id];
            string name = item.Name;
            int index = 0;
            while (!occupied.Add((parent ?? "") + "\n" + name))
                name = item.Name + ++index;
            result.Add(item.Id, new AssetPlace(item.Id, name, parent));
        }
        return result;
    }

    internal TrashBatch Read(Guid id)
    {
        var batch = AtomicJsonFileStore.Read<TrashBatch>(FileFor(id), Json).Value;
        if (batch.Graph is { } graph)
        {
            if (batch.Id != id || batch.Items is not { Count: 0 } || batch.PromotedChildren is not { Count: 0 })
                throw new InvalidDataException("图表回收记录格式异常，已保留原文件。");
            graph.Validate();
            return batch;
        }
        if (batch.Id != id || batch.Items is not { Count: > 0 } || batch.PromotedChildren is null ||
            batch.Items.Any(i => i is null || string.IsNullOrWhiteSpace(i.Id) || string.IsNullOrWhiteSpace(i.Name) ||
                !Enum.IsDefined(i.Kind)) ||
            batch.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != batch.Items.Count)
            throw new InvalidDataException("回收记录不完整，已保留原文件。");
        return batch;
    }

    internal IEnumerable<Guid> Ids()
    {
        if (!Directory.Exists(_folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) && !_restored.Contains(id))
                yield return id;
    }

    // Construct the full plan before touching the workspace. Resolve collisions with
    // a visible suffix, never replace another script or silently remap a call.
    internal static List<ContentAssetViewModel> Materialize(TrashBatch batch, IEnumerable<ContentAssetViewModel> workspace)
    {
        if (batch.Graph != null) throw new InvalidDataException("请恢复图表到原资产。");
        var current = workspace.ToArray();
        var all = current.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var graphs = current.SelectMany(a => a.EventGraphs.Concat(a.Functions)).Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var restored = batch.Items.Select(GraphLibraryMapper.ToContentAssetViewModel).ToList();
        foreach (var asset in restored)
        {
            if (!all.TryAdd(asset.Id, asset) || asset.EventGraphs.Concat(asset.Functions).Any(g => !graphs.Add(g.Id)))
                throw new InvalidOperationException($"「{asset.Name}」或它的图表已在工作区，不会覆盖。");
        }

        var names = current.Select(a => (a.ParentFolderId ?? "") + "\n" + a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in restored)
        {
            if (asset.ParentFolderId is { } parent && (!all.TryGetValue(parent, out var folder) || !folder.IsFolder))
                asset.ParentFolderId = null;
            var seen = new HashSet<string>(StringComparer.Ordinal) { asset.Id };
            var cursor = asset.ParentFolderId;
            while (cursor != null && all.TryGetValue(cursor, out var ancestor))
            {
                if (!seen.Add(cursor)) throw new InvalidDataException("恢复会形成循环目录。");
                cursor = ancestor.ParentFolderId;
            }
            string stem = asset.Name;
            int n = 0;
            while (!names.Add((asset.ParentFolderId ?? "") + "\n" + asset.Name))
                asset.Name = $"{stem}（恢复 {++n}）";
            asset.IsScriptEnabled = false;
            asset.IsDirty = true;
            foreach (var item in asset.EventGraphs.Concat(asset.Functions)) item.IsCompileDirty = true;
        }
        return restored;
    }

    internal void MarkRestored(Guid id) => _restored.Add(id);
    internal void ForgetPending() => _restored.Clear();
    internal void CompleteSave()
    {
        foreach (var id in _restored.ToArray())
        {
            try { Purge(id); }
            catch (Exception e) { Logging.Logger.Warn("清理已恢复副本失败：" + e.Message); }
        }
        _restored.Clear();
    }

    internal void Purge(Guid id)
    {
        File.Delete(FileFor(id));
        _restored.Remove(id);
    }
}

internal sealed record AssetChange(string Name, AssetPlace[] Before, AssetPlace[] After, Guid? BatchId = null)
{
    internal static AssetPlace[] Capture(IEnumerable<ContentAssetViewModel> assets) =>
        assets.Select(AssetPlace.Of).ToArray();
}

/// <summary>Browser history has its own focus, independent of the graph undo stack.
/// It stores only locations and recycle-bin IDs; graph edits are never overwritten.</summary>
internal sealed class AssetHistory
{
    private readonly List<AssetChange> _undo = [], _redo = [];
    internal string? UndoName => _undo.LastOrDefault()?.Name;
    internal string? RedoName => _redo.LastOrDefault()?.Name;
    internal event Action? Changed;
    internal void Clear() { _undo.Clear(); _redo.Clear(); Changed?.Invoke(); }
    internal void Forget(Guid id)
    {
        _undo.RemoveAll(c => c.BatchId == id);
        _redo.RemoveAll(c => c.BatchId == id);
        Changed?.Invoke();
    }
    internal void Record(AssetChange change)
    {
        if (change.Before.SequenceEqual(change.After)) return;
        _redo.Clear();
        _undo.Add(change);
        if (_undo.Count > 80) _undo.RemoveAt(0);
        Changed?.Invoke();
    }

    internal bool Apply(bool redo, Func<AssetChange, AssetChange?> perform)
    {
        var from = redo ? _redo : _undo;
        var to = redo ? _undo : _redo;
        if (from.Count == 0) return false;
        var applied = perform(from[^1]);
        if (applied is null) return false;
        from.RemoveAt(from.Count - 1);
        to.Add(applied);
        Changed?.Invoke();
        return true;
    }
}
