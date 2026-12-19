using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    // Only the delay runs. Feed the real dispatcher's logical key path; no
    // global registration, keyboard hook, desktop input or user asset library.
    private static void CheckHotkeyLifetime(MainWindow w)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        w.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        var graph = session.EditorService;
        var start = session.Nodes.Single(n => n.NodeKind == NodeKind.Start);
        var delay = new DelayNodeViewModel("test-wait") { DelayMs = 30000 };
        graph.AddNode(delay);
        graph.RemoveConnections(graph.Connections.Where(c => c.SourcePin == start.FindPin("exec_out")).ToArray());
        graph.CreateConnection(start.FindPin("exec_out")!, delay.FindPin("exec_in")!);
        Require(!session.ContentAsset.IsScriptEnabled && !session.ContentAsset.RunSettings.StartHotkey.IsConfigured,
            "Only a disarmed copy may be run.");
        Click(w.SaveButton);
        Idle(w);
        Click(Visuals<Button>(w.RightDockRail).Single(b => Equals(b.Tag, Drawer.Trace)));
        Idle(w);
        var filter = w.DockPart<TextBox>(true, "DiagnosticSearch");
        ContentAssetViewModel Script(string key) => new()
        {
            Name = key, IsScriptEnabled = true, RunSettings = new() { StartHotkey = new() { Key = key } }
        };
        var a = Script("F8");
        a.RunSettings.StopHotkey = new() { Key = "F9" };
        var bindings = ScriptHotkeyPlan.Build([a, Script("S"), Script("Q")]).Bindings;

        void CheckField(TextBox field, bool running, bool foreground = true)
        {
            Require(w.IsExecuting == running && field.IsEnabled && field.IsVisible && !field.IsReadOnly,
                $"Incorrect state for {field.Name}");
            Require(field.Focus() && field.IsKeyboardFocused, "Test input did not receive focus.");
            Require(InputMethod.GetIsInputMethodEnabled(field), "Typing field lost IME support.");
            var owner = new Window();
            var events = new List<string>();
            using var service = new ScriptHotkeyService(owner, e => events.Add($"{e.Asset.Name}:{e.Action}"),
                w.EditorOwnsKey, () => foreground);
            var sequence = (HotkeySequence)typeof(ScriptHotkeyService).GetField("_sequence", flags)!.GetValue(service)!;
            sequence.Replace(bindings, s => running && s == a);
            foreach (var key in new[] { Key.S, Key.Q, Key.F9, Key.F8 })
                typeof(ScriptHotkeyService).GetMethod("KeyDown", flags)!.Invoke(service, [KeyInterop.VirtualKeyFromKey(key)]);
            Idle(w);
            string result = string.Join(",", events);
            string expected = (foreground ? "" : "S:Start,Q:Start,") + (running ? "F8:Stop," : "") + "F8:Start";
            Require(result == expected, $"{field.Name} foreground={foreground} running={running}: {result}");
            Require(!Press(field, Key.Q) && !Press(field, Key.S, ime: false), "Editor consumed a text key.");
            owner.Close();
            Console.WriteLine($"PASS {field.Name} foreground={foreground} running={running}: {result}");
        }

        CheckField(filter, false);
        w.Journal.Clear();
        w.RunConfiguredItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        try
        {
            Until(w, () => w.IsExecuting && w.Journal.Snapshot().Any(s =>
                s.NodeId == delay.Id && s.State == StepState.Running), "No active run");
            CheckField(filter, true);
            CheckField(filter, true, foreground: false);
            Click(Visuals<Button>(w.LeftDockRail).Single(b => Equals(b.Tag, Drawer.Log)));
            Idle(w);
            Click(w.DockPart<Button>(false, "OutputIssues"));
            Idle(w);
            CheckField(w.DockPart<TextBox>(false, "IssueSearch"), true);
            session.Surface!.ShowSearch();
            Idle(w);
            CheckField(session.Surface.GraphSearchBox, true);
            session.Surface.CloseSearch();
        }
        finally { Click(w.StopExecutionButton); }
        Until(w, () => !w.IsExecuting, "Stopping the test run failed.");
        CheckField(filter, false);

        // Focus moves to another WPF host after a queued start and a
        // pending exact match. Neither may execute after the user types.
        var child = new Window
        {
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false, Opacity = 0,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        var childText = new TextBox();
        var choices = new ComboBox { Items = { "text" } };
        child.Content = new StackPanel { Children = { childText, choices } };
        child.Show();
        try
        {
            Idle(w);
            var fired = new List<ScriptHotkeyTrigger>();
            using var service = new ScriptHotkeyService(w, fired.Add, w.EditorOwnsKey, () => true);
            service.TrackEditor(child);
            var sequence = (HotkeySequence)typeof(ScriptHotkeyService).GetField("_sequence", flags)!.GetValue(service)!;
            var shared = Script("S");
            shared.RunSettings.StartHotkey.PressCount = 2;
            var secondF8 = Script("F8");
            secondF8.RunSettings.StartHotkey.PressCount = 2;
            a.RunSettings.StopHotkey.PressCount = 2;
            sequence.Replace(ScriptHotkeyPlan.Build([a, Script("S"), shared, secondF8, Script("W")]).Bindings, x => x == a);
            HotkeyAddress KeyOf(string value) => new(ScriptHotkeyInputKind.Keyboard, value);
            Require(session.Surface!.GraphViewport.Focus(), "No canvas focus");
            var now = Environment.TickCount64;
            sequence.Press(KeyOf("S"), now);
            sequence.Press(KeyOf("F8"), now);
            sequence.Press(KeyOf("F9"), now);
            typeof(ScriptHotkeyService).GetMethod("KeyDown", flags)!.Invoke(service, [KeyInterop.VirtualKeyFromKey(Key.W)]);
            Require(childText.Focus() && w.EditorOwnsKey(Key.S), "Detached text field lost key priority.");
            Require(choices.Focus() && w.EditorOwnsKey(Key.S), "Combo lost key priority.");
            Require(sequence.PendingCount(KeyOf("S")) == 0 && sequence.PendingCount(KeyOf("F8")) == 1 &&
                sequence.PendingCount(KeyOf("F9")) == 1, "Focus change reset the wrong gestures.");
            sequence.Press(KeyOf("F9"), now + 10);
            sequence.Flush(now + 2000);
            Idle(w);
            Require(fired.Count == 1 && fired[0].Action == ScriptHotkeyAction.Stop,
                "A queued start leaked through text focus, or an active stop was dropped.");
            Console.WriteLine("PASS child input focus cancels stale text starts, retains stop and function commands");
        }
        finally { child.Close(); }
    }
}
