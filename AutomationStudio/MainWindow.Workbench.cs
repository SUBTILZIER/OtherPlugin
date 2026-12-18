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
    private bool DrawerPinned => _appSettings.PinnedDrawer != Drawer.None;
    private Drawer _lastOpenDrawer = Drawer.Split;
    private Drawer _drawer = Drawer.None;
    private Drawer _beforeFocus;
    private bool _focusMode;
    private bool _hasOpenEditor;
    private double _preferredDrawerHeight = 332;
    private EditorSessionViewModel? _observedSession;

    private IEnumerable<WpfButton> WorkbenchButtons() =>
    [
        SaveButton, UndoButton, RedoButton, SidebarButton, InspectorButton, FocusButton, RestoreFocusButton,
        CompileGraphButton, SearchGraphButton, FitButton, ArrangeButton, ZoomButton, AddNodeButton,
    ];

    private void InitializeWorkbench()
    {
        _journalTimer.Tick += JournalTimer_Tick;
        _assetHistory.Changed += RefreshAssetUndo;
        RefreshAssetUndo();
        Activated += (_, _) =>
        {
            if (!IsExecuting && _activeEditorSession?.DockMode == EditorDockMode.Detached &&
                _lastMainEditorSession is { DockMode: EditorDockMode.Tab } session && _editorSessions.Contains(session))
                ActivateEditorSessionForSurfaceInteraction(session);
        };
        RefreshCommandHints();
        RefreshThemeSwitch();
        RefreshRecentItems();
        InitializeDocking();
        RefreshDirtyIndicators();
        EachBank(() => { ApplyAssetView(); RefreshShelfVisibility(); RestoreBank(); });
        _rightActive = _appSettings.ActiveRight;
        WorkspaceBody.SizeChanged += (_, _) => SizeDrawer();
        _drawer = DrawerPinned ? _appSettings.PinnedDrawer : _appSettings.LastDock;
        if (_drawer != Drawer.None) _lastOpenDrawer = _drawer;
        RenderDrawer();
        UpdateEditorToolbarVisibility();
    }

    public bool IsAssetList => Bank(Drawer.Assets).IsAssetList;
    public bool WideAssetList => ContentBrowserListBox?.ActualWidth >= 590;

    private void AssetList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SourceBank(sender) is { } bank) bank.WideAssetList = e.NewSize.Width >= 590;
    }

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        Bank(Drawer.Assets).IsAssetList = !IsAssetList;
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
        SetAssetsMaximized(false);
        var defaults = new AppSettings();
        _appSettings.GraphSidebarWidth = defaults.GraphSidebarWidth;
        _appSettings.InspectorWidth = defaults.InspectorWidth;
        _appSettings.LogPanelHeight = defaults.LogPanelHeight;
        _appSettings.ContentTreeWidth = defaults.ContentTreeWidth;
        _appSettings.PinnedDrawer = Drawer.Split;
        _appSettings.AssetListView = false;
        _appSettings.CanvasPattern = defaults.CanvasPattern;
        AppThemeService.Apply(_appSettings);
        EachBank(() =>
        {
            _scope!.IsAssetList = _scope.DirtyOnly = false;
            _scope.Channel = Drawer.Log;
            ApplyAssetView();
        });
        _rightActive = false;
        _appSettings.SplitPanels = defaults.SplitPanels;
        _appSettings.DrawerSplitFraction = defaults.DrawerSplitFraction;
        _lastOpenDrawer = Drawer.Split;
        ApplyMainLayoutSettings();
        foreach (var session in _editorSessions)
            session.Surface?.ResetPanels(_appSettings);
        EachBank(ShowPersonalAssets);
        OpenDrawer(Drawer.Split);
        QueueLayoutSave();
        SetStatus("已恢复默认布局。");
    }

    private void QuickScript_Click(object sender, RoutedEventArgs e) => CreateAndOpenScript(sample: false);

    private void HomeAssets_Click(object sender, RoutedEventArgs e)
    {
        OpenDrawer(Drawer.Assets);
        ContentBrowserListBox.Focus();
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
        RememberAdded([asset], "新建脚本");
        RefreshContentBrowserViews();
        OpenContentAsset(asset);
        if (!TryCheckpointWorkspace(showPrompt: true)) return;
        SetStatus(sample ? "选择「试跑一次」查看结果，也可以修改分支条件再试。" : "右键画布或从引脚拖出连线来添加节点。");
    }

    private void RememberRecent(ContentAssetViewModel asset)
    {
        if (asset.IsPractice || _appSettings.RecentAssetIds.FirstOrDefault() == asset.Id) return;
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
        if (sender is not WpfButton { Tag: string name } || !Enum.TryParse<Drawer>(name, out var drawer)) return;
        if (SplitVisible && SourceBank(sender) is { } bank)
            ChooseDockPanel(drawer, bank == _right);
        else ToggleDrawer(drawer);
    }

    private void PinDrawer_Click(object sender, RoutedEventArgs e)
    {
        SetAssetsMaximized(false);
        if (IsDrawerPreview)
        {
            OpenDrawer(_appSettings.PinnedDrawer, peek: true);
            return;
        }
        if (DrawerPinned)
            _appSettings.PinnedDrawer = Drawer.None;
        else
        {
            if (_focusMode) ToggleFocusMode();
            if (_drawer == Drawer.None) OpenDrawer(_lastOpenDrawer);
            _appSettings.PinnedDrawer = _drawer;
        }
        EachBank(UpdateDrawerPin);
        QueueLayoutSave();
        SetStatus(DrawerPinned ? "底部面板已固定，打开或关闭脚本时保持展开。" : "已取消固定，底部面板恢复自动收起。");
    }

    private void UpdateDrawerPin()
    {
        bool pinned = DrawerPinned;
        SetButtonActive(PinDrawerButton, pinned);
        SetButtonActive(BrowserPin, pinned);
        PinDrawerButton.CommandParameter = FindResource(pinned ? "Glyph.Pin" : "Glyph.PinTilted");
        PinDrawerButton.Content = IsDrawerPreview ? "返回固定" : pinned ? "已固定" : "固定";
        PinDrawerButton.ToolTip = IsDrawerPreview ? "返回原来固定的面板" : pinned ? "取消固定底部面板" : "固定底部面板，切换脚本时保持展开";
        BrowserPin.CommandParameter = PinDrawerButton.CommandParameter;
        BrowserPin.ToolTip = PinDrawerButton.ToolTip;
        System.Windows.Automation.AutomationProperties.SetName(PinDrawerButton, PinDrawerButton.ToolTip.ToString());

        string suffix = pinned ? " · 已固定" : " · 再点收起";
        AssetsTab.ToolTip = "资产 · 可拖动停靠" + suffix;
        IssuesTab.ToolTip = "查看编译和运行前检查结果" + suffix;
        TraceTab.ToolTip = "查看每一步的输入、输出和耗时" + suffix;
        LogTab.ToolTip = "日志 · 可拖动停靠" + suffix;
        SplitTab.ToolTip = SplitVisible ? "合并为单栏 · 保留当前栏" :
            $"并排：{PanelName(Pair.Left)} + {PanelName(Pair.Right)} · 拖动标签可自定义";
        string close = SplitVisible ? "关闭此栏，保留另一栏" : IsDrawerPreview ? "返回原来固定的面板" :
            pinned ? "取消固定并收起面板" : "收起面板";
        CloseAssetsButton.ToolTip = CloseShelf.ToolTip = CloseLogButton.ToolTip =
            CloseIssuesButton.ToolTip = CloseDiagnosticsButton.ToolTip = close;
    }

    private void ToggleDrawer(Drawer drawer)
    {
        if (AssetsMaximized)
        {
            SetAssetsMaximized(false);
            if ((drawer == Drawer.Assets && Showing(drawer)) || (drawer == Drawer.Split && SplitVisible)) return;
        }
        if (SplitVisible && drawer == Drawer.Split)
        {
            Solo(_rightActive ? Pair.Right : Pair.Left);
            return;
        }
        if (_drawer == drawer && DrawerPinned) return;
        OpenDrawer(_drawer == drawer ? Drawer.None : drawer);
    }

    private bool IsDrawerPreview => DrawerPinned && _drawer is Drawer.Issues or Drawer.Trace && _drawer != _appSettings.PinnedDrawer;

    private void ClosePane_Click(object sender, RoutedEventArgs e)
    {
        if (AssetsMaximized) SetAssetsMaximized(false);
        if (SplitVisible)
        {
            var closing = SourceBank(sender) ?? ActiveBank;
            ActivateBank(closing == _left ? _right : _left);
            Solo(_rightActive ? Pair.Right : Pair.Left);
        }
        else if (IsDrawerPreview) OpenDrawer(_appSettings.PinnedDrawer, peek: true);
        else OpenDrawer(Drawer.None);
    }

    private void OpenDrawer(Drawer drawer, bool peek = false, bool single = false)
    {
        CancelDockDrag();
        // A validation callback may request a peek. It can signal the badge but
        // only a user's explicit choice may replace either pinned view.
        if (peek && DrawerPinned && DrawerPair.IsPanel(drawer) && !Showing(drawer))
        {
            if (drawer == Drawer.Issues) OfferIssueDetails();
            return;
        }
        if (AssetsMaximized && drawer != Drawer.Assets) SetAssetsMaximized(false);
        if (drawer != Drawer.None && _focusMode) ToggleFocusMode();
        if (SplitVisible && !single && DrawerPair.IsPanel(drawer))
        {
            bool right = _rightActive;
            if (Displayed(ActiveBank) != drawer && Pair.Contains(drawer)) right = Pair.Right == drawer;
            else if (!Pair.Contains(drawer) && Group(drawer) == Drawer.Log && Group(Displayed(ActiveBank)) != Drawer.Log)
            {
                if (Group(Pair.Right) == Drawer.Log) right = true;
                else if (Group(Pair.Left) == Drawer.Log) right = false;
            }
            ChooseDockPanel(drawer, right);
            return;
        }
        if (drawer == Drawer.Assets && !peek && !single) ShowPersonalAssets();
        if (drawer == Drawer.Issues) ClearNotice(NoticeKind.Issues);
        if (drawer != _drawer && DrawerBody.IsKeyboardFocusWithin)
            TryGetActiveEditorSurface()?.GraphViewport.Focus();
        // Explicit tab changes move the pin; an explicit close releases it.
        // Focus mode only changes the visible drawer, not the saved preference.
        if (drawer != Drawer.None && (!peek || !DrawerPinned)) _lastOpenDrawer = drawer;
        if (!peek && DrawerPinned && drawer != _appSettings.PinnedDrawer)
        {
            _appSettings.PinnedDrawer = drawer;
            QueueLayoutSave();
        }
        _drawer = drawer;
        if (!peek) { _appSettings.LastDock = drawer; QueueLayoutSave(); }
        RenderDrawer();
    }

    private void RenderDrawer()
    {
        EachBank(UpdateDrawerPin);
        LayoutDockPanels();
        SizeDrawer();
        EachBank(() =>
        {
            var displayed = Displayed(_scope!);
            if (displayed == Drawer.Trace) RefreshDiagnostics();
            if (displayed == Drawer.Issues) RefreshIssues();
        });
    }

    private void SizeDrawer()
    {
        bool open = _drawer != Drawer.None;
        double max = WorkspaceBody.ActualHeight > 1 ? Math.Max(150, WorkspaceBody.ActualHeight - 200) : 2000;
        LogRow.MinHeight = open ? 150 : 0;
        LogRow.MaxHeight = max;
        LogRow.Height = new GridLength(open ? Math.Clamp(_preferredDrawerHeight, 150, max) : 0);
        SwapDrawerButton.Style = (Style)FindResource(ActualWidth < 1050 ? "WorkbenchIcon" : "WorkbenchTool");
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
        CancelDockDrag();
        SetAssetsMaximized(false);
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
            if (!DrawerPinned && !SplitVisible) OpenDrawer(hasEditor ? Drawer.None : Drawer.Assets);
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
