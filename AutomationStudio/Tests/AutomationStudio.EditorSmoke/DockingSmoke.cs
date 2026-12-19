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
        static Drawer Group(Drawer panel) => panel == Drawer.Issues ? Drawer.Log : panel;
        T Part<T>(bool right, string name) where T : class => w.DockPart<T>(right, name);
        FrameworkElement Panel(bool right, Drawer kind) => Part<FrameworkElement>(right, kind switch
        {
            Drawer.Assets => "AssetsPanel", Drawer.Log => "LogPanel", Drawer.Issues => "IssuesPanel",
            Drawer.Trace => "DiagnosticsPanel", _ => throw new ArgumentException()
        });
        Button Rail(bool right, Drawer panel) =>
            Visuals<Button>(right ? w.RightDockRail : w.LeftDockRail).Single(b => Equals(b.Tag, Group(panel)));
        void Choose(bool right, Drawer panel)
        {
            Click(Rail(right, panel));
            Idle(w);
            if (Group(panel) == Drawer.Log && !Panel(right, panel).IsVisible)
            {
                Click(Part<Button>(right, panel == Drawer.Log ? "OutputLog" : "OutputIssues"));
                Idle(w);
            }
        }
        Button CloseFor(bool right, Drawer panel) => Part<Button>(right, panel switch
        {
            Drawer.Assets => Part<DockPanel>(right, "LibraryShelf").IsVisible ? "CloseShelf" : "CloseAssetsButton",
            Drawer.Issues => "CloseIssuesButton", Drawer.Trace => "CloseDiagnosticsButton",
            Drawer.Log => "CloseLogButton", _ => throw new ArgumentException()
        });
        void Expect(Drawer left, Drawer right)
        {
            Idle(w);
            Require(w.LeftDockRail.IsVisible && w.RightDockRail.IsVisible && w.ContentLogSplitter.IsVisible,
                "Missing dock split.");
            foreach (bool side in new[] { false, true })
            foreach (var kind in Enum.GetValues<Drawer>().Where(DrawerPair.IsPanel))
            {
                var panel = Panel(side, kind);
                var wanted = side ? right : left;
                Require(panel.IsVisible == (kind == wanted), $"Visibility of {kind}, right={side} for {left}+{right}.");
                Require(Selector.GetIsSelected(Rail(side, kind)) == (Group(kind) == Group(wanted)), "Rail selection drifted.");
                if (kind != wanted) continue;
                var close = CloseFor(side, kind);
                var host = Group(kind) == Drawer.Log ? Part<FrameworkElement>(side, "OutputPanel") : panel;
                var point = close.TranslatePoint(new Point(0, 0), host);
                Require(close.IsVisible && close.ActualWidth >= 18 && point.Y >= 0 && point.Y < 28 &&
                    point.X >= host.ActualWidth - 60 && point.X + close.ActualWidth <= host.ActualWidth + 1,
                    $"{kind} close misplaced at {point}, width {host.ActualWidth}.");
                Require(panel.ActualWidth >= 330 && (panel.TranslatePoint(new Point(), w.DrawerBody).X > 100) == side,
                    $"Placement of {kind} for {left}+{right}.");
            }
        }
        Point FromDock(double x) => w.DrawerBody.TranslatePoint(new Point(w.DrawerBody.ActualWidth * x, w.DrawerBody.ActualHeight / 2), w);
        void Drag(Button button, double x, bool cancel = false)
        {
            PreparePointerSource(button);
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
            var peer = Enum.GetValues<Drawer>().Single(p => DrawerPair.IsPanel(p) && Panel(!right, p).IsVisible);
            var kept = Panel(!right, peer);
            var closed = Panel(right, kind);
            Click(CloseFor(right, kind));
            Idle(w);
            Require(!w.LeftDockRail.IsVisible && kept.IsVisible && !closed.IsVisible, "Close lost peer: " + kind);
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
        Expect(Drawer.Trace, Drawer.Trace);
        var firstSearch = Part<TextBox>(false, "DiagnosticSearch");
        var secondSearch = Part<TextBox>(true, "DiagnosticSearch");
        Require(firstSearch.Text == "打印" && secondSearch.Text.Length == 0, "Trace search leaked");
        secondSearch.Text = "运行";
        Part<ComboBox>(false, "TraceRunPicker").SelectedIndex = 1;
        Idle(w);
        Require(firstSearch.Text == "打印" && Part<ComboBox>(true, "TraceRunPicker").SelectedIndex == 0,
            "Trace filters or batches are coupled");
        Capture(w, "DualTrace");
        secondSearch.Clear();
        Choose(false, Drawer.Issues);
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
            Drag(w.TraceTab, .2);
            Choose(false, Drawer.Issues);
        }
        else Choose(false, Drawer.Issues);
        Expect(Drawer.Issues, Drawer.Log);
        w.ShowIssues([new GraphValidationIssue(GraphValidationSeverity.Warning, "校验提醒"),
            new GraphValidationIssue(GraphValidationSeverity.Error, "校验错误")], "运行前检查", false);
        w.Width = 840;
        w.Height = 540;
        var kinds = Enum.GetValues<Drawer>().Where(DrawerPair.IsPanel).ToArray();
        foreach (var left in kinds)
        foreach (var right in kinds)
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
        if (w.DiagnosticsPanel.IsVisible) Click(w.CloseDiagnosticsButton);
        else Click(w.CloseIssuesButton);
        Idle(w);
        Require(!w.DrawerBody.IsVisible, "Expected closed drawer for first-drag test.");
        if (!capture)
        {
            Console.WriteLine("PASS all 16 view combinations, independent issues/trace, filters, swap, asset overlay, 840x540, focus and pin restore");
            return;
        }
        Drag(w.LogTab, .75, true);
        Require(!w.DrawerBody.IsVisible, "Cancelled drag opened a closed drawer.");
        Drag(w.LogTab, .75);
        Expect(Drawer.Trace, Drawer.Log);
        Console.WriteLine("PASS persisted pinned pair, focus restore and drag from collapsed state");
        Console.WriteLine("PASS all 16 view combinations, independent issues/trace, filters, swap, drag, Esc, merge, asset overlay, 840x540");
    }
}
