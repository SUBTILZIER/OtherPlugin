using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

public sealed partial class ControlFlowParityTests
{
    [TestMethod]
    [DataRow("log")]
    [DataRow("unwired")]
    [DataRow("pair")]
    [DataRow("variable")]
    [DataRow("unreleased")]
    [DataRow("oneDangerousArm")]
    public void ABranchBudgetIsNotAReasonToRejectAnInputFreeGraph(string mode)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        bool variable = mode == "variable";
        loop.LoopCount = variable ? 365 : 14;
        var gate = variable ? g.Flow(DoN) : g.Flow(MultiGate, ("random", "True"));
        if (variable) g.Link(Read(g, "n", PinKind.Integer, "5"), gate, "value", "limit");
        else while (gate.Paths < 14) Assert.IsTrue(gate.AddDynamicPin());
        var head = g.Start;
        if (mode is "pair" or "variable" or "unreleased")
        {
            var down = Input(g, PressReleaseMode.Press);
            g.Link(head, down);
            head = down;
        }
        if (mode == "unwired") ((KeyboardNodeViewModel)Input(g, PressReleaseMode.Click)).TriggerCount = 0;
        g.Link(head, loop);
        g.Link(loop, gate, FlowSemantics.Body);
        if (variable) g.Print(gate, "count");
        else
        {
            for (int i = 0; i < 14; i++)
                if (mode == "oneDangerousArm" && i == 10)
                    g.Link(gate, Input(g, PressReleaseMode.Press), FlowSpec.Path(i));
                else g.Print(gate, "log", FlowSpec.Path(i));
        }
        var prompt = g.Add(ShowMessage);
        if (mode is "pair" or "variable")
        {
            var up = Input(g, PressReleaseMode.Release);
            g.Link(loop, up, FlowSemantics.Completed);
            g.Link(up, prompt);
        }
        else g.Link(loop, prompt, FlowSemantics.Completed);
        AssertRegistration(g, mode is "unreleased" or "oneDangerousArm");
    }

    [TestMethod]
    [DataRow(true, 1, false, FlipFlop)]
    [DataRow(true, 1, true, FlipFlop)]
    [DataRow(true, 1, false, MultiGate)]
    [DataRow(true, 1, true, MultiGate)]
    [DataRow(false, 1, false, FlipFlop)]
    [DataRow(false, 2, false, FlipFlop)]
    public void WhileCapCanExpireAfterAPortHasAdvanced(bool wired, int cap, bool nested, NodeKind kind)
    {
        var g = new BlueprintGraph();
        var outer = (ForLoopNodeViewModel)g.Add(ForLoop);
        outer.LoopCount = 2;
        var fork = g.Add(MultiThread);
        g.Link(g.Start, outer);
        g.Link(outer, fork, FlowSemantics.Body);
        var worker = fork;
        if (nested)
        {
            worker = g.Add(MultiThread);
            g.Link(fork, worker, MT.ThreadOutputPinName(1));
        }
        var inner = (WhileLoopNodeViewModel)g.Add(WhileLoop);
        g.Link(worker, inner, MT.ThreadOutputPinName(1));
        if (wired) g.Link(Read(g, "limit", PinKind.Integer, "1"), inner, "value", "max_iterations");
        else inner.MaxIterations = cap;
        var test = g.Number(IntegerGreaterEqual, 0, 1);
        g.Link(inner, test, "index", "a");
        g.Link(test, inner, "value", "condition");
        var gate = g.Flow(kind);
        g.Link(inner, gate, FlowSemantics.Body);
        var key = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        key.TriggerCount = 0;
        g.Link(gate, key, kind == FlipFlop ? "exec_b" : FlowSpec.Path(1));
        g.Link(fork, g.Add(LoopBreak), MT.CompletedPinName);
        g.Print(fork, "retry", MT.FailedPinName);
        AssertRegistration(g, cap == 1);
        key.TriggerCount = 1;
        var probe = new Probe();
        probe.Replay(g);
        Assert.AreEqual(cap == 1 ? 1 : 0, probe.Clicks.Count);
    }

    [TestMethod]
    [DataRow(Gate, true, false)]
    [DataRow(Gate, true, true)]
    [DataRow(Gate, false, true)]
    [DataRow(Gate, false, false)]
    [DataRow(DoN, true, false)]
    [DataRow(FlipFlop, true, false)]
    public void DeletingAndRewritingAnEarlierOutputCanEnterTheFailurePin(NodeKind kind, bool clear, bool reverse)
    {
        var g = new BlueprintGraph();
        var sequence = g.Flow(Sequence);
        var gate = kind == Gate ? g.Flow(Gate, ("closed", "False")) : g.Flow(kind);
        var delay = (DelayNodeViewModel)g.Add(Delay);
        delay.DelayMs = 1;
        var fork = g.Add(MultiThread);
        g.Link(g.Start, sequence);
        g.Link(sequence, gate, FlowSpec.Path(0));
        g.Link(gate, delay, kind == FlipFlop ? "exec_a" : FlowSemantics.Out);
        g.Link(sequence, fork, FlowSpec.Path(1));
        g.Link(fork, gate, MT.ThreadOutputPinName(reverse ? 2 : 1),
            !clear ? "exec_in" : kind == Gate ? "exec_close" : "exec_reset");
        g.Link(fork, delay, MT.ThreadOutputPinName(reverse ? 1 : 2));
        var key = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        key.TriggerCount = 0;
        g.Link(fork, key, MT.FailedPinName);
        g.Print(fork, "ok", MT.CompletedPinName);
        AssertRegistration(g, clear);
        key.TriggerCount = 1;
        var probe = new Probe();
        probe.Replay(g);
        Assert.AreEqual(clear ? 1 : 0, probe.Clicks.Count);
    }

    [TestMethod]
    [DataRow(If)]
    [DataRow(Gate)]
    [DataRow(FlipFlop)]
    [DataRow(MultiGate)]
    public void StableWorkerCyclesAreRejectedAtCompileAndNeverArmStart(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        g.Link(g.Start, fork);
        var a = kind == If ? g.Add(If) : kind == MultiGate ? g.Flow(kind, ("loop", "True")) :
            kind == Gate ? g.Flow(Gate, ("closed", "False")) : g.Flow(kind);
        var b = g.Flow(Gate, ("closed", "False"));
        g.Link(fork, a, MT.ThreadOutputPinName(1));
        g.Link(a, b, kind switch
        {
            If => "exec_false", FlipFlop => "exec_a", MultiGate => FlowSpec.Path(0), _ => FlowSemantics.Out
        });
        if (kind is FlipFlop or MultiGate) g.Link(a, b, kind == FlipFlop ? "exec_b" : FlowSpec.Path(1));
        g.Link(b, a);
        var key = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        key.TriggerCount = 0;
        g.Link(fork, key, MT.FailedPinName);
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        var asset = TestGraphFactory.Script();
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        var model = GraphWorkspaceReadModel.Create([asset]);
        Assert.IsFalse(ScriptBuild.Prepare(model, asset.Id).Success);
        Assert.IsFalse(model.ConfiguredPlan(asset.Id).Success);
        var published = new PublishedWorkspace();
        published.Publish([asset]);
        foreach (var check in new[] { ScriptHotkeyPlan.Build([asset]), ScriptHotkeyPlan.Build(published.Bindings([asset])) })
        {
            Assert.IsEmpty(check.Bindings);
            Assert.IsTrue(check.HasGraphError(asset));
            StringAssert.Contains(check.BlockedReason(asset), "回接");
            Assert.IsEmpty(check.Issues, "A graph error must not prevent saving unfinished work.");
        }
        asset.RunSettings.StopHotkey = new() { Key = "F9" };
        Assert.AreEqual(ScriptHotkeyAction.Stop, ScriptHotkeyPlan.Build([asset]).Bindings.Single().Action);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AnUncertainBackEdgeButNotAReconvergingDiamondCanExhaustAChain(bool backEdge)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var cond = g.Add(If);
        var gate = g.Flow(Gate, ("closed", "False"));
        g.Link(g.Start, fork);
        g.Link(fork, cond, MT.ThreadOutputPinName(1));
        g.Link(Read(g, "again", PinKind.Boolean, "False"), cond, "value", "condition");
        g.Link(cond, gate, "exec_true");
        if (backEdge) g.Link(gate, cond);
        else g.Link(cond, gate, "exec_false");
        g.Print(fork, "done", MT.CompletedPinName);
        var key = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        key.TriggerCount = 0;
        g.Link(fork, key, MT.FailedPinName);
        AssertRegistration(g, backEdge);
    }
}
