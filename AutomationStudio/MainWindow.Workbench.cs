using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using WpfButton = System.Windows.Controls.Button;
using WpfMouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private enum Drawer { None, Assets, Issues, Trace, Log, Split }
    private Drawer _drawer = Drawer.Assets;
    private Drawer _beforeFocus;
    private bool _focusMode;
    private bool _hasOpenEditor;
    private double _preferredDrawerHeight = 220;
    private double _splitFraction = .5;
    private EditorSessionViewModel? _observedSession;

    private IEnumerable<WpfButton> WorkbenchButtons() =>
    [
        SaveButton, UndoButton, RedoButton, SidebarButton, InspectorButton, FocusButton, RestoreFocusButton,
        CompileGraphButton, SearchGraphButton, FitButton, ArrangeButton, ZoomButton, AddNodeButton,
    ];

    private void InitializeWorkbench()
    {
        _journalTimer.Tick += JournalTimer_Tick;
        Activated += (_, _) =>
        {
            if (!IsExecuting && _activeEditorSession?.DockMode == EditorDockMode.Detached &&
                _lastMainEditorSession is { DockMode: EditorDockMode.Tab } session && _editorSessions.Contains(session))
                ActivateEditorSessionForSurfaceInteraction(session);
        };
        RefreshCommandHints();
        RefreshRecentItems();
        ApplyAssetView();
        WorkspaceBody.SizeChanged += (_, _) => SizeDrawer();
        RenderDrawer();
        UpdateEditorToolbarVisibility();
    }

    public bool IsAssetList => _appSettings.AssetListView;
    public bool WideAssetList => ContentBrowserListBox?.ActualWidth >= 590;

    private void AssetList_SizeChanged(object sender, SizeChangedEventArgs e) =>
        OnPropertyChanged(nameof(WideAssetList));

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        _appSettings.AssetListView = !_appSettings.AssetListView;
        ApplyAssetView();
        QueueLayoutSave();
    }

    private void ApplyAssetView()
    {
        var list = ContentBrowserListBox;
        list.ItemsPanel = (ItemsPanelTemplate)list.Resources[IsAssetList ? "AssetRowsPanel" : "AssetGridPanel"];
        list.ItemTemplate = (DataTemplate)list.Resources[IsAssetList ? "AssetRows" : "AssetTiles"];
        ViewModeButton.CommandParameter = FindResource(IsAssetList ? "Glyph.Tiles" : "Glyph.List");
        ViewModeButton.ToolTip = IsAssetList ? "切换到图标视图" : "切换到列表视图";
        OnPropertyChanged(nameof(IsAssetList));
        OnPropertyChanged(nameof(WideAssetList));
        if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
    }

    private void Tabs_Wheel(object sender, WpfMouseWheelEventArgs e)
    {
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void ToolMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ResetWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (_focusMode) ToggleFocusMode();
        var defaults = new AppSettings();
        _appSettings.GraphSidebarWidth = defaults.GraphSidebarWidth;
        _appSettings.InspectorWidth = defaults.InspectorWidth;
        _appSettings.LogPanelHeight = defaults.LogPanelHeight;
        _appSettings.ContentTreeWidth = defaults.ContentTreeWidth;
        _splitFraction = 0.5;
        ApplyMainLayoutSettings();
        foreach (var session in _editorSessions)
            session.Surface?.ResetPanels(_appSettings);
        OpenDrawer(_activeEditorSession is null ? Drawer.Assets : Drawer.None);
        QueueLayoutSave();
        SetStatus("已恢复默认布局。");
    }

    private void QuickScript_Click(object sender, RoutedEventArgs e) => CreateAndOpenScript(sample: false);
    private void Sample_Click(object sender, RoutedEventArgs e) => CreateAndOpenScript(sample: true);

    private void VisionStarter_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _isClosing) return;
        var asset = CreateContentAsset(ContentAssetKind.Script, CreateUniqueContentName("屏幕找图", _currentContentFolderId));
        asset.ParentFolderId = _currentContentFolderId;
        var item = asset.EventGraphs[0];
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode();
        var find = factory.CreateFindImageNode();
        find.X = start.X + start.Width + 90;
        find.Y = start.Y;
        graph.AddNode(start);
        graph.AddNode(find);
        graph.CreateConnection(start.FindPin("exec_out")!, find.FindPin("exec_in")!);
        item.Graph = graph.ExportGraphModel(item.Name);
        item.IsDirty = item.IsCompileDirty = true;
        ContentBrowserItems.Add(asset);
        RefreshContentBrowserViews();
        OpenContentAsset(asset);
        if (_activeEditorSession is { SurfaceContext: { } context } session &&
            session.Nodes.OfType<Graph.FindImageNodeViewModel>().FirstOrDefault() is { } selected)
        {
            context.SelectNode(selected);
            SetSideVisibility(context.Surface, false, true);
            context.FitGraphToView();
        }
        if (TryCheckpointWorkspace(showPrompt: true)) SetStatus("先在右侧点击「屏幕框选」，选取目标后单独测试识别。");
    }

    private void CreateAndOpenScript(bool sample)
    {
        if (IsExecuting) return;
        string name = CreateUniqueContentName(sample ? "条件判断示例" : "新脚本", _currentContentFolderId);
        var asset = CreateContentAsset(ContentAssetKind.Script, name);
        asset.ParentFolderId = _currentContentFolderId;
        if (sample)
        {
            var item = asset.EventGraphs[0];
            item.Graph = StarterGraph.Create(item.Name);
        }

        ContentBrowserItems.Add(asset);
        RefreshContentBrowserViews();
        OpenContentAsset(asset);
        if (!TryCheckpointWorkspace(showPrompt: true)) return;
        SetStatus(sample ? "选择「试跑一次」查看结果，也可以修改分支条件再试。" : "右键画布或从引脚拖出连线来添加节点。");
    }

    private void RememberRecent(ContentAssetViewModel asset)
    {
        if (_appSettings.RecentAssetIds.FirstOrDefault() == asset.Id) return;
        var ids = _appSettings.RecentAssetIds;
        ids.Remove(asset.Id);
        ids.Insert(0, asset.Id);
        if (ids.Count > 6) ids.RemoveRange(6, ids.Count - 6);
        QueueLayoutSave();
    }

    private void RefreshRecentItems()
    {
        RecentItems.Children.Clear();
        var items = _appSettings.RecentAssetIds.Select(id => ContentBrowserItems.FirstOrDefault(a => a.Id == id))
            .OfType<ContentAssetViewModel>().Where(a => !a.IsFolder).Take(4);
        foreach (var asset in items)
        {
            var button = new WpfButton
            {
                Style = (Style)FindResource("TopToolbarButtonStyle"),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                ToolTip = GetContentAssetPath(asset),
                Content = new TextBlock
                {
                    Text = (asset.Kind == ContentAssetKind.Script ? "脚本    " : "函数库    ") + asset.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            button.Click += (_, _) => { if (ContentBrowserItems.Contains(asset) && !IsExecuting) OpenContentAsset(asset); };
            RecentItems.Children.Add(button);
        }
        RecentTitle.Text = RecentItems.Children.Count == 0 ? "第一次使用" : "最近打开";
    }

    private void Drawer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { Tag: string name } && Enum.TryParse<Drawer>(name, out var drawer))
            ToggleDrawer(drawer);
    }

    private void ToggleDrawer(Drawer drawer) => OpenDrawer(_drawer == drawer ? Drawer.None : drawer);
    private void CloseDrawer_Click(object sender, RoutedEventArgs e) => OpenDrawer(Drawer.None);

    private void OpenDrawer(Drawer drawer)
    {
        if (drawer != Drawer.None && _focusMode) ToggleFocusMode();
        if (drawer != _drawer && DrawerBody.IsKeyboardFocusWithin)
            TryGetActiveEditorSurface()?.GraphViewport.Focus();
        _drawer = drawer;
        RenderDrawer();
    }

    private void RenderDrawer()
    {
        bool split = _drawer == Drawer.Split;
        bool assets = split || _drawer == Drawer.Assets;
        bool logs = split || _drawer == Drawer.Log;
        bool diagnostics = _drawer is Drawer.Issues or Drawer.Trace;
        bool open = _drawer != Drawer.None;
        DrawerHandleRow.Height = new GridLength(open ? 7 : 0);
        DrawerBody.Visibility = LogPanelSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AssetsPanel.Visibility = assets ? Visibility.Visible : Visibility.Collapsed;
        LogPanel.Visibility = logs ? Visibility.Visible : Visibility.Collapsed;
        ContentLogSplitter.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPanel.Visibility = diagnostics ? Visibility.Visible : Visibility.Collapsed;
        AssetsColumn.MinWidth = assets ? 370 : 0;
        LogColumn.MinWidth = logs ? 370 : 0;
        AssetsColumn.Width = assets || diagnostics ? new GridLength(split ? _splitFraction : 1, GridUnitType.Star) : new GridLength(0);
        DrawerSplitColumn.Width = new GridLength(split ? 7 : 0);
        LogColumn.Width = logs ? new GridLength(split ? 1 - _splitFraction : 1, GridUnitType.Star) : new GridLength(0);
        SetButtonActive(AssetsTab, assets);
        SetButtonActive(LogTab, logs);
        SetButtonActive(SplitTab, split);
        SetButtonActive(TraceTab, _drawer == Drawer.Trace);
        SetButtonActive(IssuesTab, _drawer == Drawer.Issues);
        SizeDrawer();
        if (diagnostics) RefreshDiagnostics();
    }

    private void SizeDrawer()
    {
        bool open = _drawer != Drawer.None;
        double max = WorkspaceBody.ActualHeight > 1 ? Math.Max(150, WorkspaceBody.ActualHeight - 200) : 2000;
        LogRow.MinHeight = open ? 150 : 0;
        LogRow.MaxHeight = max;
        LogRow.Height = new GridLength(open ? Math.Clamp(_preferredDrawerHeight, 150, max) : 0);
        PositionText.Visibility = ActualWidth < 1020 ? Visibility.Collapsed : Visibility.Visible;
        PositionText.MaxWidth = Math.Max(100, ActualWidth * 0.25);
        PositionText.TextTrimming = TextTrimming.CharacterEllipsis;
        MousePickButton.Visibility = CodeButton.Visibility = ActualWidth < 1000 ? Visibility.Collapsed : Visibility.Visible;
        FitButton.Visibility = ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void SetButtonActive(WpfButton button, bool active)
    {
        if (active)
            button.SetResourceReference(BackgroundProperty, "EditorSectionHeaderAccentBrush");
        else
            button.ClearValue(BackgroundProperty);
    }

    private void ToggleFocusMode()
    {
        if (_activeEditorSession is null && !_focusMode) return;
        _focusMode = !_focusMode;
        if (_focusMode) _beforeFocus = _drawer;
        _drawer = _focusMode ? Drawer.None : _beforeFocus;
        foreach (var session in _editorSessions)
            session.Surface?.SetFocusMode(_focusMode);
        UpdateEditorToolbarVisibility();
        RenderDrawer();
        TryGetActiveEditorSurface()?.GraphViewport.Focus();
    }

    private void SetSideVisibility(EditorSurfaceControl surface, bool sidebar, bool visible)
    {
        if (_focusMode) ToggleFocusMode();
        surface.SetPanel(sidebar, visible);
    }

    private void ObserveWorkbenchSession()
    {
        bool hasEditor = _editorSessions.Count > 0;
        if (hasEditor != _hasOpenEditor)
        {
            _hasOpenEditor = hasEditor;
            if (!hasEditor)
            {
                if (_focusMode) ToggleFocusMode();
                RefreshRecentItems();
            }
            OpenDrawer(hasEditor ? Drawer.None : Drawer.Assets);
        }
        var session = _activeEditorSession;
        if (ReferenceEquals(session, _observedSession)) return;
        if (_observedSession?.Surface is { } previous)
        {
            previous.PanelStateChanged -= UpdatePanelButtons;
            previous.GraphZoomTransform.Changed -= ZoomChanged;
        }
        if (_observedSession?.CommandService is { } oldHistory)
            oldHistory.StateChanged -= UpdateHistoryButtons;

        _observedSession = session;
        if (session?.Surface is { } surface && session.CommandService is { } history)
        {
            RememberRecent(session.ContentAsset);
            surface.SetFocusMode(_focusMode);
            surface.PanelStateChanged += UpdatePanelButtons;
            surface.GraphZoomTransform.Changed += ZoomChanged;
            history.StateChanged += UpdateHistoryButtons;
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(session, _activeEditorSession)) return;
                if (TabItems.ItemContainerGenerator.ContainerFromItem(session) is FrameworkElement tab)
                    tab.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
        UpdatePanelButtons();
        ZoomChanged(null, EventArgs.Empty);
    }

    private void UpdatePanelButtons()
    {
        var surface = _activeEditorSession?.Surface;
        SetButtonActive(SidebarButton, surface?.SidebarOpen == true);
        SetButtonActive(InspectorButton, surface?.InspectorOpen == true);
    }

    private void ZoomChanged(object? sender, EventArgs e)
    {
        ZoomButton.Visibility = _activeEditorSession is null ? Visibility.Collapsed : Visibility.Visible;
        ZoomButton.Content = $"{_activeEditorSession?.Surface?.GraphZoomTransform.ScaleX * 100:0}%";
    }

    private void UpdateHistoryButtons()
    {
        var history = _activeEditorSession?.CommandService;
        UndoButton.IsEnabled = !IsExecuting && history?.CanUndo == true;
        RedoButton.IsEnabled = !IsExecuting && history?.CanRedo == true;
        UndoButton.ToolTip = $"撤销 {history?.UndoName}    {ShortcutText(EditorShortcutAction.Undo)}";
        RedoButton.ToolTip = $"重做 {history?.RedoName}    {ShortcutText(EditorShortcutAction.Redo)}";
    }
}
