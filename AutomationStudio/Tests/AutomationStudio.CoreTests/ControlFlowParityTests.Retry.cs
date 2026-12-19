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
    private static NodeBaseViewModel IncrementCounter(BlueprintGraph g, bool overflow)
    {
        var binding = new VariableBinding("counter", Type: PinKind.Integer, Literal: overflow ? "2147483647" : "0");
        VariableDefinitions.Save(g.Canvas, null, binding);
        var n = (VariableNodeViewModel)g.Add(Increment);
        n.Binding = binding;
        return n;
    }

    [TestMethod]
    [DataRow(FlipFlop, true, false, 2)]
    [DataRow(FlipFlop, true, true, 2)]
    [DataRow(FlipFlop, false, false, 2)]
    [DataRow(FlipFlop, true, false, 1)]
    [DataRow(MultiGate, true, false, 2)]
    [DataRow(MultiGate, false, true, 2)]
    [DataRow(MultiGate, true, true, 2)]
    public void FailedWorkersKeepConsumedPorts(NodeKind kind, bool fault, bool nested, int attempts)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = attempts;
        var fork = g.Add(MultiThread);
        var worker = fork;
        g.Link(g.Start, loop);
        g.Link(loop, fork, FlowSemantics.Body);
        if (nested)
        {
            worker = g.Add(MultiThread);
            g.Link(fork, worker, MT.ThreadOutputPinName(1));
        }
        var gate = g.Flow(kind);
        g.Link(worker, gate, MT.ThreadOutputPinName(1));
        g.Link(gate, IncrementCounter(g, fault), kind == FlipFlop ? "exec_a" : FlowSpec.Path(0));
        var key = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        key.TriggerCount = 0;
        g.Link(gate, key, kind == FlipFlop ? "exec_b" : FlowSpec.Path(1));
        g.Link(fork, g.Add(LoopBreak), MT.CompletedPinName);
        g.Print(fork, "retry", MT.FailedPinName);

        bool secondPort = fault && attempts > 1;
        AssertRegistration(g, secondPort);
        key.TriggerCount = 1;
        var device = new Probe();
        device.Replay(g);
        Assert.AreEqual(secondPort ? 1 : 0, device.Clicks.Count);
    }

    [TestMethod]
    [DataRow(DoOnce)]
    [DataRow(DoN)]
    public void FailedPassDoesNotReopenAConsumedRelease(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 2;
        var fork = g.Add(MultiThread);
        var seq = g.Flow(Sequence);
        var gate = kind == DoN ? g.Flow(DoN, ("limit", "1")) : g.Flow(DoOnce);
        var press = Input(g, PressReleaseMode.Press);
        var release = Input(g, PressReleaseMode.Release);
        g.Link(g.Start, loop);
        g.Link(loop, fork, FlowSemantics.Body);
        g.Link(fork, seq, MT.ThreadOutputPinName(1));
        g.Link(seq, press, FlowSpec.Path(0));
        g.Link(press, gate);
        g.Link(gate, release);
        g.Link(release, IncrementCounter(g, true));
        g.Print(fork, "retry", MT.FailedPinName);
        CheckWait(g, seq, true, FlowSpec.Path(1));
    }

    [TestMethod]
    public void PeerFailureCanInterruptBetweenOpenAndClose()
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 2;
        var fork = g.Add(MultiThread);
        var seq = g.Flow(Sequence);
        seq.AddDynamicPin();
        var gate = g.Flow(Gate, ("closed","True"));
        var key = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        key.TriggerCount = 0;
        g.Link(g.Start, loop);
        g.Link(loop, fork, FlowSemantics.Body);
        g.Link(fork, seq, MT.ThreadOutputPinName(1));
        g.Link(seq, gate, FlowSpec.Path(0));
        g.Link(seq, gate, FlowSpec.Path(1), "exec_open");
        g.Link(seq, gate, FlowSpec.Path(2), "exec_close");
        g.Link(gate, key);
        g.Link(fork, IncrementCounter(g, true), MT.ThreadOutputPinName(2));
        g.Print(fork, "retry", MT.FailedPinName);
        // The first and final gate state are both closed. A peer can fail
        // after Open but before Close, so neither endpoint alone is sound.
        AssertRegistration(g, true);
    }

    private static BlueprintGraph WhileGraph(string mode)
    {
        var g = new BlueprintGraph();
        var loop = (WhileLoopNodeViewModel)g.Add(WhileLoop);
        loop.LoopMode = WhileLoopMode.Infinite;
        g.Link(g.Start, loop);
        var action = Input(g, PressReleaseMode.Click);
        switch (mode)
        {
            case "flip":
            case "multi":
            case "once":
                var gate = mode == "multi" ? g.Flow(MultiGate) : g.Flow(FlipFlop);
                if (mode == "once")
                {
                    var seq = g.Flow(Sequence);
                    var once = g.Flow(DoOnce);
                    g.Link(loop, seq, FlowSemantics.Body);
                    g.Link(seq, once, FlowSpec.Path(0));
                    g.Link(once, action);
                    g.Link(seq, gate, FlowSpec.Path(1));
                }
                else
                {
                    g.Link(loop, gate, FlowSemantics.Body);
                    g.Link(gate, action, mode == "multi" ? FlowSpec.Path(0) : "exec_a");
                }
                g.Link(gate, g.Add(LoopBreak), mode == "multi" ? FlowSpec.Path(1) : "exec_b");
                break;
            case "index":
            case "if":
            case "never":
                var cmp = g.Number(mode == "never" ? IntegerLess : IntegerGreaterEqual, 0, mode == "never" ? 0 : 3);
                g.Link(loop, cmp, "index", "a");
                if (mode == "if")
                {
                    var branch = g.Add(If);
                    g.Link(loop, branch, FlowSemantics.Body);
                    g.Link(cmp, branch, "value", "condition");
                    g.Link(branch, g.Add(LoopBreak), "exec_true");
                    g.Link(branch, action, "exec_false");
                }
                else
                {
                    g.Link(cmp, loop, "value", "condition");
                    g.Link(loop, action, FlowSemantics.Body);
                }
                break;
            case "switch":
                var sw = g.Flow(SwitchInteger, ("case_0", "-1"), ("case_1", "3"));
                g.Link(loop, sw, FlowSemantics.Body);
                g.Link(loop, sw, "index", "selection");
                g.Link(sw, action, "exec_default");
                g.Link(sw, g.Add(LoopBreak), FlowSpec.Path(1));
                break;
            default:
                g.Link(loop, action, FlowSemantics.Body);
                if (mode == "dynamic") g.Link(Read(g, "exit", PinKind.Boolean, "True"), loop, "value", "condition");
                break;
        }
        g.Print(loop, "done", FlowSemantics.Completed);
        return g;
    }

    [TestMethod]
    [DataRow("flip", 1)]
    [DataRow("multi", 1)]
    [DataRow("once", 1)]
    [DataRow("index", 3)]
    [DataRow("if", 3)]
    [DataRow("switch", 3)]
    public async Task ProvedWhileExecutesAllPassesBeforeCompletion(string mode, int clicks)
    {
        var g = WhileGraph(mode);
        AssertRegistration(g, false);
        var result = await Hotkey(g);
        Assert.AreEqual(clicks, result.Clicks);
        Assert.IsTrue(result.Completed);
        Assert.IsFalse(result.Protected);
    }

    [TestMethod]
    [DataRow("always")]
    [DataRow("dynamic")]
    [DataRow("never")]
    public void NeverAssumeAnUnprovedWhileIsFinite(string mode) =>
        AssertRegistration(WhileGraph(mode), true);

    [TestMethod]
    public async Task AReplacementPlanCannotBorrowTheFirstPlansBound()
    {
        var result = await Hotkey(WhileGraph("index"), WhileGraph("always"));
        Assert.IsTrue(result.Protected);
        Assert.IsFalse(result.Completed);
        Assert.AreEqual(1, result.Clicks);
    }

    private static async Task<(int Clicks, bool Completed, bool Protected)> Hotkey(BlueprintGraph g,
        BlueprintGraph? replacement = null)
    {
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        var model = GraphWorkspaceReadModel.Create([asset]);
        var device = new Probe();
        var journal = new ExecutionJournal();
        var runtime = device.Executor(journal);
        var messages = new List<string>();
        using var manager = new ScriptRunManager((_, _) => Task.FromResult<GraphWorkspaceReadModel?>(model),
            (_, compiled, ct) =>
            {
                var plan = compiled.ConfiguredPlan(asset.Id);
                var actual = replacement?.Reload() ?? plan.MainPlan!;
                return Task.Run(() => runtime.Execute(actual, ".", plan.AssetLibrary!, ct), ct);
            }, messages.Add);
        try { await manager.StartFromHotkeyAsync(asset).WaitAsync(TimeSpan.FromSeconds(3)); }
        finally { manager.StopAll(ScriptRunStopReason.Toolbar); }
        return (device.Clicks.Count, journal.Snapshot().Any(r => r.Message == "已输出：done"),
            messages.Any(s => s.Contains("输入保护")));
    }
}
