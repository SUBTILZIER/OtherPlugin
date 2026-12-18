using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckDocking(MainWindow w, bool capture)
    {
        FrameworkElement Panel(Drawer kind) => kind switch
        {
            Drawer.Assets => w.AssetsPanel, Drawer.Log => w.LogPanel, Drawer.Issues => w.IssuesPanel,
            Drawer.Trace => w.DiagnosticsPanel, _ => throw new ArgumentException()
        };
        Button Rail(bool right, Drawer panel) =>
            Visuals<Button>(right ? w.RightDockRail : w.LeftDockRail).Single(b => Equals(b.Tag, panel));
        void Choose(bool right, Drawer panel)
        {
            Click(Rail(right, panel));
            Idle(w);
        }
        Button CloseFor(Drawer panel) => panel switch
        {
            Drawer.Assets => w.LibraryShelf.IsVisible ? w.CloseShelf : w.CloseAssetsButton,
            Drawer.Issues => w.CloseIssuesButton, Drawer.Trace => w.CloseDiagnosticsButton,
            Drawer.Log => w.CloseLogButton, _ => throw new ArgumentException()
        };
        void Expect(Drawer left, Drawer right)
        {
            Idle(w);
            Require(w.LeftDockRail.IsVisible && w.RightDockRail.IsVisible && w.ContentLogSplitter.IsVisible,
                "Missing dock split.");
            foreach (var kind in Enum.GetValues<Drawer>().Where(DrawerPair.IsPanel))
            {
                var panel = Panel(kind);
                bool visible = kind == left || kind == right;
                Require(panel.IsVisible == visible, $"Visibility of {kind} for {left}+{right}.");
                if (visible)
                {
                    var close = CloseFor(kind);
                    var point = close.TranslatePoint(new Point(0, 0), panel);
                    Require(close.IsVisible && close.ActualWidth >= 18 && point.Y < 28 &&
                        point.X >= panel.ActualWidth - 60 && point.X + close.ActualWidth <= panel.ActualWidth + 1,
                        $"{kind} close misplaced at {point}, width {panel.ActualWidth}.");
                }
                if (visible) Require(Grid.GetColumn(panel) == (kind == left ? 0 : 2) && panel.ActualWidth >= 330,
                    $"Placement of {kind} for {left}+{right}.");
                Require(Selector.GetIsSelected(Rail(false, kind)) == (kind == left) &&
                        Selector.GetIsSelected(Rail(true, kind)) == (kind == right), "Rail selection drifted.");
            }
        }
        Point FromDock(double x) => w.DrawerBody.TranslatePoint(new Point(w.DrawerBody.ActualWidth * x, w.DrawerBody.ActualHeight / 2), w);
        void Drag(Button button, double x, bool cancel = false)
        {
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Require(button.IsMouseCaptured, "Dock handle did not capture.");
            w.UpdateDockDrag(FromDock(x));
            w.UpdateLayout();
            Require(w.DockOverlay.IsVisible, "No dock overlay while dragging.");
            if (cancel) Capture(w, "DragOverlay");
            if (cancel) w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            else w.FinishDockDrag(FromDock(x));
            Idle(w);
            Require(!button.IsMouseCaptured && !w.DockOverlay.IsVisible, "Drag left a capture or overlay.");
        }

        w.Width = 1500;
        w.Height = 900;
        Idle(w);
        Expect(Drawer.Assets, Drawer.Log);
        foreach (var kind in new[] { Drawer.Assets, Drawer.Issues, Drawer.Trace, Drawer.Log })
        {
            bool right = kind is Drawer.Trace or Drawer.Log;
            Choose(right, kind);
            var other = Enum.GetValues<Drawer>().Single(p => DrawerPair.IsPanel(p) && p != kind && Panel(p).IsVisible);
            Click(CloseFor(kind));
            Idle(w);
            Require(!w.LeftDockRail.IsVisible && Panel(other).IsVisible && !Panel(kind).IsVisible, "Close lost peer: " + kind);
            Click(w.SplitTab);
            Idle(w);
        }
        Choose(false, Drawer.Assets);
        Choose(true, Drawer.Log);
        Expect(Drawer.Assets, Drawer.Log);
        Console.WriteLine("PASS panel header close keeps peer");
        var fixture = new GraphEditorService();
        fixture.LoadFromModel(StarterGraph.CreateIndexedArray("范围自检"));
        void Run()
        {
            var execution = new GraphRuntimeExecutor { Journal = w.Journal }.Execute(
                fixture.BuildExecutionPlan(), Environment.CurrentDirectory, default);
            Require(execution.Success, "Local array fixture failed.");
            w.PumpJournal();
        }
        Run();
        w.ShowIssues([new GraphValidationIssue(GraphValidationSeverity.Warning, "校验提醒"),
            new GraphValidationIssue(GraphValidationSeverity.Error, "校验错误")], "运行前检查", false);
        Choose(true, Drawer.Trace);
        Expect(Drawer.Assets, Drawer.Trace);
        Click(w.DemoShelfButton);
        Idle(w);
        Require(w.LibraryShelf.IsVisible, "Example shelf was lost.");
        Capture(w, "LessonsTrace");
        Choose(false, Drawer.Issues);
        Expect(Drawer.Issues, Drawer.Trace);
        Require(w.IssueList.Items.Count == 2 && w.DiagnosticsList.Items.Count > 0, "Missing issue or trace rows.");
        w.IssueOnlyErrors.IsChecked = true;
        w.DiagnosticSearch.Text = "打印";
        Idle(w);
        int rows = w.DiagnosticsList.Items.Count;
        Require(w.IssueList.Items.Count == 1 && rows > 0, "Independent filters failed.");
        Run();
        Expect(Drawer.Issues, Drawer.Trace);
        Require(w.DiagnosticsList.Items.Count == rows && w.IssueList.Items.Count == 1, "Run reset independent filters.");
        Click(w.SwapDrawerButton);
        Expect(Drawer.Trace, Drawer.Issues);
        Require(w.DiagnosticSearch.Text == "打印" && w.IssueOnlyErrors.IsChecked == true, "Swap reset filters.");
        Capture(w, "TraceIssues");
        Choose(true, Drawer.Trace);
        Expect(Drawer.Issues, Drawer.Trace);
        w.DiagnosticSearch.Clear();
        w.IssueOnlyErrors.IsChecked = false;
        if (capture)
        {
            Drag(w.LogTab, .8, true);
            Expect(Drawer.Issues, Drawer.Trace);
            Drag(w.LogTab, .8);
            Expect(Drawer.Issues, Drawer.Log);
            Drag(w.TraceTab, .15);
        }
        else
        {
            Choose(true, Drawer.Log);
            Choose(false, Drawer.Trace);
        }
        Expect(Drawer.Trace, Drawer.Log);
        w.ShowIssues([], "检查通过", false);
        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Capture(w, "Side" + theme);
        }
        Click(w.AssetPageTab);
        Idle(w);
        Require(w.AssetsMaximized && !w.LeftDockRail.IsVisible, "Asset overlay leaked rails.");
        Click(w.RestoreAssetPage);
        Expect(Drawer.Trace, Drawer.Log);
        if (capture)
        {
            Drag(w.LogTab, .5);
            Require(!w.LeftDockRail.IsVisible && w.LogPanel.IsVisible && !w.DiagnosticsPanel.IsVisible, "Center merge failed.");
            Drag(w.IssuesTab, .2);
        }
        else Choose(false, Drawer.Issues);
        Expect(Drawer.Issues, Drawer.Log);
        w.ShowIssues([new GraphValidationIssue(GraphValidationSeverity.Warning, "校验提醒"),
            new GraphValidationIssue(GraphValidationSeverity.Error, "校验错误")], "运行前检查", false);
        w.Width = 840;
        w.Height = 540;
        var kinds = Enum.GetValues<Drawer>().Where(DrawerPair.IsPanel).ToArray();
        foreach (var left in kinds)
        foreach (var right in kinds.Where(r => r != left))
        {
            Choose(false, left);
            Choose(true, right);
            Expect(left, right);
        }
        Choose(false, Drawer.Trace);
        Choose(true, Drawer.Issues);
        Expect(Drawer.Trace, Drawer.Issues);
        Capture(w, "SmallTraceIssues");
        Click(w.TraceDetailToggle);
        Click(w.IssueDetailToggle);
        Idle(w);
        Require(w.DiagnosticDetailPanel.IsVisible && w.IssueDetailPanel.IsVisible, "Details unavailable in compact split.");
        Click(w.TraceDetailToggle);
        Click(w.IssueDetailToggle);
        Idle(w);
        Require(w.DiagnosticsList.IsVisible && w.IssueList.IsVisible, "List return failed.");
        // The layout save is intentionally deferred by 500 ms. Read it back via
        // the normal service, using this process's isolated release-test root.
        var settings = new AppSettingsService();
        var until = DateTime.UtcNow.AddSeconds(4);
        AppSettings saved;
        do
        {
            Thread.Sleep(75);
            Idle(w);
            saved = settings.Load();
        } while ((saved.PinnedDrawer != Drawer.Split || saved.SplitPanels != new DrawerPair(Drawer.Trace, Drawer.Issues))
                 && DateTime.UtcNow < until);
        Require(saved.PinnedDrawer == Drawer.Split && saved.SplitPanels == new DrawerPair(Drawer.Trace, Drawer.Issues),
            "Saved pair lost its slot order or pin.");
        Click(w.FocusButton);
        Idle(w);
        Require(!w.DrawerBody.IsVisible, "Focus did not hide the pair.");
        Click(w.RestoreFocusButton);
        Expect(Drawer.Trace, Drawer.Issues);
        Click(w.PinDrawerButton);
        Click(w.SplitTab);
        Idle(w);
        if (w.DiagnosticsPanel.IsVisible) Click(w.TraceTab);
        else Click(w.IssuesTab);
        Idle(w);
        Require(!w.DrawerBody.IsVisible, "Expected closed drawer for first-drag test.");
        if (!capture)
        {
            Console.WriteLine("PASS all 12 panel orders, independent issues/trace, filters, swap, asset overlay, 840x540, focus and pin restore");
            return;
        }
        Drag(w.LogTab, .75, true);
        Require(!w.DrawerBody.IsVisible, "Cancelled drag opened a closed drawer.");
        Drag(w.LogTab, .75);
        Expect(Drawer.Trace, Drawer.Log);
        Console.WriteLine("PASS persisted pinned pair, focus restore and drag from collapsed state");
        Console.WriteLine("PASS all 12 panel orders, independent issues/trace, filters, swap, drag, Esc, merge, asset overlay, 840x540");
    }
}
