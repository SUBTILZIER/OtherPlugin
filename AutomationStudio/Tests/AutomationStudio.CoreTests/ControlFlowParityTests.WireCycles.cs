using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

public sealed partial class ControlFlowParityTests
{
    private static BlueprintGraph WireCycle(string route)
    {
        var g = new BlueprintGraph();
        var key = Input(g, PressReleaseMode.Click);
        var gate = route == "bounded" ? g.Flow(DoN, ("limit", "2")) : g.Flow(Gate, ("closed", "False"));
        g.Link(key, gate);
        g.Link(gate, key);
        switch (route)
        {
            case "sequence":
                var seq = g.Flow(Sequence);
                var test = g.Add(If);
                g.Link(g.Start, seq);
                g.Link(seq, test, FlowSpec.Path(0));
                g.Link(Read(g, "first", PinKind.Boolean, "True"), test, "value", "condition");
                g.Link(seq, key, FlowSpec.Path(1));
                break;
            case "random":
                var random = g.Flow(MultiGate, ("random", "True"));
                g.Link(g.Start, random);
                g.Link(random, key, FlowSpec.Path(0));
                g.Link(random, key, FlowSpec.Path(1));
                break;
            case "wait":
                var wait = g.Flow(WaitUntil, ("timeout_ms", "300"));
                g.Link(g.Start, wait);
                g.Link(g.Tool(BooleanLiteral, "True"), wait, "value", "condition");
                g.Link(wait, key);
                g.Link(wait, key, "exec_timeout");
                break;
            case "afterRandomLoop":
                var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
                loop.LoopCount = 14;
                var choices = g.Flow(MultiGate, ("random", "True"));
                while (choices.Paths < 14) Assert.IsTrue(choices.AddDynamicPin());
                var sink = g.Add(PrintLog);
                for (int i = 0; i < 14; i++) g.Link(choices, sink, FlowSpec.Path(i));
                g.Link(g.Start, loop);
                g.Link(loop, choices, FlowSemantics.Body);
                g.Link(loop, key, FlowSemantics.Completed);
                break;
            default:
                var branch = g.Add(If);
                g.Link(g.Start, branch);
                if (route != "cold")
                    g.Link(Read(g, "first", PinKind.Boolean, (route == "true").ToString()), branch, "value", "condition");
                g.Link(branch, key, "exec_true");
                if (route is "cold" or "oneArm") g.Print(branch, "done", "exec_false");
                else g.Link(branch, key, "exec_false");
                break;
        }
        return g;
    }

    [TestMethod]
    [DataRow("true")]
    [DataRow("false")]
    [DataRow("sequence")]
    [DataRow("random")]
    [DataRow("oneArm")]
    [DataRow("wait")]
    [DataRow("afterRandomLoop")]
    public async Task UncertaintyBeforeAClosedCycleDoesNotAuthorizeInput(string route)
    {
        var g = WireCycle(route);
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        script.EventGraphs.Add(main);
        script.IsScriptEnabled = true;
        script.RunSettings.StartHotkey = new() { Key = "F8" };
        var model = GraphWorkspaceReadModel.Create([script]);
        var check = model.ConfiguredPlan(script.Id);
        Assert.IsFalse(ScriptBuild.Prepare(model, script.Id).Success);
        Assert.IsFalse(check.Success);
        Assert.IsTrue(check.Issues.Any(i => i.Severity == GraphValidationSeverity.Error &&
            i.Message.Contains("回接") && i.GraphId == main.Id && i.NodeId != null));
        var saved = new PublishedWorkspace();
        saved.Publish([script]);
        Assert.IsEmpty(ScriptHotkeyPlan.Build([script]).Bindings);
        Assert.IsEmpty(ScriptHotkeyPlan.Build(saved.Bindings([script])).Bindings);
        Assert.AreEqual(0, (await Hotkey(g)).Clicks);
        var probe = new Probe();
        Assert.IsFalse(probe.Executor().Execute(g.Reload(false), ".").Success);
        Assert.AreEqual(0, probe.Clicks.Count);
    }

    [TestMethod]
    [DataRow("bounded", 3)]
    [DataRow("cold", 0)]
    public async Task FiniteReentryAndInactiveCyclesRemainLegal(string route, int clicks)
    {
        var g = WireCycle(route);
        AssertRegistration(g, false);
        var result = await Hotkey(g);
        Assert.AreEqual(clicks, result.Clicks);
        Assert.IsFalse(result.Protected);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OnlyAnInputInsideTheOpenCycleRequiresAStop(bool inside)
    {
        var g = new BlueprintGraph();
        var br = g.Add(If);
        var click = Input(g, PressReleaseMode.Click);
        var leave = Read(g, "leave", PinKind.Boolean, "True");
        g.Link(leave, br, "value", "condition");
        g.Print(br, "done", "exec_true");
        if (inside)
        {
            g.Link(g.Start, br);
            g.Link(br, click, "exec_false");
            g.Link(click, br);
        }
        else
        {
            g.Link(g.Start, click);
            g.Link(click, br);
            var log = g.Print(br, "again", "exec_false");
            g.Link(log, br);
        }
        AssertRegistration(g, inside);
        var result = await Hotkey(g);
        Assert.AreEqual(inside ? 0 : 1, result.Clicks);
    }

    [TestMethod]
    public async Task AChangedWireCannotReuseAnotherPlansFiniteProof()
    {
        var result = await Hotkey(WireCycle("bounded"), WireCycle("true"));
        Assert.IsFalse(result.Completed);
        Assert.IsTrue(result.Clicks <= 1, $"Changed plan sent {result.Clicks} clicks");
    }

    [TestMethod]
    [DataRow("data", true)]
    [DataRow("data", false)]
    [DataRow("click", true)]
    [DataRow("click", false)]
    [DataRow("sequence", true)]
    [DataRow("sequence", false)]
    [DataRow("finite", true)]
    public void EquivalentRandomArmsCannotHideTheFollowingCycle(string mode, bool backEdge)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 14;
        var gate = g.Flow(MultiGate, ("random", "True"));
        while (gate.Paths < loop.LoopCount) Assert.IsTrue(gate.AddDynamicPin());
        g.Link(g.Start, loop);
        g.Link(loop, gate, FlowSemantics.Body);
        var log = g.Print(gate, "step", FlowSpec.Path(0));
        for (int i = 1; i < gate.Paths; i++) g.Link(gate, log, FlowSpec.Path(i));
        if (mode == "click") g.Link(log, Input(g, PressReleaseMode.Click));
        else if (mode == "sequence") g.Link(log, g.Flow(Sequence));
        else g.Link(gate, log, "index", "message");
        var key = Input(g, PressReleaseMode.Click);
        g.Link(loop, key, FlowSemantics.Completed);
        if (backEdge)
        {
            var tail = mode == "finite" ? g.Flow(DoN, ("limit", "1")) : g.Flow(Gate, ("closed", "False"));
            g.Link(key, tail);
            g.Link(tail, key);
        }
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        script.EventGraphs.Add(main);
        var model = GraphWorkspaceReadModel.Create([script]);
        bool legal = !backEdge || mode == "finite";
        var build = ScriptBuild.Prepare(model, script.Id);
        Assert.AreEqual(legal, build.Success);
        Assert.AreEqual(legal, model.ConfiguredPlan(script.Id).Success);
        Assert.IsFalse(build.Issues.Any(x => x.Message.Contains("检查未完成")));
        var probe = new Probe();
        var result = probe.Executor().Execute(g.Reload(false), ".");
        Assert.AreEqual(legal, result.Success);
        Assert.AreEqual(!legal ? 0 : mode == "click" ? 15 : mode == "finite" ? 2 : 1, probe.Clicks.Count);
    }

    [TestMethod]
    [DataRow("isolated", false)]
    [DataRow("paired", false)]
    [DataRow("holding", true)]
    [DataRow("worker", true)]
    [DataRow("dangerousArm", true)]
    public void OnlyReachableWorkersAndInputsAffectTheProof(string mode, bool blocked)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 14;
        var paths = g.Flow(MultiGate, ("random", "True"));
        while (paths.Paths < loop.LoopCount) Assert.IsTrue(paths.AddDynamicPin());
        var print = g.Print(paths, "marker", FlowSpec.Path(0));
        for (int i = 1; i < loop.LoopCount; i++)
            g.Link(paths, mode == "dangerousArm" && i == 7 ? Input(g, PressReleaseMode.Press) : print, FlowSpec.Path(i));
        var stray = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        stray.TriggerCount = 0;
        g.Link(fork, stray, MultiThreadNodeViewModel.ThreadOutputPinName(1));
        var previous = g.Start;
        if (mode is "paired" or "holding")
        {
            previous = Input(g, PressReleaseMode.Press);
            g.Link(g.Start, previous);
        }
        if (mode == "paired")
        {
            var up = Input(g, PressReleaseMode.Release);
            g.Link(previous, up);
            previous = up;
        }
        g.Link(previous, loop);
        g.Link(loop, paths, FlowSemantics.Body);
        g.Link(loop, mode == "worker" ? fork : g.Add(ShowMessage), FlowSemantics.Completed);
        AssertRegistration(g, blocked);
    }
}
