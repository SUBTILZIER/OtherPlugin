using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckBlueprints(MainWindow w)
    {
        bool LogShows(string text) => Visuals<RichTextBox>(w).Any(log => log.IsVisible &&
            new System.Windows.Documents.TextRange(log.Document.ContentStart, log.Document.ContentEnd).Text.Contains(text));
        w.WindowState = WindowState.Normal;
        // Exercise a runner-sized window even on a large development desktop.
        foreach (var (theme, width, height) in new[]
        {
            (AppThemeMode.Light, 1840, 1030), (AppThemeMode.Dark, 1000, 696)
        })
        {
            w.Width = width;
            w.Height = height;
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            w.OpenLesson(Lessons.All.Single(l => l.Number == 26), false);
            Idle(w);
            var session = w.EditorSessions.Single(s => s.IsActive);
            var surface = session.Surface!;
            var context = session.SurfaceContext!;
            var commands = context.CommandService;
            surface.SetPanel(true, true);
            var logic = (NumberNodeViewModel)session.Nodes.Single(n => n.NodeKind == NodeKind.IntegerGreater);
            context.SelectNode(logic);
            context.FitGraphToView();
            Idle(w);
            // Fit can deliberately hide pin values on small displays. Verify
            // the data independently, then edit in the detailed view.
            var aPin = logic.FindPin("a")!;
            var bPin = logic.FindPin("b")!;
            Require(aPin.HasConnection && !aPin.ShowsLiteral && !bPin.HasConnection && bPin.ShowsLiteral && bPin.LiteralText == "500",
                "Input defaults do not track connections");
            var card = Visuals<Border>(surface.GraphViewport).Single(b => b.Name == "NodeCard" && b.DataContext == logic);
            var chip = Visuals<Border>(card).Single(b => b.Name == "DefaultValueChip" && b.DataContext == bPin);
            if (surface.CompactGraph)
            {
                Require(!chip.IsVisible, "Compact graph should hide inline literals");
                context.CanvasPanZoomController.ResetZoom();
                surface.RevealNode(logic);
                Idle(w);
            }
            var glyph = Visuals<TextBlock>(card).Single(t => t.Name == "ExpressionGlyph");
            Require(glyph.IsVisible && glyph.Text == ">" && Math.Abs(card.ActualHeight - logic.Height) < 1, "Wrong operator card");
            Require(!surface.CompactGraph && chip.IsVisible && bPin.LiteralText == "500",
                $"Missing threshold editor at {w.ActualWidth}x{w.ActualHeight}, zoom={context.CanvasPanZoomController.ZoomLevel:P0}");
            Capture(w, "Threshold" + theme);
            surface.ShowQuickEdit(logic, chip, "500", "b");
            surface.QuickValueBox.Text = "500.5";
            Require(!surface.FinishPendingInput(), "Integer accepted a decimal");
            surface.QuickValueBox.Text = "499";
            Require(surface.FinishPendingInput() && logic.Default("b") == 499, "Failed commit");
            Require(commands.Undo(), "Undo comparison edit");
            Idle(w);
            Require(session.Nodes.OfType<NumberNodeViewModel>().Single(n => n.NodeKind == NodeKind.IntegerGreater).Default("b") == 500, "Undo lost threshold");

            var delay = session.Nodes.Single(n => n.NodeKind == NodeKind.Delay);
            var ms = delay.FindPin("duration_ms")!;
            var timer = Stopwatch.StartNew();
            context.PinConnectionController.OpenPaletteFromPin(ms, new Point(224, 54));
            Idle(w);
            timer.Stop();
            Require(surface.NodePalette.IsVisible && surface.PaletteMatchOnly.IsChecked == true, "Missing connection picker");
            Button[] Suggestions() => Visuals<Button>(surface.NodePaletteContent).Where(b => b.Tag is NodeKind && b.IsVisible).ToArray();
            Require((NodeKind)Suggestions()[0].Tag == NodeKind.IntegerGreater, "First result should be an integer test");
            Capture(w, "Recommendations" + theme);
            Require(Suggestions().Length is >= 12 and < 60, "The entire catalog was laid out instead of a viewport");
            int firstCount = Suggestions().Length;
            surface.PaletteScroll.ScrollToEnd();
            Idle(w);
            Require(Suggestions().Length > firstCount, "Scrolling to the end didn't materialize the last page");
            surface.PaletteScroll.ScrollToTop();
            Idle(w);
            Require(surface.SampleMany.Visibility == Visibility.Collapsed && surface.SampleOne.Visibility == Visibility.Collapsed,
                "A delay output requires a real run, not 64 data samples");
            foreach (var (query, kind) in new[] {(">",NodeKind.IntegerGreater),("大于等于",NodeKind.IntegerGreaterEqual),
                ("<",NodeKind.IntegerLess),("=",NodeKind.IntegerEqual),("整数转浮点",NodeKind.IntegerToFloat),(">",NodeKind.IntegerGreater)})
            {
                surface.NodePaletteSearchBox.Text = query;
                context.NodePaletteController.Filter(query);
                Idle(w);
                Require((NodeKind)Suggestions().First().Tag == kind, "Wrong first result for " + query);
            }
            int nodes = session.Nodes.Count;
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            context.HandleNodePaletteKeyDown(key);
            Idle(w);
            var created = (NumberNodeViewModel)session.Nodes.Last(n => n.NodeKind == NodeKind.IntegerGreater);
            Require(key.Handled && !surface.NodePalette.IsVisible && session.Nodes.Count == nodes + 1 &&
                created.FindPin("a")!.HasConnection && created.FindPin("b")!.ShowsLiteral, "Drag > Enter did not create a wired comparison");
            Require(commands.Undo() && session.Nodes.Count == nodes, "Create and wire should undo together");
            Idle(w);
            var condition = session.Nodes.Single(n => n.NodeKind == NodeKind.If).FindPin("condition")!;
            context.PinConnectionController.OpenPaletteFromPin(condition, new Point(200, 34));
            context.NodePaletteController.Filter("小于");
            Idle(w);
            Click(Suggestions().First());
            Idle(w);
            Require(session.Nodes.Single(n => n.NodeKind == NodeKind.IntegerLess).FindPin("value")!.HasConnection, "Reverse creation failed");
            Require(commands.Undo(), "Reverse creation history lost");
            Idle(w);

            // Run only the shipped, log-only fixtures via the routed F5 command.
            w.Journal.Clear();
            RouteKey(w, Key.F5);
            Until(w, () => !w.IsExecuting && w.Journal.Snapshot().Length > 0, "Threshold lesson did not finish");
            var trace = w.Journal.Snapshot();
            var tested = session.Nodes.Single(n => n.NodeKind == NodeKind.IntegerGreater);
            Require(trace.Count(s => s.Values?.Comparisons?.ContainsKey(tested.Id) == true) == 5,
                "Expected one comparison per loop iteration");
            Require(trace.Where(s => s.Message.StartsWith("已输出：")).Select(s => s.Message)
                .SequenceEqual(new[] { "已输出：794", "已输出：结束循环" }), "Wrong threshold output");
            Until(w, () => tested.ExecutionLabel.Contains("384 > 500"), "Comparison sample did not reach the canvas");
            context.SelectNode(tested);
            Idle(w);
            Require(tested.FindPin("value")!.RuntimeValue == "False" && tested.FindPin("a")!.RuntimeValue == "384" &&
                surface.SampleValue.Text.Contains("384 > 500"), "Lost typed comparison details");
            Until(w, () => LogShows("794") && LogShows("结束循环"), "The log did not render the filtered duration");
            Capture(w, "ThresholdRun" + theme);

            w.OpenLesson(Lessons.All.Single(l => l.Number == 28), false);
            Idle(w);
            var convert = w.EditorSessions.Single(s => s.IsActive);
            var converter = convert.Nodes.Single(n => n.NodeKind == NodeKind.IntegerToFloat);
            convert.SurfaceContext!.SelectNode(converter);
            Idle(w);
            w.Journal.Clear();
            RouteKey(w, Key.F5);
            Until(w, () => !w.IsExecuting && w.Journal.Snapshot().Any(s => s.Message.Contains("整数 497 · 浮点 497.0 · 两位 497.00")),
                "Float formatting or command target regressed");
            Until(w, () => converter.ExecutionLabel.Contains("497.0"), "Float display omitted decimal");
            Until(w, () => LogShows("整数 497 · 浮点 497.0 · 两位 497.00"), "Formatted log did not reach the visible output pane");
            Capture(w, "FloatResult" + theme);

            w.OpenLesson(Lessons.All.Single(l => l.Number == 30), false);
            Idle(w);
            var active = w.EditorSessions.Single(s => s.IsActive);
            var current = active.SurfaceContext!;
            var sw = (FlowNodeViewModel)active.Nodes.Single(n => n.NodeKind == NodeKind.SwitchInteger);
            current.SelectNode(sw);
            Idle(w);
            var fields = current.InspectorController.StructuredInspector;
            Require(fields.Find("selection") is { IsEnabled: false } && fields.Find("case_1") is { IsEnabled: true }, "Switch properties");
            var button = Visuals<Button>(active.Surface!.GraphViewport).Single(b => b.Name == "AddPin" && b.DataContext == sw);
            Click(button);
            Idle(w);
            Require(sw.Paths == 3 && sw.FindPin("exec_path_2") != null && fields.Find("case_2") != null, "New pin has no editor");
            fields.Find("case_2")!.Value = "42";
            Idle(w);
            Require(sw.FindPin("exec_path_2")!.Label == "42", "Pin label failed to refresh");
            Capture(w, "Switch" + theme);
            Require(current.CommandService.Undo(), "Switch field undo");
            Require(current.CommandService.Undo(), "Switch add pin undo");
            Idle(w);
            Require(((FlowNodeViewModel)active.Nodes.Single(n => n.NodeKind == NodeKind.SwitchInteger)).Paths == 2, "Pin count did not restore");

            w.OpenLesson(Lessons.All.Single(l => l.Number == 34), false);
            Idle(w);
            active = w.EditorSessions.Single(s => s.IsActive);
            var tool = (ValueToolNodeViewModel)active.Nodes.Single(n => n.NodeKind == NodeKind.ColorNearlyEqual);
            active.SurfaceContext!.SelectNode(tool);
            Idle(w);
            var view = active.Surface!;
            Require(view.ColorLocked(tool.FindPin("a")!) && !view.ColorLocked(tool.FindPin("b")!), "Linked color should be read only");
            Require(Visuals<ColorField>(view).Count(f => f.IsVisible && f.Pin == tool.FindPin("b")) >= 2, "Color picker missing on canvas or in inspector");
            Require(view.CommitColor(tool.FindPin("b")!, Color.FromRgb(10, 20, 30)) && tool.Default("b") == "#0A141E", "Color edit failed");
            Require(active.SurfaceContext.CommandService.Undo(), "Color undo failed");
            Idle(w);
            Capture(w, "ColorCompare" + theme);
            CheckBlueprintBridges(w, theme);
            var help = new HelpCenter(w)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -24000,
                Top = -24000,
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = 0
            };
            help.Show();
            Idle(help);
            help.ReadLesson(Lessons.All.Single(l => l.Number == 26));
            Idle(help);
            Require(Visuals<TextBlock>(help).Any(t => t.IsVisible && t.Text.Contains("只有 794")), "Missing example output in help");
            Capture(help, "ThresholdGuide" + theme);
            help.ReadNode(NodeKind.IntegerGreater);
            Idle(help);
            help.ReadChapter(Handbook.Chapters.Last());
            Idle(help);
            help.Close();
            Idle(w);
            Console.WriteLine($"PASS {theme}: compact card, filters, Enter, reverse, inline, undo, dynamic Switch, linked colors. Open incl. layout: {timer.ElapsedMilliseconds}ms");
        }
        Require(w.ContentBrowserItems.Count == 0, "Practice modified personal assets");
    }

    private static void CheckBlueprintBridges(MainWindow w, AppThemeMode theme)
    {
        w.OpenLesson(Lessons.All.Single(l => l.Number == 35), false);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        var ctx = session.SurfaceContext!;
        var view = session.Surface!;
        NodeBaseViewModel Add(NodeKind kind)
        {
            w.AddFromHandbook(kind);
            Idle(w);
            return session.Nodes.Last(n => n.NodeKind == kind);
        }
        var image = (FindImageNodeViewModel)Add(NodeKind.FindImage);
        var box = session.Nodes.Single(n => n.NodeKind == NodeKind.MakeRect);
        ctx.SelectNode(box);
        Idle(w);
        Require(view.ParameterPickButton.IsVisible && view.ParameterPickButton.IsEnabled, "No rectangle pick action");
        var wires = ctx.PinConnectionController;
        void Connect(PinViewModel from, PinViewModel to)
        {
            wires.Begin(from, new Point(20, 20));
            Require(to.CanLink == true && wires.Complete(to), "Couldn't connect a compatible pin");
            ctx.SelectNode(to.Owner);
            Idle(w);
        }
        Connect(box.FindPin("value")!, image.FindPin(WaitInputs.Region)!);
        Require(view.RegionLink.IsVisible && !view.RegionOptions.IsVisible && view.RegionSourceText.Text.Contains("创建矩形"),
            "Linked image region does not reflect its source");
        Capture(w, "Region" + theme);
        Click(Visuals<Button>(view.RegionLink).First());
        Idle(w);
        Require(!image.FindPin(WaitInputs.Region)!.HasConnection && view.RegionOptions.IsVisible, "Region detach failed");
        var n = Add(NodeKind.IntegerConstant);
        var target = Add(NodeKind.MathAdd);
        int count = session.Nodes.Count;
        Connect(n.FindPin("value")!, target.FindPin("a")!);
        Require(session.Nodes.Count == count + 1 && session.Nodes.Last().NodeKind == NodeKind.IntegerToFloat,
            "No widening cast in the actual drag path");
        Require(ctx.CommandService.Undo() && session.Nodes.Count == count, "Cast should undo with both wires");
        Idle(w);
        var text = Add(NodeKind.TextLiteral);
        var ask = Add(NodeKind.IntegerGreater);
        var menu = wires.TextConversionMenu(text.FindPin("value")!, ask.FindPin("a")!);
        var parse = menu.Items.OfType<MenuItem>().First();
        Require(Equals(parse.Tag, NodeKind.TextToInt), "Text parser menu offered the wrong conversion");
        parse.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Idle(w);
        Require(ask.FindPin("a")!.HasConnection && session.Nodes.Last().NodeKind == NodeKind.TextToInt, "Text parser not inserted");
        Require(ctx.CommandService.Undo(), "Parser undo");
        Idle(w);
    }
}
