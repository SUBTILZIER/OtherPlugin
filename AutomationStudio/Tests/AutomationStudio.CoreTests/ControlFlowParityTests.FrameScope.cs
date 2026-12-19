using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

public sealed partial class ControlFlowParityTests
{
    [TestMethod]
    [DataRow("title", true)]
    [DataRow("number", true)]
    [DataRow("title", false)]
    [DataRow("number", false)]
    public void DynamicJumpPreservesTheOtherKnownDimension(string dynamic, bool returns)
    {
        var g = new BlueprintGraph();
        var done = (PrintLogNodeViewModel)g.Add(PrintLog);
        done.Message = "entry";
        done.Title = "go";
        var jump = ReturnJump(g, done);
        jump.ReturnAfterTarget = returns;
        g.Link(g.Start, jump);
        var value = dynamic == "title" ? done.Title : done.NodeNumber;
        g.Link(Read(g, "target", PinKind.String, value), jump, "value", "target_" + dynamic);
        var orphan = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        orphan.TriggerCount = 0;
        var gate = g.Flow(Gate, ("closed", "False"));
        g.Link(orphan, gate);
        g.Link(gate, orphan);
        AssertRegistration(g, false);
        var probe = new Probe();
        probe.Replay(g);
        Assert.IsEmpty(probe.Clicks);
    }

    [TestMethod]
    [DataRow("fixed-title")]
    [DataRow("fixed-number")]
    [DataRow("blank-title")]
    [DataRow("blank-number")]
    [DataRow("wired-missing")]
    public async Task RejectImpossibleJumpBeforeAnyEarlierInput(string mode)
    {
        var g = new BlueprintGraph();
        var first = Input(g, PressReleaseMode.Click);
        var target = (PrintLogNodeViewModel)g.Add(PrintLog);
        target.Title = "result";
        var jump = ReturnJump(g, target);
        g.Link(g.Start, first);
        g.Link(first, jump);
        if (mode.EndsWith("title", StringComparison.Ordinal))
        {
            jump.TargetNodeTitle = mode == "fixed-title" ? "no such node" : "";
            g.Link(Read(g, "id", PinKind.String, target.NodeNumber), jump, "value", "target_number");
        }
        else
        {
            g.Link(Read(g, "name", PinKind.String, target.Title), jump, "value", "target_title");
            if (mode == "wired-missing") g.Link(g.Tool(TextLiteral, " N999 "), jump, "value", "target_number");
            else jump.TargetNodeNumber = mode == "fixed-number" ? "N999" : "";
        }
        var check = new GraphValidator().Validate(g.Reload(false));
        Assert.IsTrue(check.Issues.Any(i => i.Severity == GraphValidationSeverity.Error && i.NodeId == jump.Id));
        Assert.AreEqual(0, (await Hotkey(g)).Clicks);
    }

    [TestMethod]
    public void MultipleDynamicTitlesDoNotShareTheFirstNumberFilter()
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        g.Link(g.Start, seq);
        var first = (PrintLogNodeViewModel)g.Add(PrintLog);
        first.Message = "safe";
        var repeated = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        repeated.TriggerCount = 0;
        var variable = Read(g, "name", PinKind.String, first.Title);
        var a = ReturnJump(g, first);
        var b = ReturnJump(g, repeated);
        g.Link(variable, a, "value", "target_title");
        g.Link(variable, b, "value", "target_title");
        g.Link(seq, a, FlowSpec.Path(0));
        g.Link(seq, b, FlowSpec.Path(1));
        AssertRegistration(g, true);
    }

    [TestMethod]
    [DataRow("break")]
    [DataRow("continue")]
    [DataRow("jump")]
    [DataRow("back")]
    public async Task CountInputOnTheEdgeThatActuallySendsIt(string path)
    {
        var g = new BlueprintGraph();
        var flag = Read(g, "ready", PinKind.Boolean, "False");
        var set = (VariableNodeViewModel)g.Add(SetVariable);
        set.Binding = flag.Binding with { Literal = "True" };
        var branch = g.Add(If);
        g.Link(flag, branch, "value", "condition");
        var key = Input(g, PressReleaseMode.Click);
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 1;
        g.Link(g.Start, loop);
        g.Print(loop, "done", FlowSemantics.Completed);
        var stop = g.Add(path == "continue" ? LoopContinue : LoopBreak);
        if (path == "jump")
        {
            var anchor = (PrintLogNodeViewModel)g.Add(PrintLog);
            anchor.Message = "call";
            var jump = ReturnJump(g, anchor);
            g.Link(loop, jump, FlowSemantics.Body);
            g.Link(anchor, branch);
            g.Link(jump, set);
            g.Link(set, jump);
        }
        else
        {
            var seq = g.Flow(Sequence);
            g.Link(loop, seq, FlowSemantics.Body);
            g.Link(seq, branch, FlowSpec.Path(0));
            g.Link(seq, path == "back" ? key : set, FlowSpec.Path(1));
            var gate = g.Flow(Gate, ("closed", "False"));
            g.Link(seq, gate);
            g.Link(gate, seq);
        }
        if (path == "back")
        {
            g.Link(branch, stop, "exec_true");
            g.Link(key, set);
        }
        else
        {
            g.Link(branch, key, "exec_true");
            g.Link(key, stop);
        }
        AssertRegistration(g, path == "back");
        var result = await Hotkey(g);
        Assert.AreEqual(path != "back", result.Completed);
        Assert.AreEqual(path == "back" ? 0 : 1, result.Clicks);
    }

    [TestMethod]
    [DataRow(Sequence)]
    [DataRow(ForLoop)]
    [DataRow(ForRange)]
    [DataRow(ForEachLoop)]
    [DataRow(WhileLoop)]
    public async Task CannotReenterAnActiveBlockEvenThroughDoOnce(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var initial = Input(g, PressReleaseMode.Click);
        var block = g.Add(kind);
        if (block is IterationNodeViewModel each && kind == ForEachLoop) each.Items = "[\"x\"]";
        var once = g.Flow(DoOnce);
        g.Link(g.Start, initial);
        g.Link(initial, block);
        g.Link(block, once, kind == Sequence ? FlowSpec.Path(0) : FlowSemantics.Body);
        g.Link(once, block);
        var response = await Hotkey(g);
        Assert.AreEqual(0, response.Clicks);
        var probe = new Probe();
        var result = probe.Executor().Execute(g.Reload(false), ".");
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "重复进入");
        Assert.IsEmpty(probe.Clicks);
    }

    [TestMethod]
    [DataRow(Sequence)]
    [DataRow(ForLoop)]
    public async Task AnUnwoundBlockMayBeEnteredAgain(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var block = g.Add(kind);
        var once = g.Flow(DoOnce);
        var key = Input(g, PressReleaseMode.Click);
        g.Link(g.Start, block);
        g.Print(block, "done", kind == Sequence ? FlowSpec.Path(0) : FlowSemantics.Body);
        g.Link(block, once, kind == Sequence ? FlowSemantics.Out : FlowSemantics.Completed);
        g.Link(once, key);
        g.Link(key, block);
        AssertRegistration(g, false);
        var result = await Hotkey(g);
        Assert.IsTrue(result.Completed);
        Assert.AreEqual(1, result.Clicks);
        Assert.IsFalse(result.Protected);
    }
}
