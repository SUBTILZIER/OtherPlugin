using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;
using static AutomationStudioWpf.Graph.NodeKind;
using static AutomationStudioWpf.Graph.PressReleaseMode;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class InputLifetimeTests
{
    private sealed class Probe(Action<string, PressReleaseMode>? callback = null) : IKeyboardAdapter
    {
        internal readonly List<string> Events = [];
        public void ExecuteKey(string key, PressReleaseMode mode)
        {
            Events.Add($"{mode}:{key}");
            callback?.Invoke(key, mode);
        }
        public void ReleaseAllKeys() => throw new InvalidOperationException("Unexpected global release.");
        internal GraphRuntimeExecutor Create(ExecutionJournal trace) => new(
            new RuntimeAdapters(null!, this, null!, null!, null!, null!), NodeRegistry.CreateDefault()) { Journal = trace };
    }

    private static NodeBaseViewModel Key(BlueprintGraph g, string key, PressReleaseMode mode)
    {
        var n = (KeyboardNodeViewModel)g.Add(Keyboard);
        n.Key = key;
        n.OperationMode = mode;
        return n;
    }

    private static NodeBaseViewModel Chord(BlueprintGraph g, PressReleaseMode mode)
    {
        var n = (KeyChordNodeViewModel)g.Add(KeyChord);
        n.Chord = "Ctrl+Shift+E";
        n.OperationMode = mode;
        return n;
    }

    [TestMethod]
    [DataRow("Ctrl + E")]
    [DataRow("Ctrl + Shift + E")]
    public void HeldOrdinaryKeyReceivesANewDownInsideChord(string combination)
    {
        var g = new BlueprintGraph();
        var hold = Key(g, "E", Press);
        var chord = (KeyChordNodeViewModel)Chord(g, Click);
        chord.Chord = combination;
        var up = Key(g, "E", Release);
        g.Link(g.Start, hold);
        g.Link(hold, chord);
        g.Link(chord, up);
        var probe = new Probe();
        Assert.IsTrue(probe.Create(new()).Execute(g.Reload(), ".").Success);
        Assert.AreEqual(2, probe.Events.Count(e => e == "Press:E"));
        Assert.AreEqual(1, probe.Events.Count(e => e == "Release:E"));
        Assert.IsTrue(probe.Events.LastIndexOf("Press:E") > probe.Events.IndexOf("Press:Control"));
        Assert.IsTrue(probe.Events.LastIndexOf("Press:E") < probe.Events.IndexOf("Release:Control"));
        Assert.AreEqual("Release:E", probe.Events.Last());
    }

    private sealed class Pointer(ManualResetEventSlim down, List<string> events) : IMouseAdapter
    {
        public void MoveTo(System.Drawing.Point point) { }
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => events.Add($"{mode}:{button}");
        public void ExecuteScroll(ScrollWheelAction action, int speed, int interval, int duration, CancellationToken token)
            => events.Add($"{action}:Wheel");
        public System.Drawing.Point GetPosition()
        {
            if (!down.Wait(3000)) throw new TimeoutException("No simulated key press");
            return new(1, 2);
        }
    }

    [TestMethod]
    [DataRow("cancel")]
    [DataRow("double")]
    [DataRow("mouse")]
    [DataRow("wheel")]
    [DataRow("nested")]
    [DataRow("error")]
    public void FailedForkReleasesOnlyItsOwnInputsBeforeRecovery(string mode)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var binding = new VariableBinding("计数", Type: PinKind.Integer, Literal: int.MaxValue.ToString());
        VariableDefinitions.Save(g.Canvas, null, binding);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        inc.Binding = binding;
        var outer = Key(g, "Shift", Press);
        g.Link(g.Start, outer);
        g.Link(outer, fork);
        NodeBaseViewModel first = fork;
        if (mode == "nested")
        {
            first = g.Add(MultiThread);
            g.Link(fork, first, MT.ThreadOutputPinName(1));
            g.Link(first, inc, MT.CompletedPinName);
        }
        NodeBaseViewModel down;
        string name;
        if (mode == "mouse")
        {
            var m = (MouseClickNodeViewModel)g.Add(MouseClick);
            m.PositionX = 12;
            m.PositionY = 34;
            m.OperationMode = Press;
            down = m;
            name = "Left";
        }
        else if (mode == "wheel")
        {
            var wheel = (ScrollWheelNodeViewModel)g.Add(ScrollWheel);
            wheel.ScrollAction = ScrollWheelAction.Press;
            down = wheel;
            name = "Wheel";
        }
        else
        {
            down = Key(g, "Ctrl", Press);
            name = "Control";
        }
        g.Link(first, down, MT.ThreadOutputPinName(1));
        if (mode == "cancel")
        {
            var delay = (DelayNodeViewModel)g.Add(Delay);
            delay.DelayMs = 5000;
            g.Link(down, delay);
            g.Link(delay, Key(g, "Ctrl", Release));
            var barrier = g.Add(GetMousePosition);
            g.Link(fork, barrier, MT.ThreadOutputPinName(2));
            g.Link(barrier, inc);
        }
        else if (mode != "nested") g.Link(down, inc);
        var recovery = Key(g, "B", Click);
        if (mode == "double")
        {
            var release = Key(g, "LControl", Release);
            g.Link(fork, release, MT.FailedPinName);
            g.Link(release, recovery);
        }
        else g.Link(fork, recovery, MT.FailedPinName);
        g.Link(recovery, Key(g, "Shift", Release));

        using var ready = new ManualResetEventSlim(false);
        var probe = new Probe((key, action) =>
        {
            if (key == "Control" && action == Press) ready.Set();
            if (mode == "error" && action == Release) throw new InvalidOperationException("test release failure");
        });
        var pointer = new Pointer(ready, probe.Events);
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(pointer, probe, null!, null!, null!, null!),
            NodeRegistry.CreateDefault());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = runtime.Execute(g.Reload(), ".", timeout.Token);
        if (mode == "error")
        {
            Assert.IsFalse(result.Success);
            Assert.IsFalse(probe.Events.Contains("Click:B"));
        }
        else
        {
            Assert.IsTrue(result.Success, result.Message);
            CollectionAssert.AreEqual(new[] { "Press:Shift", $"Press:{name}", $"Release:{name}", "Click:B", "Release:Shift" }, probe.Events);
        }
    }

    [TestMethod]
    [DataRow(Press, true)]
    [DataRow(Press, false)]
    [DataRow(Click, true)]
    [DataRow(Click, false)]
    public void CancellationAfterFirstKeyNeverPressesSecond(PressReleaseMode mode, bool terminal)
    {
        var g = new BlueprintGraph();
        var chord = Chord(g, mode);
        g.Link(g.Start, chord);
        if (!terminal) g.Print(chord, "must not run");
        using var stop = new CancellationTokenSource();
        var probe = new Probe((_, action) => { if (action == Press) stop.Cancel(); });
        var journal = new ExecutionJournal();
        var runtime = probe.Create(journal);
        var plan = g.Reload();
        Assert.ThrowsExactly<OperationCanceledException>(() => runtime.Execute(plan, ".", stop.Token));
        CollectionAssert.AreEqual(new[] { "Press:Control", "Release:Control" }, probe.Events);
        Assert.AreEqual(StepState.Cancelled, journal.Snapshot().Last().State);
        Assert.AreEqual(chord.Id, journal.Snapshot().Last().NodeId);
    }

    [TestMethod]
    public void LastSingleKeyCannotReportSuccessAfterCancellation()
    {
        var g = new BlueprintGraph();
        g.Link(g.Start, Key(g, "E", Click));
        using var stop = new CancellationTokenSource();
        var journal = new ExecutionJournal();
        var rt = new Probe((_, _) => stop.Cancel()).Create(journal);
        var plan = g.Reload();
        Assert.ThrowsExactly<OperationCanceledException>(() => rt.Execute(plan, ".", stop.Token));
        Assert.AreEqual(StepState.Cancelled, journal.Snapshot().Last().State);
    }

    [TestMethod]
    [DataRow("Ctrl")]
    [DataRow("LControl")]
    public void TemporaryChordReturnsOnlyNewHolds(string name)
    {
        var g = new BlueprintGraph();
        var hold = Key(g, name, Press);
        var chord = Chord(g, Click);
        var b = Key(g, "B", Click);
        g.Link(g.Start, hold);
        g.Link(hold, chord);
        g.Link(chord, b);
        g.Link(b, Key(g, "Ctrl", Release));
        var probe = new Probe();
        Assert.IsTrue(probe.Create(new()).Execute(g.Reload(), ".").Success);
        CollectionAssert.AreEqual(new[] { $"Press:{KeyboardKeys.Canonical(name)}", "Press:Shift", "Press:E",
            "Release:E", "Release:Shift", "Click:B", "Release:Control" }, probe.Events);
    }

    [TestMethod]
    public void OneFaultyDeviceReleaseDoesNotStrandTheOthers()
    {
        var released = new List<int>();
        var error = Assert.ThrowsExactly<AggregateException>(() =>
            RuntimeExecutionInputContext.ReleaseEach(new[] { 1, 2, 3 }, key =>
            {
                released.Add(key);
                if (key != 2) throw new InvalidOperationException("fixture");
            }));
        Assert.HasCount(2, error.InnerExceptions);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, released);
    }

    [TestMethod]
    public void AReleaseFailureDoesNotSkipRemainingModifiers()
    {
        var g = new BlueprintGraph();
        g.Link(g.Start, Chord(g, Click));
        var probe = new Probe((key, mode) =>
        {
            if (key == "E" && mode == Release) throw new InvalidOperationException("test device");
        });
        Assert.IsFalse(probe.Create(new()).Execute(g.Reload(), ".").Success);
        CollectionAssert.AreEqual(new[] { "Release:E", "Release:Shift", "Release:Control" }, probe.Events.TakeLast(3).ToArray());
    }
}
