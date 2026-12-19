using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class InputRouteGuardTests
{
    private static void Check(BlueprintGraph g, bool needsStop)
    {
        var script = TestGraphFactory.Script();
        var graph = GraphStructureNormalizer.CreateMainEventGraph("main");
        graph.Graph = g.Canvas.ExportGraphModel(graph.Name);
        script.EventGraphs.Add(graph);
        script.RunSettings.StartHotkey = new() { Key = "F8" };
        script.IsScriptEnabled = true;
        var preflight = GraphWorkspaceReadModel.Create([script]).ConfiguredPlan(script.Id);
        Assert.IsTrue(preflight.Success, string.Join(";", preflight.Issues.Select(i => i.Message)));
        var published = new PublishedWorkspace();
        published.Publish([script]);
        foreach (var plan in new[] { ScriptHotkeyPlan.Build([script]), ScriptHotkeyPlan.Build(published.Bindings([script])) })
        {
            Assert.AreEqual(needsStop, plan.BlockedReason(script) != null, plan.BlockedReason(script));
            Assert.AreEqual(needsStop ? 0 : 1, plan.Bindings.Count);
        }
        script.RunSettings.StopHotkey = new() { Key = "F9" };
        Assert.AreEqual(2, ScriptHotkeyPlan.Build([script]).Bindings.Count);
        script.RunSettings.StopHotkey = new();
        script.RunSettings.LoopMode = ScriptLoopMode.Duration;
        script.RunSettings.DurationSeconds = 2;
        Assert.AreEqual(1, ScriptHotkeyPlan.Build([script]).Bindings.Count);
    }

    private static KeyboardNodeViewModel Key(BlueprintGraph g, string key, PressReleaseMode mode)
    {
        var k = (KeyboardNodeViewModel)g.Add(Keyboard);
        k.Key = key;
        k.OperationMode = mode;
        return k;
    }

    private static NodeBaseViewModel Wait(BlueprintGraph g, string timeout = "0", bool ready = false)
    {
        var wait = g.Flow(WaitUntil, ("timeout_ms", timeout));
        g.Link(g.Tool(BooleanLiteral, ready.ToString()), wait, "value", "condition");
        return wait;
    }

    [TestMethod]
    [DataRow("key", true)]
    [DataRow("click", false)]
    [DataRow("time", false)]
    [DataRow("true", false)]
    [DataRow("other", true)]
    [DataRow("release", false)]
    [DataRow("disabledRelease", true)]
    [DataRow("left", true)]
    [DataRow("wheel", true)]
    [DataRow("chord", true)]
    [DataRow("window", true)]
    [DataRow("windowTimed", false)]
    [DataRow("wired0", true)]
    [DataRow("wired1", false)]
    public void WaitWhilePressed(string mode, bool blocked)
    {
        var g = new BlueprintGraph();
        NodeBaseViewModel press;
        if (mode == "left")
        {
            var mouse = (MouseClickNodeViewModel)g.Add(MouseClick);
            mouse.PositionX = 90;
            mouse.OperationMode = PressReleaseMode.Press;
            press = mouse;
        }
        else if (mode == "wheel")
        {
            var middle = (ScrollWheelNodeViewModel)g.Add(ScrollWheel);
            middle.ScrollAction = ScrollWheelAction.Press;
            press = middle;
        }
        else if (mode == "chord")
        {
            var chord = (KeyChordNodeViewModel)g.Add(KeyChord);
            chord.Chord = "Ctrl + E";
            chord.OperationMode = PressReleaseMode.Press;
            press = chord;
        }
        else press = Key(g, "Ctrl", mode == "click" ? PressReleaseMode.Click : PressReleaseMode.Press);
        g.Link(g.Start, press);
        if (mode is "other" or "release" or "disabledRelease" or "chord")
        {
            var release = Key(g, mode == "other" ? "Shift" : "Ctrl", PressReleaseMode.Release);
            release.Disabled = mode == "disabledRelease";
            g.Link(press, release);
            press = release;
        }
        if (mode is "window" or "windowTimed")
        {
            var window = (CommonNodeViewModel)g.Add(WaitWindow);
            window.Text = "fixture";
            window.Number = mode == "window" ? 0 : 300;
            g.Link(press, window);
        }
        else
        {
            var wait = Wait(g, mode is "time" or "wired0" ? "300" : "0", mode == "true");
            if (mode.StartsWith("wired", StringComparison.Ordinal))
                g.Link(g.Number(IntegerConstant, mode == "wired1" ? 1 : 0), wait, "value", "timeout_ms");
            g.Link(press, wait);
        }
        Check(g, blocked);
    }

    [TestMethod]
    [DataRow("sequence", true)]
    [DataRow("release", false)]
    [DataRow("parallel", true)]
    [DataRow("joined", true)]
    [DataRow("forkClean", false)]
    [DataRow("secondPass", true)]
    public void NestedHolds(string mode, bool blocked)
    {
        var g = new BlueprintGraph();
        var key = Key(g, "Ctrl", PressReleaseMode.Press);
        var wait = mode == "secondPass" ? g.Flow(WaitUntil, ("timeout_ms", "0")) : Wait(g);
        if (mode == "secondPass")
        {
            var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
            loop.LoopCount = 2;
            g.Link(g.Start, loop);
            g.Link(loop, wait, "exec_loop_body");
            var first = g.Number(IntegerEqual, 0, 0);
            g.Link(loop, first, "index", "a");
            g.Link(first, wait, "value", "condition");
            g.Link(wait, key);
        }
        else if (mode is "sequence" or "release")
        {
            var seq = g.Flow(Sequence);
            g.Link(g.Start, seq);
            g.Link(seq, key, FlowSpec.Path(0));
            if (mode == "release") g.Link(key, Key(g, "Ctrl", PressReleaseMode.Release));
            g.Link(seq, wait, FlowSpec.Path(1));
        }
        else
        {
            var fork = g.Add(MultiThread);
            g.Link(g.Start, fork);
            g.Link(fork, key, MT.ThreadOutputPinName(1));
            if (mode == "forkClean") g.Link(key, Key(g, "Ctrl", PressReleaseMode.Release));
            g.Link(fork, wait, mode == "joined" ? MT.CompletedPinName : MT.ThreadOutputPinName(2));
        }
        Check(g, blocked);
    }

    [TestMethod]
    [DataRow("exec_open", false)]
    [DataRow("exec_toggle", false)]
    [DataRow("exec_close", false)]
    [DataRow("exec_reset", false)]
    [DataRow("initiallyClosed", false)]
    [DataRow("onceClosed", false)]
    [DataRow("openAndEnter", true)]
    [DataRow("resetAndEnter", true)]
    [DataRow("normal", true)]
    public void ControlPortDoesNotEnterBody(string path, bool blocked)
    {
        var g = new BlueprintGraph();
        var input = Key(g, "Q", PressReleaseMode.Click);
        input.TriggerCount = 0;
        var gate = path switch
        {
            "exec_reset" => g.Flow(DoN),
            "onceClosed" or "resetAndEnter" => g.Flow(DoOnce, ("closed", "True")),
            _ => g.Flow(Gate, ("closed", path == "normal" ? "False" : "True"))
        };
        if (path is "openAndEnter" or "resetAndEnter")
        {
            var seq = g.Flow(Sequence);
            g.Link(g.Start, seq);
            g.Link(seq, gate, FlowSpec.Path(0), path == "openAndEnter" ? "exec_open" : "exec_reset");
            g.Link(seq, gate, FlowSpec.Path(1));
        }
        else g.Link(g.Start, gate, "exec_out", path.StartsWith("exec_", StringComparison.Ordinal) ? path : "exec_in");
        g.Link(gate, input);
        Check(g, blocked);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MouseMoveRequiresAStopOnlyWhenRepeated(bool once)
    {
        var g = new BlueprintGraph();
        var loop = (WhileLoopNodeViewModel)g.Add(WhileLoop);
        loop.LoopMode = WhileLoopMode.Infinite;
        var move = (MouseMoveNodeViewModel)g.Add(MouseMove);
        move.PositionX = 100;
        move.PositionY = 60;
        g.Link(g.Start, loop);
        g.Link(loop, move, "exec_loop_body");
        if (once) g.Link(move, g.Add(LoopBreak));
        Check(g, !once);
    }
}
