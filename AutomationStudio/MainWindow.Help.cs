using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private HelpCenter? _helpCenter;
    private Lesson? _menuLesson;
    private string? _lessonLoadError;

    private bool HiddenLesson(ContentAssetViewModel asset) =>
        _appSettings.HideDemoFolder && (asset.Id == DemoLibrary.RootId ||
            GetContentBrowserIndex().IsInScope(asset, DemoLibrary.RootId));

    private int InstallLessons(bool organizeLegacy)
    {
        try
        {
            _lessonLoadError = null;
            bool first = !ContentBrowserItems.Any(a => a.Id == DemoLibrary.RootId);
            var additions = DemoLibrary.Missing(ContentBrowserItems);
            foreach (var asset in additions) ContentBrowserItems.Add(asset);
            if (organizeLegacy && first)
            {
                int archived = DemoLibrary.ArchiveLegacy(ContentBrowserItems, _graphLibraryService.LibraryPath);
                if (archived > 0) SetStatus($"已整理 {archived} 个原有资产至演示案例 / 旧版保留。保存全部后生效。");
            }
            return additions.Count(a => !a.IsFolder);
        }
        catch (Exception ex)
        {
            _lessonLoadError = ex.Message;
            Logging.Logger.Warn("载入演示案例：" + ex.Message);
            SetStatus("演示案例未完整载入，可从帮助中心恢复。");
            return 0;
        }
    }

    internal string RestoreLessons()
    {
        if (IsExecuting || _isClosing || _recoveryPending) return "请在工作台空闲时恢复";
        int count = InstallLessons(false);
        RefreshContentBrowserViews();
        if (count > 0) TryCheckpointWorkspace(showPrompt: false);
        return _lessonLoadError is null ? count > 0 ? $"已补回 {count} 个案例" : "所有案例均已就绪" : "恢复失败：" + _lessonLoadError;
    }

    internal void BrowseLessons()
    {
        if (IsExecuting) throw new InvalidOperationException("请先停止执行。");
        if (_appSettings.HideDemoFolder)
        {
            _appSettings.HideDemoFolder = false;
            QueueLayoutSave();
        }
        if (!ContentBrowserItems.Any(a => a.Id == DemoLibrary.RootId)) RestoreLessons();
        var folder = ContentBrowserItems.FirstOrDefault(a => a.Id == DemoLibrary.RootId && a.IsFolder)
            ?? throw new InvalidOperationException(_lessonLoadError ?? "请在设置中恢复案例库。");
        if (_focusMode) ToggleFocusMode();
        OpenDrawer(Drawer.Assets);
        SetContentSearch();
        folder.IsTreeExpanded = true;
        EnterContentFolder(folder);
        ContentBrowserListBox.Focus();
    }

    internal void SwitchHelpTheme() => ThemeToggle_Click(this, new RoutedEventArgs());

    internal AppSettings HelpSettings => _appSettings;
    internal void MarkLearned(string key)
    {
        if (!_appSettings.CompletedLessons.Remove(key)) _appSettings.CompletedLessons.Add(key);
        QueueLayoutSave();
    }

    private HelpCenter HelpWindow()
    {
        if (_helpCenter is null)
        {
            _helpCenter = new HelpCenter(this);
            _helpCenter.Closed += (_, _) => _helpCenter = null;
            _helpCenter.Show();
        }
        if (_helpCenter.WindowState == WindowState.Minimized) _helpCenter.WindowState = WindowState.Normal;
        _helpCenter.Activate();
        return _helpCenter;
    }

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        bool resume = _helpCenter?.WindowState == WindowState.Minimized;
        var window = HelpWindow();
        if (!resume) window.Home();
    }
    private void Lessons_Click(object sender, RoutedEventArgs e) => HelpWindow().Examples();
    private void Manual_Click(object sender, RoutedEventArgs e) => HelpWindow().ReadChapter(Handbook.Chapters[0]);
    private void LessonGuide_Click(object sender, RoutedEventArgs e)
    {
        if (_menuLesson is { } lesson) HelpWindow().ReadLesson(lesson);
    }

    private void LessonCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_menuLesson is { } lesson)
            try { OpenLesson(lesson, true); }
            catch (Exception ex) { SetStatus(ex.Message); }
    }

    private void ShowHelpForSelection()
    {
        var node = _activeEditorSession?.Nodes.FirstOrDefault(n => n.IsSelected);
        if (node is not null && NodePresentationCatalog.TryGet(node.NodeKind, out _))
            HelpWindow().ReadNode(node.NodeKind, node);
        else if (Lessons.All.FirstOrDefault(l => l.AssetId == _activeContentAsset?.Id) is { } lesson)
            HelpWindow().ReadLesson(lesson);
        else HelpWindow().Home();
    }

    internal void OpenLesson(Lesson lesson, bool copy, string? nodeId = null)
    {
        if (IsExecuting || _isClosing || _projectBusy || _recoveryPending)
            throw new InvalidOperationException("工作台忙，请稍后再打开案例。");
        var asset = ContentBrowserItems.FirstOrDefault(a => a.Id == lesson.AssetId);
        if (copy)
        {
            asset = DemoLibrary.Fresh(lesson);
            asset.Name = CreateUniqueContentName(lesson.Title + " · 练习", null);
            asset.ParentFolderId = null;
            asset.IsDirty = true;
            ContentBrowserItems.Add(asset);
            SetContentSearch();
            EnterContentFolder(null);
        }
        else if (asset is null)
        {
            RestoreLessons();
            asset = ContentBrowserItems.FirstOrDefault(a => a.Id == lesson.AssetId);
        }
        if (asset is null) throw new InvalidOperationException(_lessonLoadError ?? "缺少演示案例。");
        var session = OpenOrActivateAsset(asset, asset.EventGraphs.First(), GraphAssetKind.EventGraph);
        if (copy) TryCheckpointWorkspace(showPrompt: true);
        if (session.SurfaceContext is { } context)
        {
            context.FitGraphToView();
            if (nodeId != null)
            {
                var node = session.Nodes.FirstOrDefault(n => n.Id == nodeId)
                    ?? throw new InvalidOperationException("当前案例已修改，原节点不存在。可复制原版重新练习。");
                context.Surface.RevealNode(node);
            }
        }
        SetStatus("已打开 " + asset.Name + " · 试跑一次后在日志中核对结果。");
    }

    internal void AddFromHandbook(NodeKind kind)
    {
        if (IsExecuting || _isClosing || _activeEditorSession?.SurfaceContext is not { } context ||
            context.Surface.IsExecutionFrozen || context.ActiveAssetController?.ActiveItem is null)
            throw new InvalidOperationException("请先打开一个可编辑的图表。");
        var viewport = context.Surface.GraphViewport;
        context.NodePaletteController.AddFromHelp(kind, new System.Windows.Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2));
    }
}
