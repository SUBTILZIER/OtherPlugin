using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private bool _rightActive = true;
    private DrawerPair Pair => _appSettings.SplitPanels;
    private bool SplitVisible => !AssetsMaximized && _drawer == Drawer.Split;
    private bool Showing(Drawer kind) => AssetsMaximized ? kind == Drawer.Assets :
        _drawer == kind || _drawer == Drawer.Split && Pair.Contains(kind);

    private static string PanelName(Drawer panel) => panel switch
    {
        Drawer.Assets => "资产", Drawer.Trace => "运行记录", Drawer.Issues => "问题",
        Drawer.Log => "日志", _ => ""
    };

    private static readonly Drawer[] DockKinds = [Drawer.Assets, Drawer.Issues, Drawer.Trace, Drawer.Log];
    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private FrameworkElement PanelFor(Drawer panel) => panel switch
    {
        Drawer.Assets => AssetsPanel,
        Drawer.Trace => DiagnosticsPanel,
        Drawer.Issues => IssuesPanel,
        Drawer.Log => LogPanel,
        _ => throw new ArgumentOutOfRangeException(nameof(panel))
    };

    private void InitializeDocking()
    {
        LeftDockRail.Child = CreateRail(false);
        RightDockRail.Child = CreateRail(true);
        foreach (var button in new[] { AssetsTab, IssuesTab, TraceTab, LogTab })
            MakeDraggable(button, () => Enum.Parse<Drawer>((string)button.Tag));
        MakeDraggable(DockedBrowserTitle, () => Drawer.Assets);
        MakeDraggable(ShelfHeading, () => Drawer.Assets);
        MakeDraggable(LogHeading, () => Drawer.Log);
        MakeDraggable(DiagnosticTitle, () => Drawer.Trace);
        MakeDraggable(IssueTitle, () => Drawer.Issues);
        Deactivated += (_, _) => CancelDockDrag();
        Closed += (_, _) => CancelDockDrag();
    }

    private Grid CreateRail(bool right)
    {
        var rail = new Grid();
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Star), MaxHeight = 162 });
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var icons = new UniformGrid { Columns = 1, Rows = 5 };
        rail.Children.Add(icons);
        Button Tool(string glyph, string label)
        {
            var button = new Button
            {
                CommandParameter = FindResource("Glyph." + glyph),
                Style = (Style)FindResource("DockRailTool"),
                ToolTip = label
            };
            AutomationProperties.SetName(button, (right ? "右栏" : "左栏") + label);
            return button;
        }
        var grip = Tool("DragDock", "拖动面板 · 单击选择面板");
        grip.Cursor = Cursors.SizeAll;
        grip.Click += (_, _) => OpenDockMenu(grip, right);
        MakeDraggable(grip, () => right ? Pair.Right : Pair.Left);
        icons.Children.Add(grip);
        foreach (var kind in DockKinds)
        {
            var button = Tool(kind == Drawer.Assets ? "Folder" : kind.ToString(), PanelName(kind));
            button.Tag = kind;
            button.Click += (_, _) => ChooseDockPanel(kind, right);
            MakeDraggable(button, () => kind);
            icons.Children.Add(button);
        }
        return rail;
    }

    private void OpenDockMenu(Button owner, bool right)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = owner, Placement = PlacementMode.Right,
            Style = (Style)FindResource("DarkContextMenuStyle")
        };
        var current = right ? Pair.Right : Pair.Left;
        foreach (var panel in DockKinds)
        {
            var option = new MenuItem { Header = PanelName(panel), IsChecked = panel == current,
                InputGestureText = Pair.Contains(panel) && panel != current ? "交换" : "" };
            option.Click += (_, _) => ChooseDockPanel(panel, right);
            menu.Items.Add(option);
        }
        menu.Items.Add(new Separator());
        var solo = new MenuItem { Header = "仅显示此栏" };
        solo.Click += (_, _) => Solo(current);
        menu.Items.Add(solo);
        menu.IsOpen = true;
    }

    private static void RefreshRail(Border rail, Drawer current)
    {
        if (rail.Child is not Grid grid) return;
        foreach (var button in ((UniformGrid)grid.Children[0]).Children.OfType<Button>())
            if (button.Tag is Drawer kind) Selector.SetIsSelected(button, kind == current);
    }

    private void RememberDockSide(object sender, MouseButtonEventArgs e)
    {
        if (SplitVisible && e.ChangedButton == MouseButton.Left)
            _rightActive = e.GetPosition(DrawerBody).X > LeftDockColumn.ActualWidth;
    }

    private void ChooseDockPanel(Drawer panel, bool right)
    {
        if (!SplitVisible) return;
        _rightActive = right;
        if ((right ? Pair.Right : Pair.Left) == panel)
        {
            if (panel == Drawer.Assets && LibraryShelf.IsVisible) ShowPersonalAssets();
            return;
        }
        PlacePair(Pair.Place(panel, right));
    }

    private void PlacePair(DrawerPair pair)
    {
        _appSettings.SplitPanels = pair.Normalize();
        OpenDrawer(Drawer.Split);
        QueueLayoutSave();
    }

    private void Solo(Drawer panel) => OpenDrawer(panel, single: true);

    private void SwapDock_Click(object sender, RoutedEventArgs e)
    {
        if (!SplitVisible) return;
        _rightActive = !_rightActive;
        PlacePair(Pair.Swap());
    }

    private void EqualizeDock_Click(object sender, MouseButtonEventArgs e)
    {
        if (!SplitVisible) return;
        _appSettings.DrawerSplitFraction = .5;
        RenderDrawer();
        QueueLayoutSave();
        e.Handled = true;
    }

    private void LayoutDockPanels()
    {
        bool split = SplitVisible;
        bool open = AssetsMaximized || _drawer != Drawer.None;
        DrawerHandleRow.Height = new GridLength(open && !AssetsMaximized ? 7 : 0);
        DrawerBody.Visibility = VisibleIf(open);
        LogPanelSplitter.Visibility = VisibleIf(open && !AssetsMaximized);
        ContentLogSplitter.Visibility = SwapDrawerButton.Visibility =
            LeftDockRail.Visibility = RightDockRail.Visibility = VisibleIf(split);
        double fraction = _appSettings.DrawerSplitFraction;
        // Reserve the rail outside each pane. The original content controls never
        // change parents, so a swap retains scroll offsets, selection and drafts.
        static double Min(Drawer kind) => kind == Drawer.Assets ? 400 : 370;
        LeftDockColumn.MinWidth = split ? Min(Pair.Left) : 0;
        RightDockColumn.MinWidth = split ? Min(Pair.Right) : 0;
        LeftDockColumn.Width = new GridLength(split ? fraction : 1, GridUnitType.Star);
        DrawerSplitColumn.Width = new GridLength(split ? 7 : 0);
        RightDockColumn.Width = split ? new GridLength(1 - fraction, GridUnitType.Star) : new GridLength(0);
        foreach (var kind in DockKinds)
        {
            var panel = PanelFor(kind);
            Grid.SetColumn(panel, split && Pair.Right == kind ? 2 : 0);
            panel.Margin = new Thickness(split ? 36 : 0, 0, 0, 0);
            panel.Visibility = VisibleIf(Showing(kind));
        }
        RefreshRail(LeftDockRail, Pair.Left);
        RefreshRail(RightDockRail, Pair.Right);
        CloseAssetsButton.Visibility = VisibleIf(!AssetsMaximized);
        BrowserPin.Visibility = VisibleIf(!split && !AssetsMaximized);
        Selector.SetIsSelected(AssetsTab, Showing(Drawer.Assets));
        Selector.SetIsSelected(TraceTab, Showing(Drawer.Trace));
        Selector.SetIsSelected(IssuesTab, Showing(Drawer.Issues));
        Selector.SetIsSelected(LogTab, Showing(Drawer.Log));
        Selector.SetIsSelected(SplitTab, split);
        if (Showing(Drawer.Issues)) ClearNotice(NoticeKind.Issues);
    }

    private sealed record DockGesture(FrameworkElement Source, Point Start, Drawer Panel, Drawer Previous)
    {
        public bool Dragging;
    }
    private DockGesture? _dockGesture;

    private void MakeDraggable(FrameworkElement element, Func<Drawer> panel)
    {
        if (element is not Button) element.Cursor = Cursors.SizeAll;
        element.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_focusMode || AssetsMaximized || _dockGesture != null) return;
            var which = panel();
            if (!element.CaptureMouse()) return;
            _dockGesture = new(element, e.GetPosition(this), which, _drawer);
            e.Handled = true;
        };
        element.PreviewMouseMove += DockMouseMove;
        element.PreviewMouseLeftButtonUp += DockMouseUp;
        element.LostMouseCapture += (_, _) => { if (_dockGesture?.Source == element) CancelDockDrag(); };
    }

    private void DockMouseMove(object sender, MouseEventArgs e)
    {
        if (_dockGesture is not { } drag || drag.Source != sender) return;
        if (e.LeftButton != MouseButtonState.Pressed) { CancelDockDrag(); return; }
        UpdateDockDrag(e.GetPosition(this));
        e.Handled = true;
    }

    internal void UpdateDockDrag(Point at)
    {
        if (_dockGesture is not { } drag) return;
        if (!drag.Dragging)
        {
            if (Math.Abs(at.X - drag.Start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(at.Y - drag.Start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            drag.Dragging = true;
            if (_drawer == Drawer.None)
            {
                _drawer = drag.Panel;
                RenderDrawer();
                DrawerBody.UpdateLayout();
            }
            DragPanelName.Text = PanelName(drag.Panel);
            DockOverlay.Visibility = Visibility.Visible;
        }
        var local = TranslatePoint(at, DrawerBody);
        Canvas.SetLeft(DragPanelLabel, Math.Clamp(local.X + 14, 5, Math.Max(5, DrawerBody.ActualWidth - 94)));
        Canvas.SetTop(DragPanelLabel, Math.Clamp(local.Y + 12, 5, Math.Max(5, DrawerBody.ActualHeight - 34)));
        var zone = DropZone(at);
        Selector.SetIsSelected(DropLeft, zone == -1);
        Selector.SetIsSelected(DropCenter, zone == 0);
        Selector.SetIsSelected(DropRight, zone == 1);
    }

    private int? DropZone(Point at)
    {
        var p = TranslatePoint(at, DrawerBody);
        if (!new Rect(DrawerBody.RenderSize).Contains(p)) return null;
        return p.X < DrawerBody.ActualWidth * .375 ? -1 : p.X > DrawerBody.ActualWidth * .625 ? 1 : 0;
    }

    private void DockMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dockGesture is not { } drag || drag.Source != sender) return;
        e.Handled = true;
        FinishDockDrag(e.GetPosition(this));
    }

    internal void FinishDockDrag(Point point)
    {
        if (_dockGesture is not { } drag) return;
        var zone = DropZone(point);
        var inside = new Rect(drag.Source.RenderSize).Contains(TranslatePoint(point, drag.Source));
        CancelDockDrag();
        if (!drag.Dragging)
        {
            if (inside && drag.Source is Button button && button.IsEnabled)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            return;
        }
        if (zone == null) return;
        if (zone == 0) { Solo(drag.Panel); return; }
        _rightActive = zone > 0;
        PlacePair(Pair.Drop(drag.Previous, drag.Panel, _rightActive));
    }

    private bool CancelDockDrag()
    {
        if (_dockGesture is not { } drag) return false;
        _dockGesture = null;
        DockOverlay.Visibility = Visibility.Collapsed;
        if (drag.Source.IsMouseCaptured) drag.Source.ReleaseMouseCapture();
        if (drag.Dragging && drag.Previous == Drawer.None && _drawer == drag.Panel)
        {
            _drawer = Drawer.None;
            RenderDrawer();
        }
        return true;
    }
}
