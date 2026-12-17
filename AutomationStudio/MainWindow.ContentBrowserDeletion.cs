using System.Windows;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private bool DeleteContentAssetsWithPolicy(IReadOnlyCollection<ContentAssetViewModel> requestedTargets)
    {
        if (IsExecuting || _recoveryPending || _loadingWorkspace) return false;
        var targets = GetTopLevelContentAssets(requestedTargets);
        if (targets.Count == 0)
            return false;

        bool hasNonEmptyFolder = targets.Any(target =>
            target.IsFolder && ContentBrowserItems.Any(item => item.ParentFolderId == target.Id));
        bool deleteFolderContents;

        if (hasNonEmptyFolder)
        {
            string folderNames = string.Join("、", targets
                .Where(target => target.IsFolder && ContentBrowserItems.Any(item => item.ParentFolderId == target.Id))
                .Select(target => target.Name));
            var result = ThemedDialog.ShowCustom(
                this,
                $"文件夹“{folderNames}”包含内容，是否删除文件夹内容？",
                "删除文件夹",
                MessageBoxImage.Question,
                new ThemedDialogButton("全部移入回收站", MessageBoxResult.Yes),
                new ThemedDialogButton("仅回收文件夹", MessageBoxResult.No),
                new ThemedDialogButton("取消", MessageBoxResult.Cancel));
            if (result == MessageBoxResult.Cancel)
                return true;

            deleteFolderContents = result == MessageBoxResult.Yes;
        }
        else
        {
            string message = targets.Count == 1
                ? $"是否移入回收站：{targets[0].Name}？"
                : $"是否将 {targets.Count} 个资产移入回收站？\n\n{string.Join("\n", targets.Take(8).Select(item => "- " + item.Name))}{(targets.Count > 8 ? "\n..." : string.Empty)}";
            var result = ThemedDialog.ShowCustom(
                this,
                message,
                "删除资产",
                MessageBoxImage.Question,
                new ThemedDialogButton("移入回收站", MessageBoxResult.Yes),
                new ThemedDialogButton("取消", MessageBoxResult.Cancel));
            if (result != MessageBoxResult.Yes)
                return true;

            deleteFolderContents = true;
        }

        var plan = ContentAssetDeletionPlanner.Build(ContentBrowserItems, targets, deleteFolderContents);
        try
        {
            var batch = MoveToTrash(plan);
            if (batch is not null)
            {
                var before = batch.Items.Select(a => new AssetPlace(a.Id, a.Name, a.ParentFolderId)).ToArray();
                _assetHistory.Record(new AssetChange("移入回收站", before, [], batch.Id));
                if (TryCheckpointWorkspace(false))
                    SetStatus($"已回收 {before.Length} 个资产 · 在资产区按 Ctrl+Z 撤销，或打开回收站。");
            }
        }
        catch (Exception ex) { AssetFailure(ex); }
        return true;
    }

    private TrashBatch? MoveToTrash(ContentAssetDeletionPlan plan)
    {
        CommitInspectorAndSnapshotAllSessions();
        var deletingItems = ContentBrowserItems
            .Where(item => plan.DeleteIds.Contains(item.Id))
            .ToList();
        if (!CanDeleteContentAssets(deletingItems)) return null;
        var functions = deletingItems.SelectMany(a => a.Functions).Select(g => g.Id).ToHashSet();
        var remainingCallers = ContentBrowserItems.Where(a => !plan.DeleteIds.Contains(a.Id))
            .Where(a => a.EventGraphs.Concat(a.Functions).Any(g =>
                g.Graph.Nodes.Any(n => n.FunctionId is not null && functions.Contains(n.FunctionId))))
            .Select(a => a.Name).ToList();
        if (remainingCallers.Count > 0)
            throw new InvalidOperationException("仍被以下资产引用，请先移除调用或一起回收：\n" + string.Join("、", remainingCallers.Take(12)));

        var promoted = ContentBrowserItems.Where(i => plan.ReparentById.ContainsKey(i.Id)).ToList();
        var pending = deletingItems.Where(a => RunEditFor(a) != null).ToDictionary(a => a.Id, a => RunEditFor(a)!);
        var placements = AssetRecovery.PlanPromotions(ContentBrowserItems, plan);
        var batch = Trash.Store(deletingItems, GetContentAssetPath(deletingItems[0]), promoted, pending, placements);
        // Nothing in the workspace is removed until a complete snapshot is durable.
        CloseEditorSessionsForAssetIds(plan.DeleteIds.ToHashSet(StringComparer.Ordinal));

        var byId = ContentBrowserItems.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var folderCursor = _currentContentFolderId;
        var visitedFolders = new HashSet<string>(StringComparer.Ordinal);
        while (folderCursor is not null &&
               plan.DeleteIds.Contains(folderCursor) &&
               visitedFolders.Add(folderCursor) &&
               byId.TryGetValue(folderCursor, out var deletedFolder))
        {
            folderCursor = deletedFolder.ParentFolderId;
        }
        _currentContentFolderId = folderCursor;

        foreach (var (childId, place) in placements)
        {
            if (byId.TryGetValue(childId, out var child) && !plan.DeleteIds.Contains(childId))
            {
                child.Name = place.Name;
                child.ParentFolderId = place.Parent;
                child.IsDirty = true;
            }
        }

        foreach (var item in deletingItems)
        {
            _pendingRunSettings.Remove(item);
            ContentBrowserItems.Remove(item);
        }

        _appSettings.RecentAssetIds.RemoveAll(id => plan.DeleteIds.Contains(id));
        _contentClipboardAssets.RemoveAll(a => plan.DeleteIds.Contains(a.Id));
        RefreshRecentItems();
        RefreshScriptHotkeys();
        if (EmptyEditorPanel.Child is ScriptPropertiesSummaryControl preview && plan.DeleteIds.Contains(preview.Asset.Id))
            RestoreEmptyEditorDefaultPanelIfIdle();
        _contentBrowserContextTargetAsset = null;
        _contentBrowserContextTargetsAsset = false;
        _contentFolderSelectionActive = false;
        _contentRangeAnchor = null;
        ContentBrowserListBox.SelectedItems.Clear();
        ContentFolderListBox.SelectedItem = null;
        RefreshContentBrowserViews();
        if (ContentBrowserListBox.IsVisible) ContentBrowserListBox.Focus();
        return batch;
    }
}
