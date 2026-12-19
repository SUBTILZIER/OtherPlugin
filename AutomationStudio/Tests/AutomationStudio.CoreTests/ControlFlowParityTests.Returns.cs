using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

public sealed partial class ControlFlowParityTests
{
    private static ToDoNodeViewModel ReturnJump(BlueprintGraph g, NodeBaseViewModel target)
    {
        var jump = (ToDoNodeViewModel)g.Add(ToDo);
        jump.TargetNodeId = target.Id;
        jump.TargetNodeTitle = target.Title;
        jump.TargetNodeNumber = target.NodeNumber;
        jump.ReturnAfterTarget = true;
        return jump;
    }

    // Returning to the source ends the whole target, not just one inner path.
    // An ordinary end without reaching the source must keep all continuations.
    [TestMethod]
    [DataRow(ForLoop, false)]
    [DataRow(ForLoop, true)]
    [DataRow(ForEachLoop, false)]
    [DataRow(ForEachLoop, true)]
    [DataRow(ForRange, false)]
    [DataRow(ForRange, true)]
    [DataRow(WhileLoop, true)]
    [DataRow(MultiThread, false)]
    [DataRow(MultiThread, true)]
    public void ReturnJumpSurvivesAnInterveningSequenceAndInnerFrame(NodeKind kind, bool reachesSource)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var jump = ReturnJump(g, seq);
        var action = (KeyboardNodeViewModel)Input(g, PressReleaseMode.Click);
        action.TriggerCount = 0;
        var frame = g.Add(kind);
        g.Link(g.Start, jump);
        g.Print(jump, "arrived");
        g.Link(seq, frame, FlowSpec.Path(0));
        g.Link(seq, action, FlowSpec.Path(1));
        if (frame is ForLoopNodeViewModel loop) loop.LoopCount = 3;
        if (frame is WhileLoopNodeViewModel forever) forever.LoopMode = WhileLoopMode.Infinite;
        if (frame is IterationNodeViewModel indexed)
        {
            if (kind == ForEachLoop) indexed.Items = "[\"a\",\"b\",\"c\"]";
            else
            {
                indexed.SetBound("first_index", 3);
                indexed.SetBound("last_index", 1);
                indexed.SetBound("step", -1);
            }
        }
        if (kind == MultiThread) g.Print(frame, "worker", MT.ThreadOutputPinName(1));
        else g.Print(frame, "finished", FlowSemantics.Completed);
        var tail = g.Print(frame, "body", kind == MultiThread ? MT.CompletedPinName : FlowSemantics.Body);
        if (reachesSource) g.Link(tail, jump);

        AssertRegistration(g, !reachesSource);
        action.TriggerCount = 1;
        var probe = new Probe();
        var journal = new ExecutionJournal();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var result = probe.Executor(journal).Execute(g.Reload(), ".", stop.Token);
        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual(reachesSource ? 0 : 1, probe.Clicks.Count);
        var rows = journal.Snapshot();
        Assert.AreEqual(1, rows.Count(row => row.NodeId == jump.Id));
        Assert.AreEqual(1, rows.Count(row => row.Message == "已输出：arrived"));
        Assert.AreEqual(reachesSource || kind == MultiThread ? 1 : 3, rows.Count(row => row.Message == "已输出：body"));
        if (kind == MultiThread) return;
        Assert.AreEqual(reachesSource ? 0 : 1, rows.Count(row => row.Message == "已输出：finished"));
        Assert.AreEqual(reachesSource ? LoopExitReason.JumpReturn : LoopExitReason.Exhausted,
            rows.Single(row => row.NodeId == frame.Id).LoopExit);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NestedJumpRestoresTheParentAndStillRejectsTrueRecursion(bool recursive)
    {
        var g = new BlueprintGraph();
        var outerTarget = (PrintLogNodeViewModel)g.Add(PrintLog);
        outerTarget.Message = "outer";
        var outer = ReturnJump(g, outerTarget);
        var innerTarget = (PrintLogNodeViewModel)g.Add(PrintLog);
        innerTarget.Message = "inner";
        var inner = ReturnJump(g, innerTarget);
        g.Link(g.Start, outer);
        g.Link(outerTarget, inner);
        g.Link(innerTarget, recursive ? outer : inner);
        g.Link(inner, outer);
        g.Print(outer, "arrived");
        var journal = new ExecutionJournal();
        var result = new Probe().Executor(journal).Execute(g.Reload(), ".");
        Assert.AreEqual(!recursive, result.Success);
        if (recursive) Assert.IsEmpty(journal.Snapshot(), "Detect a return cycle before running the target.");
        if (recursive) StringAssert.Contains(result.Message, "返回跳转环路");
        Assert.AreEqual(recursive ? 0 : 1, journal.Snapshot().Count(row => row.Message == "已输出：arrived"));
    }
}
