using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Services;

internal sealed partial class AssetRecovery
{
    private sealed record Pending(string Fingerprint, string[] Owners);
    private readonly Dictionary<Guid, Pending> _restored = [];

    // The receipt remains durable while its contents live only in the editor.
    // A restored draft must identify the same receipt AND contain its assets;
    // a bare recycle-bin ID is never sufficient authority to delete a file.
    private static string Fingerprint(TrashBatch batch) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(batch, Json)));

    internal void MarkRestored(TrashBatch batch)
    {
        _restored[batch.Id] = new(Fingerprint(batch),
            batch.Graph is { } graph ? [graph.OwnerId] : batch.Items.Select(item => item.Id).ToArray());
        _changed?.Invoke();
    }

    internal void MarkGraphRestored(Guid id, RemovedGraph restored)
    {
        // Undo can outlive the backing receipt (e.g. permanent deletion).
        // Restoring the in-memory snapshot still succeeds; never adopt another
        // graph that happened to replace the file.
        try
        {
            var batch = Read(id);
            if (batch.Graph != null && Fingerprint(batch) == Fingerprint(batch with { Graph = restored }))
                MarkRestored(batch);
        }
        catch (Exception e) { Logger.Warn("图表已恢复，未改动回收记录：" + e.Message); }
    }

    internal void ForgetPending()
    {
        if (_restored.Count == 0) return;
        _restored.Clear();
        _changed?.Invoke();
    }

    internal IReadOnlySet<string>? PendingOwners() => _restored.Count == 0 ? null :
        _restored.Values.SelectMany(batch => batch.Owners).ToHashSet(StringComparer.Ordinal);

    // Always detach on the UI thread; asynchronous writers must not enumerate
    // a live dictionary while another restore or save is taking place.
    internal Dictionary<Guid, string>? PendingRestores() => _restored.Count == 0 ? null :
        _restored.ToDictionary(kv => kv.Key, kv => kv.Value.Fingerprint);

    internal void ValidateSelection(IReadOnlySet<string> selected)
    {
        foreach (var batch in _restored.Values)
            if (batch.Owners.Any(selected.Contains) && !batch.Owners.All(selected.Contains))
                throw new InvalidOperationException("同一批恢复的资产需要一起保存。请选中整批资产或使用「保存全部」，其他修改未发布。");
    }

    private static bool ContainsBatch(TrashBatch batch, IReadOnlyDictionary<string, ContentAssetViewModel> rows)
    {
        if (batch.Graph is { } graph)
            return rows.TryGetValue(graph.OwnerId, out var owner) && !owner.IsFolder &&
                (graph.Kind == GraphAssetKind.Function ? owner.Functions : owner.EventGraphs)
                    .Any(g => g.Id == graph.Item.Id && g.Kind == graph.Kind);

        // Names and folder locations can legitimately change after restoration.
        // Graph IDs and ownership, unlike labels, must remain unambiguous.
        foreach (var item in batch.Items)
        {
            if (!rows.TryGetValue(item.Id, out var asset) || asset.Kind != item.Kind) return false;
            if (!asset.EventGraphs.Select(g => g.Id).ToHashSet(StringComparer.Ordinal)
                .IsSupersetOf(item.EventGraphs.Select(g => g.Id))) return false;
            if (!asset.Functions.Select(g => g.Id).ToHashSet(StringComparer.Ordinal)
                .IsSupersetOf(item.Functions.Select(g => g.Id))) return false;
        }
        return true;
    }

    private static Dictionary<string, ContentAssetViewModel> UniqueAssets(IEnumerable<ContentAssetViewModel> assets)
    {
        var candidates = assets.Where(a => !a.IsPractice).ToArray();
        var rows = candidates.GroupBy(a => a.Id, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var asset in candidates)
        foreach (var graph in asset.EventGraphs.Concat(asset.Functions))
        {
            if (owners.TryAdd(graph.Id, asset.Id)) continue;
            rows.Remove(asset.Id);
            rows.Remove(owners[graph.Id]);
        }
        return rows;
    }

    private TrashBatch? Match(Guid id, string fingerprint, IReadOnlyDictionary<string, ContentAssetViewModel> rows)
    {
        var batch = Read(id);
        return Fingerprint(batch) == fingerprint && ContainsBatch(batch, rows) ? batch : null;
    }

    internal void ResumeRestores(IReadOnlyDictionary<Guid, string> pending, IEnumerable<ContentAssetViewModel> workspace)
    {
        var rows = UniqueAssets(workspace);
        foreach (var (id, fingerprint) in pending)
        {
            try
            {
                if (Match(id, fingerprint, rows) is { } batch) MarkRestored(batch);
            }
            catch (Exception e) { Logger.Warn("回收记录缺失或已更改，恢复草稿时保留现状：" + e.Message); }
        }
    }

    // Called only after the formal write succeeds. A failed or unrelated save
    // must not retire the receipt. Re-read it to avoid consuming a replacement.
    internal void CompleteSave(IEnumerable<ContentAssetViewModel> committed, IReadOnlySet<string>? selected = null)
    {
        if (_restored.Count == 0) return;
        var rows = UniqueAssets(committed);
        foreach (var (id, info) in _restored.ToArray())
        {
            if (selected != null && !info.Owners.All(selected.Contains)) continue;
            _restored.Remove(id);
            try
            {
                if (Match(id, info.Fingerprint, rows) != null) File.Delete(FileFor(id));
            }
            catch (Exception e) { Logger.Warn("清理已恢复副本失败，已保留回收记录：" + e.Message); }
            _changed?.Invoke();
        }
    }
}
