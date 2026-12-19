using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private readonly SavedAssetSet _savedAssets = new();
    private readonly DispatcherTimer _dirtyTimer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(175) };

    private void QueueDirtyCheck()
    {
        if (_isClosing) return;
        _dirtyTimer.Stop();
        _dirtyTimer.Start();
    }

    // Reconcile against serialized content, not the history cursor. Layout, settings,
    // moves and renames are dirty, but compilation state and the current view are not.
    private void ReconcileDirty()
    {
        _dirtyTimer.Stop();
        if (_loadingWorkspace || _isClosing || _recoveryPending) return;
        // Restoring before the deletion was saved can produce identical bytes.
        // The receipt is still pending until the user confirms the restore.
        var restoring = _trash?.PendingOwners();
        foreach (var a in ContentBrowserItems)
        {
            var session = _editorSessions.FirstOrDefault(s => s.ContentAsset == a);
            bool pendingRestore = restoring?.Contains(a.Id) == true;
            if (!pendingRestore && !a.IsDirty && session?.IsDirty != true && !a.EventGraphs.Concat(a.Functions).Any(g => g.IsDirty)) continue;
            if (session is not null)
            {
                var controller = GetSessionActiveAssetController(session);
                if (controller?.IsLoadingGraph == true || session.SurfaceContext?.NodeDragSelectionController.HasPointerGesture == true)
                {
                    QueueDirtyCheck();
                    continue;
                }
                controller?.SnapshotActive();
                session.SaveToAsset();
            }
            a.IsDirty = pendingRestore || !_savedAssets.Matches(a);
            if (!a.IsDirty) foreach (var g in a.EventGraphs.Concat(a.Functions)) g.IsDirty = false;
            session?.RefreshDirtyState();
        }
        RefreshDirtyIndicators();
        if (!HasUnsavedAssets()) ClearUnneededDraft();
    }

    private void RefreshDirtyIndicators()
    {
        if (_left is null || _right is null) return;
        var dirty = ContentBrowserItems.Count(a => a.HasUnsavedChanges && !a.IsFolder);
        var folders = ContentBrowserItems.Where(a => a.IsFolder).DistinctBy(a => a.Id)
            .ToDictionary(a => a.Id, StringComparer.Ordinal);
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in ContentBrowserItems.Where(a => a.HasUnsavedChanges))
        {
            var parent = item.ParentFolderId;
            while (parent != null && ancestors.Add(parent) && folders.TryGetValue(parent, out var folder))
                parent = folder.ParentFolderId;
        }
        foreach (var folder in folders.Values) folder.MarkDescendants(ancestors.Contains(folder.Id));
        _rootContentFolder.MarkDescendants(ancestors.Count != 0 || dirty != 0);
        EachBank(() =>
        {
            var filter = _scope!.Part<Button>("DirtyFilter");
            filter.Content = $"未保存 {dirty}";
            filter.SetResourceReference(ForegroundProperty, dirty > 0 ? "CompileDirtyBorderBrush" : "EditorTextBrush");
            Selector.SetIsSelected(filter, _scope.DirtyOnly);
            if (_scope.DirtyOnly) RefreshContentResults(CurrentContentQuery());
            UpdateSaveSelection();
        });
        UpdateEditorSessionChrome();
    }

    private void UpdateSaveSelection()
    {
        var bank = Bank(Drawer.Assets);
        bank.Part<Button>("SaveSelection").IsEnabled = !IsExecuting &&
            ContentBrowserListBox.SelectedItems.OfType<ContentAssetViewModel>().Any(a => a.ShowDirtyMark);
    }

    private void ToggleDirty_Click(object sender, RoutedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        var bank = _scope!;
        bank.DirtyOnly = !bank.DirtyOnly;
        if (bank.DirtyOnly) SetContentSearch();
        Selector.SetIsSelected(bank.Part<Button>("DirtyFilter"), bank.DirtyOnly);
        RefreshContentVisibleItemsForCurrentFolder();
        QueueLayoutSave();
    }

    private void SaveSelection_Click(object sender, RoutedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        if (sender is MenuItem && _contentBrowserContextTargetAsset is { } target &&
            !ContentBrowserListBox.SelectedItems.Contains(target)) SaveAssets([target]);
        else SaveAssets(GetSelectedContentAssetList());
        e.Handled = true;
    }

    private void SaveCurrentAsset(bool fromDetached)
    {
        if (RequireFullSaveAfterRecovery()) return;
        var session = GetOperationEditorSession();
        if (!fromDetached && (AssetsMaximized || session is null && (ContentBrowserListBox.IsKeyboardFocusWithin || ContentFolderListBox.IsKeyboardFocusWithin)))
        {
            if (!PersonalAssets.IsVisible) { SetStatus("案例与回收站中的内容不直接写入个人资产。"); return; }
            SaveAssets(GetSelectedContentAssetList());
            return;
        }
        if (session?.ContentAsset.IsPractice == true)
        {
            if (ThemedDialog.Show(this, "将当前练习另存为个人脚本并保存？副本默认禁止响应全局快捷键。",
                "保存当前练习", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            CommitSessionToAsset(session, applyInspector: true);
            PromotePractice(session);
            RefreshContentBrowserViews();
            TryShowActiveScriptPropertiesInInspector();
        }
        var target = session?.ContentAsset ?? PreviewScript;
        if (target is null) { SetStatus("请先打开一个脚本或函数库。"); return; }
        SaveAssets([target]);
    }

    private bool RequireFullSaveAfterRecovery()
    {
        if (!_restoredWorkspace) return false;
        SetStatus("当前是恢复草稿，正式库未改变。请核对内容后使用「保存全部」；保存当前或所选不会发布草稿。");
        return true;
    }

    internal bool SaveAssets(IEnumerable<ContentAssetViewModel> selection)
    {
        if (IsExecuting || _loadingWorkspace || _recoveryPending || _isClosing) return false;
        if (RequireFullSaveAfterRecovery()) return false;
        var selected = selection.Where(a => ContentBrowserItems.Contains(a) && !a.IsPractice)
            .DistinctBy(a => a.Id).ToList();
        if (selected.Count == 0) { SetStatus("请先选择要保存的资产。"); return false; }
        if (!CommitEditorInputs()) return false;
        CommitAllSessionsToAssets(applyInspectorForActive: true);
        var ids = selected.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var folder in selected.Where(a => a.IsFolder))
            foreach (var asset in ContentBrowserItems.Where(a => a.HasUnsavedChanges && GetContentBrowserIndex().IsInScope(a, folder.Id)))
                ids.Add(asset.Id);
        var targets = ContentBrowserItems.Where(a => ids.Contains(a.Id)).ToArray();
        foreach (var asset in targets)
        {
            if (_scriptRunManager.IsHotkeyRunActive(asset) || asset.IsEditing)
            {
                SetStatus($"请先停止运行或结束重命名：{asset.Name}");
                return false;
            }
            if (asset.RunEditError is { } error) { RevealRunSettings(asset, error); return false; }
        }
        ContentAssetViewModel[] merged;
        try
        {
            merged = _savedAssets.Merge(ContentBrowserItems, ids);
            // Merge may add a new ancestor folder to the selection. Check
            // the effective transaction before writing either draft or library.
            _trash?.ValidateSelection(ids);
            var plan = ScriptHotkeyPlan.Build(merged, a => a.RunSettings);
            if (plan.Issues.FirstOrDefault() is { } conflict)
            {
                SetStatus($"未保存：{conflict.Message}");
                var source = targets.FirstOrDefault(conflict.Involves);
                if (source != null && conflict.Opposite(source.Id) is { } target)
                    OfferHotkeyTarget(target, "热键冲突 · 未保存", conflict.Message +
                        (ids.Contains(target.Asset.Id) ? "" : " 未选中的脚本按已保存版本检查，互换热键时请一起保存。"));
                return false;
            }
            _workspacePersistenceService.PersistSelection(merged, selected[0].Id);
        }
        catch (Exception ex)
        {
            SetStatus($"未保存：{ex.Message}");
            Logging.Logger.Error($"保存所选失败：{ex.Message}");
            return false;
        }
        _trash?.CompleteSave(merged, ids);
        _savedAssets.Capture(merged);
        _published.Publish(merged);
        _savedStructure = WorkspaceKeys(merged).ToArray();
        foreach (var asset in ContentBrowserItems.Where(a => ids.Contains(a.Id)))
        {
            if (asset.PendingRunEdit != null)
            {
                asset.RunSettings = asset.EditingSettings;
                asset.SetRunEdit(null);
            }
            asset.IsDirty = false;
            foreach (var graph in asset.EventGraphs.Concat(asset.Functions)) graph.IsDirty = false;
            var session = _editorSessions.FirstOrDefault(s => s.ContentAsset == asset);
            session?.RefreshDirtyState();
            if (asset.Kind == ContentAssetKind.Script) RefreshScriptPropertiesSummaries(asset);
        }
        _draftTimer.Stop();
        ++_draftEditSequence;
        _draftOwned = true;
        RefreshRunEditBadge();
        ReconcileDirty();
        RefreshScriptHotkeys();
        if (HasUnsavedAssets() && !TryCheckpointWorkspace(false))
        {
            SetStatus("所选资产已保存，但其余修改的恢复草稿写入失败，请及时保存。");
            return true;
        }
        SetStatus($"已保存 {ids.Count} 项。");
        return true;
    }
}
