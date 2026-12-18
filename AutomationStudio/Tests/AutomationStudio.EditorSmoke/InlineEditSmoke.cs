using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckInputGuards(MainWindow w)
    {
        w.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        var surface = session.Surface!;
        var ctx = session.SurfaceContext!;
        surface.SetPanel(true, true);
        NodeBaseViewModel Add(NodeKind kind)
        {
            w.AddFromHandbook(kind);
            Idle(w);
            var node = session.Nodes.Last(n => n.NodeKind == kind);
            ctx.SelectNode(node);
            Idle(w);
            return node;
        }
        NumericUpDown Number(string key) => Visuals<NumericUpDown>(surface.InspectorPanel).Single(n =>
            n.IsVisible && n.DataContext is InspectorFieldViewModel f && f.Key == key);
        void Edit(NodeBaseViewModel node, string text, string? arg = null)
        {
            var target = Visuals<TextBlock>(surface.GraphViewport)
                .FirstOrDefault(s => s.Name == "NodeSummary" && ReferenceEquals(s.DataContext, node));
            surface.ShowQuickEdit(node, (FrameworkElement?)target ?? surface.GraphViewport, "", arg);
            Idle(w);
            surface.QuickValueBox.Text = text;
            Idle(w);
        }
        void VerifyBlocked(string value)
        {
            Require(surface.IsQuickEditing && surface.QuickValueBox.Text == value &&
                surface.QuickError.IsVisible && surface.QuickErrorText.Text.Contains("Esc") && !w.IsExecuting,
                "Invalid edit disappeared or started a script: " + value + " / " + w.StatusTextBlock.Text);
        }
        var repo = new GraphLibraryService();
        var delay = (DelayNodeViewModel)Add(NodeKind.Delay);
        var original = delay.DelayMs;
        Click(w.SaveButton);
        Idle(w);
        var saved = File.ReadAllBytes(repo.LibraryPath);
        w.Journal.Clear();
        foreach (var theme in new[] {AppThemeMode.Dark, AppThemeMode.Light})
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Edit(delay, "-100");
            var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            w.SaveButton.RaiseEvent(mouse);
            Idle(w);
            Require(mouse.Handled, "Outside mouse did not check invalid input");
            VerifyBlocked("-100");
            Capture(w, "InvalidDelay" + theme);
            foreach (var button in new[]{w.SaveButton, w.CompileGraphButton, w.RunGraphButton})
            {
                Click(button);
                Idle(w);
                VerifyBlocked("-100");
            }
            foreach (var key in new[]{Key.F5,Key.F7,Key.F10})
            {
                RouteKey(w,key);
                VerifyBlocked("-100");
            }
            Require(File.ReadAllBytes(repo.LibraryPath).SequenceEqual(saved) && w.Journal.Snapshot().Length == 0 &&
                delay.DelayMs == original, "An invalid entry changed saved data or executed.");
            RouteKey(w, Key.Escape);
            Require(!surface.IsQuickEditing && !surface.QuickError.IsVisible && delay.DelayMs == original, "Esc altered delay");
        }

        Edit(delay, "bad");
        Click(w.SaveButton);
        VerifyBlocked("bad");
        surface.QuickValueBox.Text = "2501";
        Click(w.SaveButton);
        Idle(w);
        Require(!surface.HasPendingInput && delay.DelayMs == 2501, "Correction not committed.");
        Require(ctx.CommandService.Undo(), "Missing undo");
        Idle(w);
        delay = session.Nodes.OfType<DelayNodeViewModel>().Single();
        Require(delay.DelayMs == original, "Undo did not restore the original delay.");
        ctx.SelectNode(delay);
        Idle(w);
        var ms = Number("delay_ms");
        ms.Input.Text = "-50";
        Idle(w);
        Require(surface.HasPendingInput && !ms.IsValid, "Inspector did not retain the invalid value");
        Click(w.RunGraphButton);
        Idle(w);
        Require(ms.Input.Text == "-50" && delay.DelayMs == original && w.Journal.Snapshot().Length == 0, "Invalid inspector started the script.");
        ms.Input.Text = "121";
        Click(w.SaveButton);
        Idle(w);
        Require(!surface.HasPendingInput && delay.DelayMs == 121, "Inspector correction not saved.");
        var range = (IterationNodeViewModel)Add(NodeKind.ForRange);
        Edit(range, "0", "step");
        Click(w.CompileGraphButton);
        VerifyBlocked("0");
        Require(range.Bound("step") == 1 && surface.QuickErrorText.Text.Contains("步长"), "Step=0 not explained");
        surface.QuickValueBox.Text = "-2";
        Click(w.SaveButton);
        Idle(w);
        Require(range.Bound("step") == -2, "Negative range step rejected");
        var step = Number("step");
        step.Input.Text = "0";
        Click(w.SaveButton);
        Idle(w);
        Require(!step.IsValid && step.Input.Text == "0" && range.Bound("step") == -2, "Inspector accepted zero step");
        step.Input.Text = "-1";
        Click(w.SaveButton);
        Idle(w);
        Require(range.Bound("step") == -1, "Negative inspector step rejected");
        var value = (ValueToolNodeViewModel)Add(NodeKind.TextMid);
        Edit(value, "-5", "start");
        Click(w.SaveButton);
        VerifyBlocked("-5");
        RouteKey(w, Key.Escape);
        var literal = (NumberNodeViewModel)Add(NodeKind.IntegerConstant);
        Edit(literal, "1.5", "literal");
        Click(w.SaveButton);
        VerifyBlocked("1.5");
        surface.QuickValueBox.Text = "111";
        Click(w.SaveButton);
        Idle(w);
        Require(literal.Default("literal") == 111, "Literal correction failed");
        Console.WriteLine("PASS quick+inspector validation: click, save, compile, F5/F7/F10, Esc, undo, step=0, negative step, text and integer");
    }
}
