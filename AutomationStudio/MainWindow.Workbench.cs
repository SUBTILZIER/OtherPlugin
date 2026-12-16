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
    private Drawer _drawer = Drawer.None;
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
        RefreshThemeSwitch();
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

    private void GraphContext_Click(object sender, RoutedEventArgs e)
    {
        if (_activeEditorSession is not { } session || IsExecuting) return;
        var menu = new System.Windows.Controls.ContextMenu
        {
            Style = (Style)FindResource("DarkContextMenuStyle"),
            Placement = PlacementMode.Bottom, PlacementTarget = GraphContextButton,
        };
        foreach (var group in new[] { session.GraphListItems, session.FunctionListItems })
        {
            if (group.Count == 0) continue;
            if (menu.Items.Count != 0) menu.Items.Add(new Separator());
            foreach (var graph in group)
            {
                var item = new System.Windows.Controls.MenuItem
                {
                    Header = graph.Name, InputGestureText = graph.Kind == Graph.GraphAssetKind.Function ? "函数" : "事件图",
                    IsChecked = _activeAssetController?.ActiveItem == graph,
                    ToolTip = graph.Name,
                };
                item.Click += (_, _) =>
                {
                    if (IsExecuting || _activeEditorSession != session || !group.Contains(graph)) return;
                    LoadGraphItem(GetControllerForKind(graph.Kind), graph, snapshotCurrent: true);
                    UpdateGraphSectionVisibility();
                    UpdateEditorSessionChrome();
                    session.Surface?.GraphViewport.Focus();
                };
                menu.Items.Add(item);
            }
        }
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }

    private void RefreshToolDensity()
    {
        if (GraphContextButton is null) return;
        bool editing = _activeEditorSession is not null;
        bool quickSwitch = editing && ActualWidth >= 1240 && _activeAssetController?.ActiveItem is not null;
        GraphContextButton.Visibility = GraphContextSeparator.Visibility = quickSwitch ? Visibility.Visible : Visibility.Collapsed;
        GraphContextButton.IsEnabled = !IsExecuting;
        GraphContextLabel.Text = _activeAssetController?.ActiveItem?.Name ?? "";
        HistoryTools.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        MousePickButton.Visibility = PickSeparator.Visibility = !editing || ActualWidth >= 1000 ? Visibility.Visible : Visibility.Collapsed;
        CodeButton.Visibility = editing && ActualWidth >= 1000 ? Visibility.Visible : Visibility.Collapsed;
        FitButton.Visibility = ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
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

    private void ValueStarter_Click(object sender, RoutedEventArgs e) =>
        CreateValueExample("随机延迟", StarterGraph.CreateDataFlow, Graph.NodeKind.RandomInteger,
            "试跑一次：随机等待 200～800 毫秒，并打印这一次使用的时长。");

    private void FormatStarter_Click(object sender, RoutedEventArgs e) =>
        CreateValueExample("格式化文本", StarterGraph.CreateFormat, Graph.NodeKind.FormatText,
            "示例使用固定文本和坐标。按 F5 试跑，在日志查看两行结果。");

    private void RangeStarter_Click(object sender, RoutedEventArgs e) =>
        CreateValueExample("按范围取值", StarterGraph.CreateIndexedArray, Graph.NodeKind.ForRange,
            "从索引 1 开始，步长为 2。按 F5 将打印第 1、3 项。双击左侧变量可修改数组。");

    private void EachStarter_Click(object sender, RoutedEventArgs e) =>
        CreateValueExample("遍历坐标数组", StarterGraph.CreatePointArray, Graph.NodeKind.ForEachLoop,
            "遍历坐标数组，按索引和 X、Y 分量打印。示例不移动鼠标。");

    private void SumStarter_Click(object sender, RoutedEventArgs e) =>
        CreateValueExample("数组累计求和", StarterGraph.CreateAccumulator, Graph.NodeKind.IntegerAdd,
            "每轮将元素加入总分，循环完成后打印总分。变量在下次运行时重新初始化。");

    private void CastStarter_Click(object sender, RoutedEventArgs e) =>
        CreateValueExample("整数和浮点转换", StarterGraph.CreateConversion, Graph.NodeKind.MathTruncate,
            "浮点转整数默认向零取整。试跑可查看原值、整数和再转为浮点的值。");

    private void CreateValueExample(string title, Func<string, Graph.GraphFileModel> create,
        Graph.NodeKind selected, string message)
    {
        if (IsExecuting || _isClosing) return;
        var asset = CreateContentAsset(ContentAssetKind.Script, CreateUniqueContentName(title, _currentContentFolderId));
        asset.ParentFolderId = _currentContentFolderId;
        var item = asset.EventGraphs[0];
        item.Graph = create(item.Name);
        item.IsCompileDirty = item.IsDirty = true;
        ContentBrowserItems.Add(asset);
        RefreshContentBrowserViews();
        OpenContentAsset(asset);
        if (_activeEditorSession is { SurfaceContext: { } context } session)
        {
            context.SelectNode(session.Nodes.FirstOrDefault(n => n.NodeKind == selected));
            SetSideVisibility(context.Surface, item.Graph.Variables?.Count > 0, true);
            context.FitGraphToView();
        }
        if (selected == Graph.NodeKind.FormatText || item.Graph.Variables?.Count > 0) OpenDrawer(Drawer.Log);
        if (TryCheckpointWorkspace(showPrompt: true)) SetStatus(message);
    }

    private void HomeAssets_Click(object sender, RoutedEventArgs e)
    {
        OpenDrawer(Drawer.Assets);
        ContentBrowserListBox.Focus();
    }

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
            .OfType<ContentAssetViewModel>().Where(a => !a.IsFolder).Take(6);
        foreach (var asset in items)
        {
            var line = new DockPanel();
            bool script = asset.Kind == ContentAssetKind.Script;
            var mark = new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("OutlineGlyph"), Data = (System.Windows.Media.Geometry)FindResource(script ? "Glyph.Workflow" : "Glyph.Component"),
                Margin = new Thickness(0, 0, 12, 0),
            };
            mark.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, script ? "NodeImageBrush" : "NodeLogicBrush");
            line.Children.Add(mark);
            var badge = new TextBlock
            {
                Text = asset.IsDirty ? "待保存" : asset.KindLabel, FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            };
            badge.SetResourceReference(TextBlock.ForegroundProperty, asset.IsDirty ? "NodeLogBrush" : "EditorMutedTextBrush");
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
            string path = GetContentAssetPath(asset);
            var title = new TextBlock
            {
                Text = path, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            line.Children.Add(title);
            var button = new WpfButton
            {
                Style = (Style)FindResource("TopToolbarButtonStyle"),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch, Margin = new Thickness(4, 3, 4, 3),
                Padding = new Thickness(14, 11, 14, 11), ToolTip = path, Content = line,
            };
            button.SetResourceReference(BackgroundProperty, "EditorPanelElevatedBrush");
            button.SetResourceReference(BorderBrushProperty, "EditorPanelBorderBrush");
            System.Windows.Automation.AutomationProperties.SetName(button, $"打开{asset.Name}");
            button.Click += (_, _) => { if (ContentBrowserItems.Contains(asset) && !IsExecuting) OpenContentAsset(asset); };
            RecentItems.Children.Add(button);
        }
        RecentTitle.Text = RecentItems.Children.Count == 0 ? "打开已有项目" : "最近打开";
        EmptyRecentButton.Visibility = RecentItems.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Drawer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { Tag: string name } && Enum.TryParse<Drawer>(name, out var drawer))
            ToggleDrawer(drawer);
    }

    private void ToggleDrawer(Drawer drawer) => OpenDrawer(_drawer == drawer ? Drawer.None : drawer);
    private void CloseDrawer_Click(object sender, RoutedEventArgs e) => OpenDrawer(Drawer.None);

    private void ClosePane_Click(object sender, RoutedEventArgs e)
    {
        if (_drawer == Drawer.Split)
            OpenDrawer(sender == CloseAssetsButton ? Drawer.Log : Drawer.Assets);
        else
            OpenDrawer(Drawer.None);
    }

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
        LogColumn.MinWidth = logs ? 410 : 0;
        AssetsColumn.Width = assets || diagnostics ? new GridLength(split ? _splitFraction : 1, GridUnitType.Star) : new GridLength(0);
        DrawerSplitColumn.Width = new GridLength(split ? 7 : 0);
        LogColumn.Width = logs ? new GridLength(split ? 1 - _splitFraction : 1, GridUnitType.Star) : new GridLength(0);
        // The bottom bar selects a layout, not every pane visible in it.
        Selector.SetIsSelected(AssetsTab, _drawer == Drawer.Assets);
        Selector.SetIsSelected(LogTab, _drawer == Drawer.Log);
        Selector.SetIsSelected(SplitTab, split);
        Selector.SetIsSelected(TraceTab, _drawer == Drawer.Trace);
        Selector.SetIsSelected(IssuesTab, _drawer == Drawer.Issues);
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
        DiagnosticDetailPanel.Width = Math.Clamp(ActualWidth * .287, 250, 460);
        PositionText.Visibility = ActualWidth < 1020 ? Visibility.Collapsed : Visibility.Visible;
        PositionText.MaxWidth = Math.Max(100, ActualWidth * 0.25);
        PositionText.TextTrimming = TextTrimming.CharacterEllipsis;
        RefreshToolDensity();
    }

    private static void SetButtonActive(WpfButton button, bool active)
    {
        Selector.SetIsSelected(button, active);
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
