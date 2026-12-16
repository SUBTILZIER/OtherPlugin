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

    private IEnumerable<string> WorkspaceKeys() => ContentBrowserItems.SelectMany(a =>
        a.EventGraphs.Concat(a.Functions).Select(g => $"{a.Id}/{g.Id}").Prepend($"{a.ParentFolderId}/{a.Kind}/{a.Id}"));

    private bool HasUnsavedAssets() => _restoredWorkspace ||
        ContentBrowserItems.Any(a => a.IsDirty || a.EventGraphs.Concat(a.Functions).Any(g => g.IsDirty)) ||
        _editorSessions.Any(s => s.GraphListItems.Concat(s.FunctionListItems).Any(g => g.IsDirty)) ||
        !WorkspaceKeys().SequenceEqual(_savedStructure);

    private void InitializeDrafts()
    {
        var recovery = _workspacePersistenceService.Recovery;
        _savedStructure = WorkspaceKeys().ToArray();
        _draftTimer.Tick += WriteDraftOnIdle;
        ContentBrowserItems.CollectionChanged += (_, _) => { RefreshRunEditBadge(); ScheduleDraft(); };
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
            if (!_isClosing) SetStatus("草稿写入失败，修改仍在内存中。请使用 Ctrl+S 保存。");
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
            if (decision == MessageBoxResult.Yes) RestoreWorkspace(draft.Library);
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

    private void RestoreWorkspace(GraphLibraryState state)
    {
        var restored = GraphLibraryService.MapContentLibrary(state);
        _loadingWorkspace = true;
        try
        {
            CloseAllEditorSessions();
            ContentBrowserItems.Clear();
            foreach (var asset in restored)
            {
                asset.IsDirty = true;
                foreach (var item in asset.EventGraphs.Concat(asset.Functions))
                    item.IsDirty = item.IsCompileDirty = true;
                ContentBrowserItems.Add(asset);
            }
            InstallLessons(organizeLegacy: false);
            _restoredWorkspace = true;
            ShowDraftStatus("已恢复 · 未保存");
            _currentContentFolderId = null;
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
            foreach (var file in _workspacePersistenceService.Recovery.History())
            {
                var entry = new MenuItem { Header = File.GetLastWriteTime(file).ToString("yyyy-MM-dd  HH:mm:ss"), IsEnabled = !IsExecuting };
                entry.Click += (_, _) => LoadSavedVersion(file);
                menu.Items.Add(entry);
            }
        }
        catch (Exception ex) { Logger.Warn($"读取保存历史失败：{ex.Message}"); }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "暂无历史版本", IsEnabled = false });
    }

    private void LoadSavedVersion(string file)
    {
        if (_isClosing || IsExecuting || _recoveryPending) return;
        try
        {
            var state = JsonSerializer.Deserialize<GraphLibraryState>(File.ReadAllBytes(file))
                ?? throw new InvalidDataException("历史版本为空。");
            CommitInspectorAndSnapshotAllSessions();
            bool dirty = HasUnsavedAssets() || PendingRunAssets().Any();
            if (ThemedDialog.ShowCustom(this,
                (dirty ? "将先保存当前修改，再" : "将") + "关闭编辑页，并把所选版本作为未保存草稿打开。\n" +
                $"版本时间：{File.GetLastWriteTime(file):yyyy-MM-dd HH:mm:ss} · {state.ContentAssets.Count} 个资产",
                "恢复历史版本", MessageBoxImage.Question,
                new ThemedDialogButton(dirty ? "保存并恢复" : "载入草稿", MessageBoxResult.Yes, true),
                new ThemedDialogButton("取消", MessageBoxResult.Cancel)) != MessageBoxResult.Yes) return;
            if (dirty && !SaveAllAssets()) return;
            RestoreWorkspace(state);
            TryCheckpointWorkspace(showPrompt: true);
        }
        catch (Exception ex) { ThemedDialog.Show(this, ex.Message, "恢复失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
