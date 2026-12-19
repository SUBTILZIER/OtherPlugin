using System.Windows;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private readonly AssetHistory _assetHistory = new();
    private AssetRecovery? _trash;
    private AssetRecovery Trash => _trash ??= new AssetRecovery(_graphLibraryService.LibraryPath, QueueTrashRefresh);

    private void RefreshAssetUndo() => EachBank(RefreshBankUndo);

    private void RefreshBankUndo()
    {
        var undo = _assetHistory.UndoName;
        var redo = _assetHistory.RedoName;
        UndoAssetButton.IsEnabled = undo != null;
        RedoAssetButton.IsEnabled = redo != null;
        UndoAssetButton.ToolTip = undo == null ? "暂无可撤销的资产操作" :
            $"撤销：{undo}   ·   {ShortcutText(EditorShortcutAction.Undo)}";
        RedoAssetButton.ToolTip = redo == null ? "暂无可重做的资产操作" :
            $"重做：{redo}   ·   {ShortcutText(EditorShortcutAction.Redo)}";
    }

    private void AssetFailure(Exception ex)
    {
        Logging.Logger.Warn($"资产操作失败：{ex.Message}");
        SetStatus(ex.Message);
        ThemedDialog.Show(this, ex.Message, "资产操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RememberAdded(IEnumerable<ContentAssetViewModel> items, string name) =>
        _assetHistory.Record(new AssetChange(name, [], AssetChange.Capture(items)));

    private void RememberMove(IEnumerable<ContentAssetViewModel> items, string? parent)
    {
        var rows = items.ToArray();
        var before = AssetChange.Capture(rows);
        foreach (var item in rows) MoveContentAsset(item, parent);
        _assetHistory.Record(new AssetChange("移动资产", before, AssetChange.Capture(rows)));
    }

    private void ApplyRename(ContentAssetViewModel item, string name)
    {
        var before = AssetPlace.Of(item);
        item.Name = name;
        item.IsDirty = true;
        _assetHistory.Record(new AssetChange("重命名资产", [before], [AssetPlace.Of(item)]));
    }

    private List<ContentAssetViewModel> RestoreBatch(Guid id)
    {
        var batch = Trash.Read(id);
        var rows = AssetRecovery.Materialize(batch, ContentBrowserItems);
        var map = rows.ToDictionary(a => a.Id);
        foreach (var item in rows)
        {
            if (item.Kind == ContentAssetKind.Script && batch.PendingEdits?.TryGetValue(item.Id, out var edit) == true &&
                edit is { Start: not null, Stop: not null })
                item.SetRunEdit(edit);
            ContentBrowserItems.Add(item);
        }
        foreach (var place in batch.PromotedChildren)
        {
            // A child may have been moved elsewhere after deleting just its folder.
            var child = ContentBrowserItems.FirstOrDefault(a => a.Id == place.Id);
            if (place.Parent is null || !map.TryGetValue(place.Parent, out var parent) || !parent.IsFolder ||
                child is null || child.ParentFolderId != parent.ParentFolderId ||
                batch.PromotedAs?.GetValueOrDefault(child.Id) != AssetPlace.Of(child) ||
                IsDescendantFolder(parent.Id, child.Id)) continue;
            child.Name = MakeUniqueContentName(place.Name, parent.Id, child);
            child.ParentFolderId = parent.Id;
            child.IsDirty = true;
        }
        Trash.MarkRestored(batch);
        return rows;
    }

    private void RestoreDeleted(Guid id)
    {
        if (IsExecuting || _recoveryPending) return;
        try
        {
            var batch = Trash.Read(id);
            if (batch.Graph is { } graph)
            {
                CommitInspectorAndSnapshotAllSessions();
                var owner = ContentBrowserItems.SingleOrDefault(a => a.Id == graph.OwnerId)
                    ?? throw new InvalidOperationException("请先恢复原脚本或函数库。");
                if (!RestoreGraph(owner, graph, id)) return;
                ForgetGraphDeletion(id);
                ShowPersonalAssets();
                RefreshContentBrowserViews();
                LocateContentAsset(owner);
                var item = owner.EventGraphs.Concat(owner.Functions).Single(g => g.Id == graph.Item.Id);
                OpenOrActivateAsset(owner, item, item.Kind);
                SetStatus($"已恢复「{item.Name}」到「{owner.Name}」，请保存全部。");
                return;
            }
            var items = RestoreBatch(id);
            _assetHistory.Forget(id);
            _assetHistory.Record(new AssetChange("恢复资产", [], AssetChange.Capture(items), id));
            ShowPersonalAssets();
            RefreshContentBrowserViews();
            LocateContentAsset(items[0]);
            if (TryCheckpointWorkspace(false)) SetStatus($"已恢复 {items.Count} 项，脚本默认不响应热键。请保存全部。");
        }
        catch (Exception ex) { AssetFailure(ex); }
    }

    private void UndoAsset_Click(object sender, RoutedEventArgs e) => ApplyAssetHistory(false);
    private void RedoAsset_Click(object sender, RoutedEventArgs e) => ApplyAssetHistory(true);

    private void ApplyAssetHistory(bool redo)
    {
        if (IsExecuting || _loadingWorkspace || _recoveryPending) return;
        string? name = redo ? _assetHistory.RedoName : _assetHistory.UndoName;
        if (name is null) { SetStatus(redo ? "没有可重做的资产操作。" : "没有可撤销的资产操作。"); return; }
        try
        {
            var reveal = new List<ContentAssetViewModel>();
            bool ok = _assetHistory.Apply(redo, change =>
            {
                var from = redo ? change.Before : change.After;
                var to = redo ? change.After : change.Before;
                var byId = ContentBrowserItems.ToDictionary(a => a.Id);
                if (from.Length == 0)
                {
                    if (change.BatchId is not { } id) return null;
                    var restored = RestoreBatch(id);
                    reveal.AddRange(restored);
                    var positions = AssetChange.Capture(restored);
                    return redo ? change with { After = positions } : change with { Before = positions };
                }

                var items = from.Select(p => byId.GetValueOrDefault(p.Id) is { } item && AssetPlace.Of(item) == p
                    ? item : throw new InvalidOperationException("资产已移动或改名，本次操作未覆盖后续修改。")).ToList();
                if (to.Length == 0)
                {
                    var ids = from.Select(p => p.Id).ToHashSet();
                    var children = ContentBrowserItems.Where(a => a.ParentFolderId is { } parent && ids.Contains(parent) &&
                        !ids.Contains(a.Id)).ToDictionary(a => a.Id, a => byId[a.ParentFolderId!].ParentFolderId);
                    if (items.Any(a => a.HasUnsavedChanges && !a.IsFolder && _editorSessions.Any(s => s.ContentAsset == a)) &&
                        ThemedDialog.Show(this, "将关闭编辑页并把当前修改一起移到回收站。确定继续？", "回收资产",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return null;
                    var batch = MoveToTrash(new(ids, children));
                    return batch == null ? null : change with { BatchId = batch.Id };
                }

                var moving = items.Select(a => a.Id).ToHashSet();
                foreach (var p in to)
                {
                    if (p.Parent != null && (!byId.TryGetValue(p.Parent, out var folder) || !folder.IsFolder ||
                        IsDescendantFolder(p.Parent, p.Id))) throw new InvalidOperationException("目标目录已改变。");
                    if (ContentBrowserItems.Any(a => !moving.Contains(a.Id) && a.ParentFolderId == p.Parent &&
                        string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("目标目录存在同名资产，本次操作未覆盖该资产。");
                }
                foreach (var p in to)
                {
                    var item = byId[p.Id];
                    item.ParentFolderId = p.Parent;
                    item.Name = p.Name;
                    item.IsDirty = true;
                    reveal.Add(item);
                }
                return change;
            });
            if (!ok) return;
            ShowPersonalAssets();
            RefreshContentBrowserViews();
            RefreshRecentItems();
            if (reveal.Count > 0) LocateContentAsset(reveal[0]);
            if (ContentBrowserListBox.IsVisible) ContentBrowserListBox.Focus();
            if (TryCheckpointWorkspace(false)) SetStatus((redo ? "已重做：" : "已撤销：") + name);
        }
        catch (Exception ex) { AssetFailure(ex); }
    }
}
