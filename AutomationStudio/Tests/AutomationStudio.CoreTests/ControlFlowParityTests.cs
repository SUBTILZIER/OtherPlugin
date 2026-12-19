using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed partial class ControlFlowParityTests
{
    // Only Ctrl (or the left button) is ever held. The single click at the
    // end samples that state before run-level cleanup can hide a missed up.
    private sealed class Probe : IKeyboardAdapter, IMouseAdapter
    {
        private bool _held;
        private Point _point;
        internal List<bool> Clicks { get; } = [];

        internal GraphRuntimeExecutor Executor(ExecutionJournal? journal = null) => new(
            new RuntimeAdapters(this, this, null!, null!, null!, null!), NodeRegistry.CreateDefault()) { Journal = journal };

        private void Observe(PressReleaseMode mode)
        {
            if (mode == PressReleaseMode.Click) Clicks.Add(_held);
            else _held = mode == PressReleaseMode.Press;
        }

        public void ExecuteKey(string key, PressReleaseMode mode) => Observe(mode);
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => Observe(mode);
        public void MoveTo(Point point) => _point = point;
        public Point GetPosition() => _point;
        public void ReleaseAllKeys() => throw new InvalidOperationException("Unexpected global release");
        public void ExecuteScroll(ScrollWheelAction action, int speed, int interval, int duration, CancellationToken ct)
            => throw new InvalidOperationException("Unexpected scroll");

        internal void Replay(BlueprintGraph graph)
        {
            var executor = Executor();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = executor.Execute(graph.Reload(), ".", limit.Token);
            Assert.IsTrue(result.Success, result.Message);
        }
    }

    private static VariableNodeViewModel Read(BlueprintGraph g, string name, PinKind type, string value)
    {
        var variable = new VariableBinding(name, Type: type, Literal: value);
        VariableDefinitions.Save(g.Canvas, null, variable);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        read.Binding = variable;
        return read;
    }

    private static NodeBaseViewModel Input(BlueprintGraph g, PressReleaseMode mode, bool mouse = false)
    {
        if (mouse)
        {
            var button = (MouseClickNodeViewModel)g.Add(MouseClick);
            button.PositionX = 120;
            button.PositionY = 86;
            button.OperationMode = mode;
            return button;
        }
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = mode == PressReleaseMode.Click ? "M" : "Ctrl";
        key.OperationMode = mode;
        return key;
    }

    private static void AssertRegistration(BlueprintGraph g, bool needsStop)
    {
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        var build = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([asset]), asset.Id);
        Assert.IsTrue(build.Success, string.Join("; ", build.Issues.Select(i => i.Message)));
        var published = new PublishedWorkspace();
        published.Publish([asset]);
        var draft = ScriptHotkeyPlan.Build([asset], a => a.EditingSettings);
        var saved = ScriptHotkeyPlan.Build(published.Bindings([asset]));
        foreach (var plan in new[] { draft, saved })
        {
            Assert.AreEqual(needsStop, plan.BlockedReason(asset) != null, plan.BlockedReason(asset));
            Assert.AreEqual(needsStop ? 0 : 1, plan.Bindings.Count);
        }
        asset.RunSettings.StopHotkey = new() { Key = "F9" };
        Assert.AreEqual(2, ScriptHotkeyPlan.Build([asset]).Bindings.Count);
    }

    private static void CheckWait(BlueprintGraph g, NodeBaseViewModel parent, bool held,
        string pin = "exec_out", bool? needsStop = null)
    {
        var wait = g.Flow(WaitUntil, ("timeout_ms", "0"), ("interval_ms", "10"));
        g.Link(Read(g, "ready", PinKind.Boolean, "False"), wait, "value", "condition");
        g.Link(parent, wait, pin);
        AssertRegistration(g, needsStop ?? held);

        // Replay the same prefix on the real executor, bounding only the wait.
        // The timeout marker also proves that this continuation was reached.
        wait.SetDefault("timeout_ms", "10");
        g.Link(wait, Input(g, PressReleaseMode.Click), "exec_timeout");
        var device = new Probe();
        device.Replay(g);
        CollectionAssert.AreEqual(new[] { held }, device.Clicks);
    }

    [TestMethod]
    [DataRow("empty", false, true, true)]
    [DataRow("empty", true, true, true)]
    [DataRow("explicit", false, true, true)]
    [DataRow("both", false, false, false)]
    [DataRow("defaultTrue", false, false, true)]
    [DataRow("constantTrue", false, false, false)]
    public void EmptyAndExplicitArmsBothResumeTheSequence(string mode, bool mouse, bool held, bool needsStop)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var down = Input(g, PressReleaseMode.Press, mouse);
        var branch = g.Add(If);
        g.Link(g.Start, seq);
        g.Link(seq, down, FlowSpec.Path(0));
        g.Link(down, branch);
        NodeBaseViewModel condition = mode == "constantTrue" ? g.Tool(BooleanLiteral, "True") :
            Read(g, "branch", PinKind.Boolean, (mode == "defaultTrue").ToString());
        g.Link(condition, branch, "value", "condition");
        g.Link(branch, Input(g, PressReleaseMode.Release, mouse), "exec_true");
        if (mode == "both") g.Link(branch, Input(g, PressReleaseMode.Release, mouse), "exec_false");
        if (mode == "explicit") g.Print(branch, "skip", "exec_false");
        CheckWait(g, seq, held, FlowSpec.Path(1), needsStop);
    }

    [TestMethod]
    [DataRow(SwitchInteger, "missingDefault")]
    [DataRow(SwitchInteger, "missingCase")]
    [DataRow(SwitchInteger, "all")]
    [DataRow(SwitchString, "missingDefault")]
    [DataRow(SwitchString, "missingCase")]
    [DataRow(SwitchString, "all")]
    public void SwitchMustCheckEveryPossibleExit(NodeKind kind, string wiring)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var down = Input(g, PressReleaseMode.Press);
        var branch = g.Flow(kind, ("case_0", "0"), ("case_1", "1"));
        var choice = Read(g, "choice", kind == SwitchInteger ? PinKind.Integer : PinKind.String,
            wiring == "missingCase" ? "1" : "9");
        g.Link(g.Start, seq);
        g.Link(seq, down, FlowSpec.Path(0));
        g.Link(down, branch);
        g.Link(choice, branch, "value", "selection");
        g.Link(branch, Input(g, PressReleaseMode.Release), FlowSpec.Path(0));
        if (wiring != "missingCase") g.Link(branch, Input(g, PressReleaseMode.Release), FlowSpec.Path(1));
        if (wiring != "missingDefault") g.Link(branch, Input(g, PressReleaseMode.Release), "exec_default");
        CheckWait(g, seq, wiring != "all", FlowSpec.Path(1));
    }

    [TestMethod]
    [DataRow("normal", false)]
    [DataRow("break", false)]
    [DataRow("continue", false)]
    [DataRow("break", true)]
    [DataRow("continue", true)]
    public void LoopSignalSkipsRemainingSequenceSteps(string signal, bool nested)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 1;
        var seq = g.Flow(Sequence);
        var down = Input(g, PressReleaseMode.Press);
        g.Link(g.Start, loop);
        g.Link(loop, seq, "exec_loop_body");
        if (nested)
        {
            var inner = g.Flow(Sequence);
            g.Link(seq, inner, FlowSpec.Path(0));
            g.Link(inner, down, FlowSpec.Path(0));
            g.Link(inner, Input(g, PressReleaseMode.Release), FlowSpec.Path(1));
        }
        else g.Link(seq, down, FlowSpec.Path(0));
        if (signal != "normal") g.Link(down, g.Add(signal == "break" ? LoopBreak : LoopContinue));
        g.Link(seq, Input(g, PressReleaseMode.Release), FlowSpec.Path(1));
        CheckWait(g, loop, signal != "normal", "exec_completed");
    }

    [TestMethod]
    [DataRow(Gate, false)]
    [DataRow(Gate, true)]
    [DataRow(DoOnce, false)]
    [DataRow(DoOnce, true)]
    [DataRow(DoN, false)]
    [DataRow(DoN, true)]
    [DataRow(FlipFlop, false)]
    [DataRow(FlipFlop, true)]
    [DataRow(MultiGate, false)]
    [DataRow(MultiGate, true)]
    public void SecondVisitUsesStateLeftByFirstVisit(NodeKind kind, bool reopen)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var gate = kind switch
        {
            DoN => g.Flow(kind, ("limit", "1")),
            DoOnce or Gate => g.Flow(kind, ("closed", "False")),
            _ => g.Flow(kind)
        };
        g.Link(g.Start, seq);
        g.Link(seq, gate, FlowSpec.Path(0), kind == Gate ? "exec_close" : "exec_in");
        if (reopen)
        {
            Assert.IsTrue(seq.AddDynamicPin());
            g.Link(seq, gate, FlowSpec.Path(1), kind == Gate ? "exec_open" : "exec_reset");
        }
        var down = Input(g, PressReleaseMode.Press);
        g.Link(seq, down, FlowSpec.Path(reopen ? 2 : 1));
        g.Link(down, gate);
        // FlipFlop and MultiGate only release on the first output. The
        // second (unwired) output returns to the caller without a release.
        string output = kind switch { FlipFlop => "exec_a", MultiGate => FlowSpec.Path(0), _ => "exec_out" };
        g.Link(gate, Input(g, PressReleaseMode.Release), output);
        CheckWait(g, seq, !reopen);
    }

    [TestMethod]
    [DataRow("openFirst", true)]
    [DataRow("openLast", false)]
    [DataRow("closeFirst", false)]
    [DataRow("toggleTwice", false)]
    [DataRow("resetFirst", true)]
    [DataRow("resetLast", false)]
    public void GateCommandsOnlyAffectFutureEntries(string mode, bool passes)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        bool once = mode is "resetFirst" or "resetLast";
        var gate = g.Flow(once ? DoOnce : Gate, ("closed", (mode != "closeFirst").ToString()));
        g.Link(g.Start, seq);
        if (mode == "toggleTwice")
        {
            Assert.IsTrue(seq.AddDynamicPin());
            g.Link(seq, gate, FlowSpec.Path(0), "exec_toggle");
            g.Link(seq, gate, FlowSpec.Path(1), "exec_toggle");
            g.Link(seq, gate, FlowSpec.Path(2));
        }
        else
        {
            int index = mode is "openLast" or "resetLast" ? 1 : 0;
            string command = once ? "exec_reset" : mode == "closeFirst" ? "exec_close" : "exec_open";
            g.Link(seq, gate, FlowSpec.Path(index), command);
            g.Link(seq, gate, FlowSpec.Path(1 - index));
        }
        var click = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        click.TriggerCount = 0;
        g.Link(gate, click);
        AssertRegistration(g, passes);
        click.TriggerCount = 1;
        var device = new Probe();
        device.Replay(g);
        Assert.AreEqual(passes ? 1 : 0, device.Clicks.Count);
    }

    [TestMethod]
    [DataRow(ForRange, false)]
    [DataRow(ForRange, true)]
    [DataRow(ForEachLoop, false)]
    [DataRow(ForEachLoop, true)]
    public void EmptyIndexedLoopDoesNotReleaseAnInheritedHold(NodeKind kind, bool empty)
    {
        var g = new BlueprintGraph();
        var press = Input(g, PressReleaseMode.Press);
        var loop = (IterationNodeViewModel)g.Add(kind);
        if (kind == ForRange)
        {
            loop.SetBound("first_index", 5);
            loop.SetBound("last_index", empty ? 4 : 5);
            loop.SetBound("step", 1);
        }
        else loop.Items = empty ? "[]" : "[\"one\"]";
        g.Link(g.Start, press);
        g.Link(press, loop);
        g.Link(loop, Input(g, PressReleaseMode.Release), "exec_loop_body");
        CheckWait(g, loop, empty, FlowSemantics.Completed);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(20)]
    [DataRow(21)]
    public void FlipFlopAndHeldKeysSurviveLoopBackEdges(int count)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = count;
        var flip = g.Flow(FlipFlop);
        g.Link(g.Start, loop);
        g.Link(loop, flip, FlowSemantics.Body);
        g.Link(flip, Input(g, PressReleaseMode.Press), "exec_a");
        g.Link(flip, Input(g, PressReleaseMode.Release), "exec_b");
        CheckWait(g, loop, count % 2 == 1, FlowSemantics.Completed);
    }

    [TestMethod]
    public void AnIdleWorkerDoesNotUndoAnotherWorkersRelease()
    {
        var g = new BlueprintGraph();
        var press = Input(g, PressReleaseMode.Press);
        var fork = g.Add(MultiThread);
        g.Link(g.Start, press);
        g.Link(press, fork);
        g.Print(fork, "peer", MT.ThreadOutputPinName(1));
        g.Link(fork, Input(g, PressReleaseMode.Release), MT.ThreadOutputPinName(2));
        CheckWait(g, fork, false, MT.CompletedPinName);
    }

    [TestMethod]
    [DataRow("parallel", false)]
    [DataRow("parallelDisabledUp", true)]
    [DataRow("onePass", false)]
    [DataRow("skipBody", true)]
    [DataRow("sequence", false)]
    public void CompletionInheritsOnlyReachableHolds(string mode, bool held)
    {
        var g = new BlueprintGraph();
        var down = Input(g, PressReleaseMode.Press);
        var release = Input(g, PressReleaseMode.Release);
        g.Link(g.Start, down);
        if (mode == "sequence")
        {
            var seq = g.Flow(Sequence);
            g.Link(down, seq);
            g.Link(seq, release, FlowSpec.Path(0));
            CheckWait(g, seq, held);
        }
        else if (mode is "parallel" or "parallelDisabledUp")
        {
            var fork = g.Add(MultiThread);
            g.Link(down, fork);
            release.Disabled = mode == "parallelDisabledUp";
            g.Link(fork, release, MT.ThreadOutputPinName(1));
            CheckWait(g, fork, held, MT.CompletedPinName);
        }
        else
        {
            var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
            loop.LoopCount = 1;
            loop.EndConditionValue = mode == "skipBody";
            g.Link(down, loop);
            g.Link(loop, release, "exec_loop_body");
            CheckWait(g, loop, held, "exec_completed");
        }
    }
}
