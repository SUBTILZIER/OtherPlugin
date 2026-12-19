using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class CodePreviewParityTests
{
    private static string Preview(GraphExecutionPlan plan)
    {
        var code = new FinalCodePreviewGenerator().Generate(plan, "test", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        return code.Text;
    }

    private static string Replay(GraphExecutionPlan plan, bool success = true)
    {
        var journal = new ExecutionJournal();
        // There is intentionally no adapter capable of sending a real action.
        var engine = new GraphRuntimeExecutor(new RuntimeAdapters(null!, null!, null!, null!, null!, null!),
            NodeRegistry.CreateDefault()) { Journal = journal };
        using var timeout = new CancellationTokenSource(3000);
        var result = engine.Execute(plan, ".", timeout.Token);
        Assert.AreEqual(success, result.Success, result.Message);
        return string.Join("|", journal.Snapshot().Select(row => row.Message));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void ToDoWiresOverrideThePickerAndPreserveReturnSemantics(bool returns, bool dynamic)
    {
        var g = new BlueprintGraph();
        var jump = (ToDoNodeViewModel)g.Add(ToDo);
        var target = (PrintLogNodeViewModel)g.Add(PrintLog);
        target.Title = "目标";
        target.Message = "hit";
        jump.TargetNodeTitle = "旧名";
        jump.TargetNodeNumber = "N777";
        jump.ReturnAfterTarget = returns;
        g.Link(g.Start, jump);
        if (dynamic)
        {
            var binding = new VariableBinding("目标名称", Type: PinKind.String, Literal: target.Title);
            VariableDefinitions.Save(g.Canvas, null, binding);
            var read = (VariableNodeViewModel)g.Add(GetVariable);
            read.Binding = binding;
            g.Link(read, jump, "value", "target_title");
        }
        else g.Link(g.Tool(TextLiteral, target.Title), jump, "value", "target_title");
        g.Link(g.Tool(TextLiteral, target.NodeNumber), jump, "value", "target_number");
        if (returns)
        {
            g.Link(target, jump);
            g.Print(jump, "resume");
        }

        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        script.EventGraphs.Add(main);
        var model = GraphWorkspaceReadModel.Create([script]);
        var preview = new FinalCodePreviewService().Generate(model, script.Id, main.Id);
        Assert.IsNull(preview.ErrorMessage);
        var code = preview.Text;
        Assert.IsFalse(code.Contains("旧名") || code.Contains("N777") || code.Contains("reenter("));
        StringAssert.Contains(code, returns ? "call_target(" : "goto_target(");
        StringAssert.Contains(code, dynamic ? "title: Local.目标名称" : "print(\"hit\")");
        Assert.AreEqual(returns && !dynamic, code.Contains("return_to("));
        Assert.AreEqual(returns, code.Contains("print(\"resume\")"));
        var trace = Replay(g.Reload());
        StringAssert.Contains(trace, "已输出：hit");
        Assert.AreEqual(returns, trace.Contains("已输出：resume"));
    }

    [TestMethod]
    [DataRow(Gate, "exec_close", ".close()", "已关闭")]
    [DataRow(Gate, "exec_toggle", ".toggle()", "已关闭")]
    [DataRow(DoOnce, "exec_reset", ".reset()", "已重置")]
    public void ReenteringAControlPortIsNotAnExecutionCycle(NodeKind kind, string input, string op, string message)
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(kind, ("closed", "False"));
        g.Link(g.Start, gate);
        g.Link(g.Print(gate, "passed"), gate, "exec_out", input);
        var plan = g.Reload();
        StringAssert.Contains(Preview(plan), gate.NodeNumber + op);
        StringAssert.Contains(Replay(plan), message);
    }

    [TestMethod]
    [DataRow(BooleanAnd, "((true OR false) AND false)")]
    [DataRow(BooleanNot, "(NOT (false OR true))")]
    public void BooleanGroupingMatchesSingleNodeCalculation(NodeKind parent, string expected)
    {
        var g = new BlueprintGraph();
        var either = (CommonNodeViewModel)g.Add(BooleanOr);
        var outer = (CommonNodeViewModel)g.Add(parent);
        either.SetVariadicInputDefault("left", (parent == BooleanAnd).ToString());
        either.SetVariadicInputDefault("right", (parent == BooleanNot).ToString());
        if (parent == BooleanAnd) outer.SetVariadicInputDefault("right", "False");
        g.Link(either, outer, "result", parent == BooleanNot ? "value" : "left");
        g.Link(outer, g.Print(g.Start, ""), "result", "message");
        var plan = g.Reload();
        Assert.AreEqual(false, GraphRuntimeExecutor.PreviewTool(plan, outer.Id, default)["result"]);
        StringAssert.Contains(Replay(plan), "已输出：False");
        StringAssert.Contains(Preview(plan), expected);
    }

    [TestMethod]
    [DataRow(MouseClick)]
    [DataRow(MouseMove)]
    [DataRow(Keyboard)]
    [DataRow(KeyChord)]
    [DataRow(StartProgram)]
    public void BlankTargetsAreSkippedNotInvented(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var action = g.Add(kind);
        if (action is InputNodeBase input) input.TriggerCount = 0;
        if (action is KeyboardNodeViewModel key) key.Key = "";
        if (action is KeyChordNodeViewModel chord) chord.Chord = "";
        g.Link(g.Start, action);
        g.Print(action, "after");
        var plan = g.Reload();
        var code = Preview(plan);
        StringAssert.Contains(code, "skip(reason:");
        Assert.IsFalse(code.Contains("960, 540") || code.Contains("repeat_forever("));
        StringAssert.Contains(code, "print(\"after\")");
        StringAssert.Contains(Replay(plan), "已输出：after");
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(false, 2)]
    [DataRow(true, 0)]
    [DataRow(true, 2)]
    public void ContinuousTriggersCannotFallThroughAsNormalCompletion(bool scroll, int count)
    {
        var g = new BlueprintGraph();
        var node = g.Add(scroll ? ScrollWheel : Keyboard);
        if (node is KeyboardNodeViewModel k)
        {
            k.TriggerCount = count;
            k.TriggerIntervalMs = 50;
            k.Key = "Q";
        }
        if (node is ScrollWheelNodeViewModel wheel)
        {
            wheel.ScrollInterval = 50;
            wheel.ScrollDuration = count * 100;
        }
        g.Link(g.Start, node);
        g.Print(node, "after");
        string code = Preview(g.Reload());
        StringAssert.Contains(code, count == 0 ? "repeat_forever(interval: 50ms)" :
            scroll ? "interval_ms: 50, duration_ms: 200" : "repeat(2, interval: 50ms)");
        Assert.AreEqual(count != 0, code.Contains("print(\"after\")"));
        node.Disabled = true;
        var disabled = g.Reload();
        var skipped = Preview(disabled);
        Assert.IsTrue(skipped.Contains("已禁用") && !skipped.Contains("repeat_forever"));
        StringAssert.Contains(Replay(disabled), "已输出：after");
    }

    [TestMethod]
    [DataRow(true, 2)]
    [DataRow(false, 2)]
    [DataRow(false, 4)]
    public void WhileSeparatesAbortingAtTheLimitFromReturningTheLastCompletedIndex(bool unlimited, int limit)
    {
        var g = new BlueprintGraph();
        var loop = (WhileLoopNodeViewModel)g.Add(WhileLoop);
        loop.LoopMode = unlimited ? WhileLoopMode.Infinite : WhileLoopMode.Finite;
        loop.MaxIterations = limit;
        g.Link(g.Start, loop);
        var cmp = g.Number(IntegerGreaterEqual, 0, 2);
        g.Link(loop, cmp, "index", "a");
        g.Link(cmp, loop, "value", "condition");
        g.Print(loop, "body", FlowSemantics.Body);
        g.Link(loop, g.Print(loop, "", FlowSemantics.Completed), "index", "message");
        var plan = g.Reload();
        bool failed = !unlimited && limit == 2;
        string trace = Replay(plan, !failed);
        Assert.AreEqual(!failed, trace.Contains("已输出：1"));
        string code = Preview(plan);
        Assert.AreEqual(!unlimited, code.Contains("on_limit: fail"));
        StringAssert.Contains(code, "index: " + loop.NodeNumber + ".index");
        StringAssert.Contains(code, "last_executed_or_unset()");
    }

    [TestMethod]
    public void WaitReevaluatesItsConditionAndPublishesTheJoinResultByNode()
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var wait = g.Flow(WaitUntil, ("timeout_ms", "80"), ("interval_ms", "200"));
        g.Link(g.Start, fork);
        g.Link(fork, wait, MT.ThreadOutputPinName(1));
        var stream = g.Number(StreamInteger, 1, 10, 42);
        var cmp = g.Number(IntegerGreaterEqual, 0, 5);
        g.Link(stream, cmp, "value", "a");
        g.Link(cmp, wait, "value", "condition");
        g.Print(wait, "timeout", FlowSemantics.Wait(false));
        g.Link(fork, g.Print(fork, "", MT.CompletedPinName), "result", "message");
        var plan = g.Reload();
        string code = Preview(plan);
        StringAssert.Contains(code, "condition: () =>");
        StringAssert.Contains(code, fork.NodeNumber + ".result = parallel_wait_all");
        StringAssert.Contains(code, "fail_parallel()");
        var trace = Replay(plan);
        StringAssert.Contains(trace, "已输出：timeout");
        StringAssert.Contains(trace, "已输出：True");
    }
}