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
    private void SeparateLegacyLessons(bool fromDisk, IReadOnlySet<string>? pending = null)
    {
        try
        {
            int removed = LessonUpgrade.Separate(ContentBrowserItems, fromDisk ? _graphLibraryService.LibraryPath : null, pending);
            if (removed > 0)
                SetStatus($"已将 {removed} 个未修改的内置案例迁到独立案例库，个人改动已保留。保存全部后生效。");
        }
        catch (Exception ex)
        {
            Logging.Logger.Warn("保留旧版案例：" + ex.Message);
            SetStatus("未完成旧版案例整理，已保留原始资产。");
        }
    }

    internal void BrowseLessons() => ShowShelf(false);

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
            _helpCenter = _scriptHotkeyService.TrackTool(new HelpCenter(this));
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
        else if (ActiveLesson is { } lesson)
            HelpWindow().ReadLesson(lesson);
        else HelpWindow().Home();
    }

    internal void OpenLesson(Lesson lesson, bool copy, string? nodeId = null)
    {
        if (IsExecuting || _isClosing || _projectBusy || _recoveryPending)
            throw new InvalidOperationException("工作台忙，请稍后再打开案例。");
        var asset = copy ? DemoLibrary.Fresh(lesson) :
            _editorSessions.Select(s => s.ContentAsset).FirstOrDefault(a => a.PracticeKey == lesson.Key) ??
            DemoLibrary.Practice(lesson);
        if (copy)
        {
            asset.Name = MakeUniqueContentName(lesson.Title + " · 练习", null);
            asset.ParentFolderId = null;
            asset.IsDirty = true;
            ContentBrowserItems.Add(asset);
            RememberAdded([asset], "复制演示案例");
            ShowPersonalAssets();
            SetContentSearch();
            EnterContentFolder(null);
        }
        var session = OpenOrActivateAsset(asset, asset.EventGraphs.First(), GraphAssetKind.EventGraph);
        if (copy && !TryCheckpointWorkspace(showPrompt: true)) return;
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
        SetStatus("已打开 " + asset.Name + (copy ? " · 副本默认不响应热键，请保存全部。" : " · 临时练习，按 F5 手动试跑。"));
    }

    private Lesson? ActiveLesson => Lessons.All.FirstOrDefault(l => l.Key == _activeContentAsset?.PracticeKey);
    private void CurrentLesson_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveLesson is { } lesson) HelpWindow().ReadLesson(lesson);
    }

    private void KeepPractice_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _activeEditorSession is not { ContentAsset.IsPractice: true } session) return;
        CommitSessionToAsset(session, applyInspector: true);
        PromotePractice(session);
        RefreshContentBrowserViews();
        LocateContentAsset(session.ContentAsset);
        UpdateEditorSessionChrome();
        TryShowActiveScriptPropertiesInInspector();
        if (TryCheckpointWorkspace(showPrompt: true))
            SetStatus("已另存为用户脚本，按 Ctrl+S 写入正式版本。");
    }

    private void PromotePractice(EditorSessionViewModel session)
    {
        var asset = session.ContentAsset;
        if (!asset.IsPractice) return;
        var lesson = Lessons.All.FirstOrDefault(l => l.Key == asset.PracticeKey);
        asset.PracticeKey = null;
        asset.Name = MakeUniqueContentName(lesson is not null && asset.Name == "练习 · " + lesson.Title
            ? lesson.Title : asset.Name, null);
        asset.IsScriptEnabled = false;
        asset.RunSettings = new ScriptRunSettings();
        asset.IsDirty = true;
        ContentBrowserItems.Add(asset);
        RememberAdded([asset], "另存临时练习");
        RememberRecent(asset);
    }

    private IEnumerable<EditorSessionViewModel> EditedPractices() =>
        _editorSessions.Where(s => s.ContentAsset.IsPractice && (s.IsDirty || s.ContentAsset.IsDirty));

    private bool ConfirmSavePractices()
    {
        var edited = EditedPractices().ToList();
        if (edited.Count == 0) return true;
        var answer = ThemedDialog.ShowCustom(this,
            $"{edited.Count} 个临时练习有改动。是否另存为不响应热键的个人脚本？原版案例不受影响。",
            "保存全部", MessageBoxImage.Question,
            new ThemedDialogButton("另存并保存", MessageBoxResult.Yes, true),
            new ThemedDialogButton("只保存我的资产", MessageBoxResult.No),
            new ThemedDialogButton("取消", MessageBoxResult.Cancel));
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes)
        {
            foreach (var session in edited) PromotePractice(session);
            RefreshContentBrowserViews();
            TryShowActiveScriptPropertiesInInspector();
        }
        return true;
    }

    private bool ConfirmClosePractice(EditorSessionViewModel session)
    {
        if (!session.ContentAsset.IsPractice || !(session.IsDirty || session.ContentAsset.IsDirty) || _loadingWorkspace || _isClosing) return true;
        var choice = ThemedDialog.ShowCustom(this, $"「{session.ContentAsset.Name}」的修改只在本页保留。", "关闭临时练习",
            MessageBoxImage.Question, new ThemedDialogButton("另存到我的资产", MessageBoxResult.Yes, true),
            new ThemedDialogButton("放弃练习", MessageBoxResult.No), new ThemedDialogButton("取消", MessageBoxResult.Cancel));
        if (choice == MessageBoxResult.Yes) { PromotePractice(session); RefreshContentBrowserViews(); }
        return choice is MessageBoxResult.Yes or MessageBoxResult.No;
    }

    private void ResetPractice_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _activeEditorSession is not { } session || ActiveLesson is not { } lesson) return;
        if (ThemedDialog.Show(this, "放弃本次练习的改动，重新打开内置原版？", "还原案例",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var clean = DemoLibrary.Practice(lesson);
            CloseEditorSessionCore(session, discardPractice: true);
            var opened = OpenOrActivateAsset(clean);
            opened.SurfaceContext?.FitGraphToView();
        }
        catch (Exception ex) { SetStatus($"还原失败：{ex.Message}"); }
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
