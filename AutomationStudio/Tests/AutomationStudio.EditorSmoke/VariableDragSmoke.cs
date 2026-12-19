using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckVariableDrag(MainWindow window)
    {
        if (window.CloseIssuesButton.IsVisible) Click(window.CloseIssuesButton);
        Idle(window);
        var session = window.EditorSessions.Single(s => s.IsActive);
        var view = session.Surface!;
        var context = session.SurfaceContext!;
        var graph = session.EditorService;
        var viewport = view.GraphViewport;
        var pan = context.CanvasPanZoomController;
        var binding = new VariableBinding("找图中心点", VariableScope.Local, PinKind.Vector2D, "120,240");
        graph.Variables.Add(binding);
        view.SetPanel(true, false);
        Idle(window);
        view.SetPanel(true, true);
        Idle(window);

        void Start()
        {
            var handle = Visuals<Border>(view.VariableList).First(b => b.Name == "VariableHandle" &&
                System.Windows.Automation.AutomationProperties.GetName(b) == binding.Name);
            handle.BringIntoView();
            window.UpdateLayout();
            PreparePointerSource(handle);
            handle.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Require(handle.IsMouseCaptured, "Variable row did not capture on left down.");
        }
        void KeyInput(Key key, bool press)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
            {
                RoutedEvent = press ? Keyboard.PreviewKeyDownEvent : Keyboard.PreviewKeyUpEvent,
                Source = viewport
            };
            InputManager.Current.ProcessInput(args);
            window.UpdateLayout();
        }
        void CheckCard(VariableNodeViewModel node, bool write, Point point, bool preview)
        {
            window.UpdateLayout();
            Require(node.IsWrite == write && node.Binding == binding, "Wrong variable, mode, scope, or default.");
            var card = Visuals<Border>(preview ? view.VariableGhost : view.GraphNodeItems)
                .Single(b => b.Name == "NodeCard" && ReferenceEquals(b.DataContext, node));
            var center = card.TranslatePoint(new Point(card.ActualWidth / 2, card.ActualHeight / 2), viewport);
            Require((center - point).Length < .01 && card.ActualWidth == node.Width && card.ActualHeight == node.Height,
                $"{node.NodeKind} preview={preview} center {center}, wanted {point}, size={card.RenderSize}, zoom={pan.ZoomLevel}");
            var pins = Visuals<System.Windows.Shapes.Path>(card).Where(p => p.DataContext is PinViewModel).ToArray();
            Require(pins.Length == (write ? 4 : 1), $"Wrong visible pin count: {pins.Length}");
            foreach (var glyph in pins)
            {
                var pin = (PinViewModel)glyph.DataContext;
                var measured = glyph.TranslatePoint(new Point(glyph.ActualWidth / 2, glyph.ActualHeight / 2), card);
                Require((measured - node.GetPinAnchor(pin)).Length < .6, $"Pin {pin.Name} not centered: {measured} vs {node.GetPinAnchor(pin)}");
            }
            Require(Visuals<TextBlock>(card).Any(t => t.IsVisible && t.Text == binding.Name), "Missing variable label.");
            Require(Visuals<TextBlock>(card).Any(t => t.IsVisible && t.Text == (write ? "SET" : "GET")), "Wrong variable badge.");
        }
        void Preview(bool write, Point point)
        {
            Require(view.VariableGhost.IsVisible && !view.VariableGhost.IsHitTestVisible, "Missing or interactive preview.");
            CheckCard((VariableNodeViewModel)view.VariableGhostCard.Content, write, point, true);
        }

        Point EmptyPoint(VariableNodeViewModel get)
        {
            // At 250% a GET is 500 DIP wide. Both old percentage-based
            // drop points can land on it when the runner has a small desktop.
            var card = Visuals<Border>(view.GraphNodeItems)
                .Single(b => b.Name == "NodeCard" && ReferenceEquals(b.DataContext, get));
            var occupied = card.TransformToVisual(viewport).TransformBounds(new Rect(card.RenderSize));
            occupied.Inflate(12, 12);
            double w = viewport.ActualWidth, h = viewport.ActualHeight;
            foreach (var (x, y) in new[] { (.70, .45), (.92, .45), (.72, .86), (.72, .10) })
            {
                var point = new Point(w * x, h * y);
                if (!occupied.Contains(point)) return point;
            }
            throw new InvalidOperationException($"No free SET point in {w}x{h}; GET bounds {occupied}.");
        }

        int original = graph.Nodes.Count;
        double width = window.Width, height = window.Height;
        foreach (var (theme, delta, testWidth, testHeight) in new[]
        {
            (AppThemeMode.Dark, 0, width, height), (AppThemeMode.Light, 0, width, height),
            (AppThemeMode.Light, -480, width, height), (AppThemeMode.Dark, 240, width, height),
            (AppThemeMode.Dark, -1080, width, height), (AppThemeMode.Dark, 1440, width, height),
            (AppThemeMode.Dark, 1440, 1000d, 720d), (AppThemeMode.Light, 1440, 840d, 540d),
            (AppThemeMode.Light, -2640, width, height)
        })
        {
            window.Width = testWidth;
            window.Height = testHeight;
            Idle(window);
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            pan.ResetView();
            if (delta != 0) pan.Zoom(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta));
            view.GraphPanTransform.X = -6000.125;
            view.GraphPanTransform.Y = -3000.25;
            Idle(window);
            Point left = new(viewport.ActualWidth * .28, viewport.ActualHeight * .45);
            Start();
            view.UpdateVariableDrag(left, ModifierKeys.Control);
            Preview(false, left);
            KeyInput(Key.LeftAlt, true);
            Preview(true, left);
            KeyInput(Key.LeftAlt, false);
            Preview(false, left);
            Require(graph.Nodes.Count == original, "A preview mutated the graph.");
            view.FinishVariableDrag(left, ModifierKeys.None);
            Idle(window);
            var get = graph.Nodes.OfType<VariableNodeViewModel>().Last(n => !n.IsWrite);
            CheckCard(get, false, left, false);
            var right = EmptyPoint(get);
            Start();
            view.UpdateVariableDrag(right, ModifierKeys.Alt);
            Preview(true, right);
            if (delta == 0) Capture(window, "VariablePreview" + theme);
            view.FinishVariableDrag(right, ModifierKeys.Alt);
            Idle(window);
            Require(graph.Nodes.Count == original + 2,
                $"SET not added: viewport={viewport.RenderSize} zoom={pan.ZoomLevel} point={right}");
            var set = graph.Nodes.OfType<VariableNodeViewModel>().Last(n => n.IsWrite);
            CheckCard(set, true, right, false);
            Require(!view.VariableGhost.IsVisible && graph.Nodes.Count == original + 2, "Drop was duplicated.");
            graph.CreateConnection(get.FindPin("value")!, set.FindPin("input")!);
            Idle(window);
            Require(set.FindPin("input")!.HasConnection, "Missing SET wire.");
            if (delta == 0)
            {
                context.SelectNode(null);
                Idle(window);
                Capture(window, "Variables" + theme);
                set.Breakpoint = true;
                set.Disabled = true;
                window.UpdateLayout();
                Require(Visuals<Border>(view.GraphNodeItems).Any(b => b.Name == "DisabledTag" && b.DataContext == set && b.IsVisible),
                    "SET lost the disabled label.");
                set.Disabled = set.Breakpoint = false;
            }
            Start();
            view.UpdateVariableDrag(left, ModifierKeys.None);
            view.FinishVariableDrag(left, ModifierKeys.None);
            Start();
            view.UpdateVariableDrag(right, ModifierKeys.Alt);
            KeyInput(Key.Escape, true);
            Require(!view.VariableGhost.IsVisible && graph.Nodes.Count == original + 2, "Occupied drop / Esc added a node.");
            Start();
            view.UpdateVariableDrag(new Point(-10, 12), ModifierKeys.Alt);
            view.FinishVariableDrag(new Point(-10, 12), ModifierKeys.Alt);
            Start();
            view.UpdateVariableDrag(left, ModifierKeys.None);
            Mouse.Captured?.ReleaseMouseCapture();
            Require(!view.VariableGhost.IsVisible && graph.Nodes.Count == original + 2, "Capture loss or outside drop mutated the graph.");
            Require(context.CommandService.Undo() && graph.Nodes.Count == original + 1, "SET undo failed.");
            Require(context.CommandService.Redo() && graph.Nodes.Count == original + 2, "SET redo failed.");
            Require(context.CommandService.Undo() && context.CommandService.Undo() && graph.Nodes.Count == original, "GET undo failed.");
            Idle(window);
            Console.WriteLine($"PASS {theme}: center and pins at {pan.ZoomLevel:P0}, Ctrl=GET, live Alt, SET, connection, Esc, occupied drop, undo/redo; window {testWidth}x{testHeight}");
        }
        Start();
        view.UpdateVariableDrag(new Point(130, 125), ModifierKeys.Alt);
        view.IsExecutionFrozen = true;
        Require(!view.VariableGhost.IsVisible && Mouse.Captured is null && graph.Nodes.Count == original, "Freeze left an active gesture.");
        view.IsExecutionFrozen = false;
        pan.ResetView();
    }
}
