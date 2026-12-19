using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private readonly DispatcherTimer _draftTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.6) };
    private bool _recoveryPending;
    private bool _restoredWorkspace;
    private bool _loadingWorkspace;
    private long _draftEditSequence;
    private bool _draftOwned;
    private string[] _savedStructure = [];

    private IEnumerable<string> WorkspaceKeys() => WorkspaceKeys(ContentBrowserItems);
    private static IEnumerable<string> WorkspaceKeys(IEnumerable<ContentAssetViewModel> assets) => assets.SelectMany(a =>
        a.EventGraphs.Concat(a.Functions).Select(g => $"{a.Id}/{g.Id}").Prepend($"{a.ParentFolderId}/{a.Kind}/{a.Id}")).OrderBy(id => id, StringComparer.Ordinal);

    private bool HasUnsavedAssets() => _restoredWorkspace || PendingRunAssets().Any() ||
        ContentBrowserItems.Any(a => a.IsDirty || a.EventGraphs.Concat(a.Functions).Any(g => g.IsDirty)) ||
        _editorSessions.Any(s => !s.ContentAsset.IsPractice && s.GraphListItems.Concat(s.FunctionListItems).Any(g => g.IsDirty)) ||
        !WorkspaceKeys().SequenceEqual(_savedStructure);

    private void InitializeDrafts()
    {
        var recovery = _workspacePersistenceService.Recovery;
        _workspacePersistenceService.CapturePendingRestores = () => _trash?.PendingRestores();
        _savedStructure = WorkspaceKeys().ToArray();
        _draftTimer.Tick += WriteDraftOnIdle;
        ContentBrowserItems.CollectionChanged += (_, _) => { _contentBrowserIndex = null; RefreshRunEditBadge(); ScheduleDraft(); };
        _dirtyTimer.Tick += (_, _) => ReconcileDirty();
        try
        {
            recovery.SetBaseline();
            _recoveryPending = recovery.HasDraft;
            if (_recoveryPending) ContentRendered += OfferDraftRecovery;
        }
        catch (Exception ex) { Logger.Warn($"读取保存版本失败：{ex.Message}"); }
    }

    private void ClearUnneededDraft()
    {
        if (!_draftOwned) return;
        try
        {
            _workspacePersistenceService.Recovery.Discard();
            ShowDraftStatus("");
        }
        catch (Exception ex) { Logger.Warn($"清理旧草稿失败：{ex.Message}"); }
    }

    private void ShowDraftStatus(string text)
    {
        _draftOwned = !string.IsNullOrEmpty(text);
        DraftBadge.Text = text;
        DraftBadge.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ScheduleDraft()
    {
        if (_isClosing || _loadingWorkspace || _recoveryPending) return;
        QueueDirtyCheck();
        ++_draftEditSequence;
        ShowDraftStatus("未保存");
        _draftTimer.Stop();
        _draftTimer.Start();
    }

    private async void WriteDraftOnIdle(object? sender, EventArgs e)
    {
        _draftTimer.Stop();
        if (_isClosing || _loadingWorkspace || _recoveryPending) return;
        if (!HasUnsavedAssets()) { ClearUnneededDraft(); return; }
        if (_editorSessions.Any(s => s.SurfaceContext is { IsConfigured: true } context &&
            (context.NodeDragSelectionController.HasPointerGesture || context.PinConnectionController.IsConnecting ||
             context.ActiveAssetController?.IsLoadingGraph == true)))
        {
            ScheduleDraft();
            return;
        }
        try
        {
            // Do not end a text-edit group, commit incomplete numeric fields or
            // move the focus while taking an automatic recovery snapshot.
            foreach (var s in _editorSessions.Where(s => s.IsDirty))
            {
                GetSessionActiveAssetController(s)?.SnapshotActive();
                s.SaveToAsset();
            }
            var revision = _draftEditSequence;
            await _workspacePersistenceService.WriteDraftAsync();
            if (!_isClosing && revision == _draftEditSequence && HasUnsavedAssets()) ShowDraftStatus("草稿可恢复 · 待保存");
        }
        catch (Exception ex)
        {
            Logger.Error($"自动草稿失败：{ex.Message}");
            if (!_isClosing) SetStatus("草稿写入失败，修改仍在内存中。请使用 Ctrl+Shift+S 保存全部。");
        }
    }

    private void OfferDraftRecovery(object? sender, EventArgs e)
    {
        ContentRendered -= OfferDraftRecovery;
        var recovery = _workspacePersistenceService.Recovery;
        try
        {
            if (recovery.Read() is not { } draft) return;
            var decision = ThemedDialog.ShowCustom(this,
                $"发现 {draft.SavedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} 的未保存草稿（{draft.Library.ContentAssets.Count} 个资产）。\n" +
                (recovery.MatchesBase(draft) ? "" : "正式库已变更，恢复前请确认版本。\n") +
                "恢复只载入编辑器，保存全部后才更新正式库并启用脚本热键。保留副本将打开正式库。",
                "恢复工作区", MessageBoxImage.Question,
                new ThemedDialogButton("恢复草稿", MessageBoxResult.Yes, recovery.MatchesBase(draft)),
                new ThemedDialogButton("保留副本", MessageBoxResult.Cancel, !recovery.MatchesBase(draft)),
                new ThemedDialogButton("放弃草稿", MessageBoxResult.No));
            if (decision == MessageBoxResult.Yes)
            {
                RestoreDraft(draft);
            }
            else recovery.Discard(archive: decision != MessageBoxResult.No);
        }
        catch (Exception ex)
        {
            Logger.Error($"恢复草稿失败：{ex.Message}");
            SetStatus($"草稿读取异常，已保留文件：{recovery.DraftPath}");
        }
        finally
        {
            _recoveryPending = false;
            RefreshScriptHotkeys();
        }
    }

    private void RestoreDraft(WorkspaceDraft draft)
    {
        RestoreWorkspace(draft.Library, draft.PendingRunEdits?.Keys.ToHashSet(StringComparer.Ordinal));
        if (draft.PendingRestores is { Count: > 0 } receipts)
            Trash.ResumeRestores(receipts, ContentBrowserItems);
        foreach (var asset in ContentBrowserItems.Where(a => a.Kind == ContentAssetKind.Script))
            if (draft.PendingRunEdits?.TryGetValue(asset.Id, out var edit) == true &&
                edit is { Start: not null, Stop: not null })
                asset.SetRunEdit(edit);
        RefreshRunEditBadge();
    }

    private void RestoreWorkspace(GraphLibraryState state, IReadOnlySet<string>? pending = null)
    {
        var restored = GraphLibraryService.MapContentLibrary(state);
        _loadingWorkspace = true;
        try
        {
            CloseAllEditorSessions();
            _trash?.ForgetPending();
            _assetHistory.Clear();
            _contentClipboardAssets.Clear();
            EachBank(ShowPersonalAssets);
            ContentBrowserItems.Clear();
            foreach (var asset in restored)
            {
                asset.IsDirty = true;
                foreach (var item in asset.EventGraphs.Concat(asset.Functions))
                    item.IsDirty = item.IsCompileDirty = true;
                ContentBrowserItems.Add(asset);
            }
            SeparateLegacyLessons(false, pending);
            _restoredWorkspace = true;
            QueueDirtyCheck();
            ShowDraftStatus("已恢复 · 未保存");
            EachBank(() => _currentContentFolderId = null);
            ClearEditorSurface();
            RefreshContentBrowserViews();
            RefreshRecentItems();
            RefreshScriptHotkeys();
            SetStatus("已恢复到编辑器 · 正式库未改变 · 保存全部后恢复脚本热键");
        }
        finally { _loadingWorkspace = false; }
    }

    private void WorkspaceHistory_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || e.OriginalSource != sender) return;
        menu.Items.Clear();
        try
        {
            foreach (var group in _workspacePersistenceService.Recovery.Revisions().GroupBy(r => r.Kind))
            {
                var category = new MenuItem { Header = $"{group.Key}   ·   {group.Count()}" };
                foreach (var revision in group)
                {
                    var entry = new MenuItem
                    {
                        Header = revision.When.ToString("yyyy-MM-dd  HH:mm:ss"),
                        ToolTip = "仅载入为草稿 · 保存全部后更新正式版本",
                        IsEnabled = !IsExecuting && !_recoveryPending,
                    };
                    entry.Click += (_, _) => LoadSavedVersion(revision);
                    category.Items.Add(entry);
                }
                menu.Items.Add(category);
            }
        }
        catch (Exception ex) { Logger.Warn($"读取保存历史失败：{ex.Message}"); }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "暂无历史版本", IsEnabled = false });
    }

    private void LoadSavedVersion(WorkspaceRevision revision)
    {
        if (_isClosing || IsExecuting || _recoveryPending || _projectBusy) return;
        try
        {
            using var suspend = _scriptHotkeyService.SuspendTriggers();
            var draft = revision.Read();
            CommitInspectorAndSnapshotAllSessions();
            if (EditedPractices().Any())
            {
                SetStatus("请先关闭或另存修改过的临时练习。");
                return;
            }
            bool dirty = HasUnsavedAssets();
            if (ThemedDialog.ShowCustom(this,
                $"{revision.Kind}  ·  {revision.When:yyyy-MM-dd HH:mm:ss}  ·  {draft.Library.ContentAssets.Count} 个资产\n" +
                (dirty ? "当前未保存的个人修改将保留在「保存历史 → 恢复前」。\n" : "") +
                "将关闭编辑页，以草稿方式载入。保存全部前，不替换正式库，也不监听脚本热键。",
                "恢复历史版本", MessageBoxImage.Question,
                new ThemedDialogButton("载入草稿", MessageBoxResult.Yes),
                new ThemedDialogButton("取消", MessageBoxResult.Cancel, true)) != MessageBoxResult.Yes) return;
            if (dirty) _workspacePersistenceService.Checkpoint(beforeCompile: false);
            RestoreDraft(draft);
            TryCheckpointWorkspace(showPrompt: true);
        }
        catch (Exception ex) { ThemedDialog.Show(this, ex.Message, "恢复失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
