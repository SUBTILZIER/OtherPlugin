using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class TraceValueTests
{
    private static GraphRuntimeNode Range(string id, double min, double max, NodeKind kind = NodeKind.RandomInteger)
    {
        var node = new NumberNodeViewModel(id, NumericCatalog.Find(kind)!,
            new Dictionary<string, double> { ["min"] = min, ["max"] = max });
        return NodeSerializer.ToRuntimeNode(node);
    }

    private static GraphRuntimeConnection Exec(string from, string to, string pin = "exec_out") =>
        new(from, pin, PinKind.Execution, to, "exec_in", PinKind.Execution);

    private static ExecutionStep[] Run(GraphExecutionPlan plan, GraphExecutionPlan? function = null)
    {
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        var functions = new Dictionary<string, GraphExecutionPlan>();
        if (function is not null) functions.Add(function.GraphId, function);
        var result = executor.Execute(plan, ".", new(functions, new Dictionary<string, RuntimeCustomEventTarget>()),
            default, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        return journal.Snapshot();
    }

    [TestMethod]
    public void NestedActionsDoNotOverwriteParentInputsOrReportTheLastChildAsALoopSource()
    {
        var plan = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("s", "开始"), GraphRuntimeNode.ForForLoop("f", "循环", 8, false),
            Range("count", 3, 3), Range("val", .2, .4, NodeKind.RandomFloat),
            GraphRuntimeNode.ForPrintLog("p", "打印", "")
        ], [
            Exec("s", "f"), Exec("f", "p", "exec_loop_body"),
            new("count", "value", PinKind.Integer, "f", "loop_count", PinKind.Integer),
            new("val", "value", PinKind.Float, "p", "message", PinKind.String)
        ]);
        var rows = Run(plan);
        var loop = rows.Single(r => r.NodeId == "f").Values!;
        Assert.AreEqual("3", loop.Inputs["loop_count"]);
        Assert.AreEqual("3", loop.MathValues!["count"]);
        Assert.AreEqual("2", loop.Outputs["index"]);
        Assert.IsFalse(loop.MathValues.ContainsKey("val"));
        var children = rows.Where(row => row.NodeId == "p").ToList();
        Assert.HasCount(3, children);
        foreach (var row in children)
            Assert.AreEqual(row.Values!.Inputs["message"], row.Values.MathValues!["val"]);
    }

    [TestMethod]
    public void SharedPureSourceInParallelBranchesDoesNotCauseAMergeConflict()
    {
        var plan = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("s", "开始"), GraphRuntimeNode.ForMultiThread("m", "分支", 2),
            Range("sample", -100, 100, NodeKind.RandomFloat),
            GraphRuntimeNode.ForPrintLog("a", "甲", ""), GraphRuntimeNode.ForPrintLog("b", "乙", ""),
            GraphRuntimeNode.ForPrintLog("end", "完成", "已合并")
        ], [
            Exec("s", "m"), Exec("m", "a", "exec_thread_1"), Exec("m", "b", "exec_thread_2"),
            Exec("m", "end", "exec_completed"),
            new("sample", "value", PinKind.Float, "a", "message", PinKind.String),
            new("sample", "value", PinKind.Float, "b", "message", PinKind.String)
        ]);
        var steps = Run(plan);
        Assert.HasCount(5, steps);
        Assert.AreEqual("end", steps.Last().NodeId);
        Assert.IsTrue(steps.All(s => s.State == StepState.Completed));
        foreach (var row in steps.Where(s => s.NodeId is "a" or "b"))
            Assert.AreEqual(row.Values!.MathValues!["sample"], row.Values.Inputs["message"]);
        Assert.IsNull(steps.Single(s => s.NodeId == "m").Values!.MathValues);
    }

    [TestMethod]
    public void FunctionReturnReadsExactlyTheSampleSeenInTheCallerAndTrace()
    {
        GraphParameterDefinition result = new() { Id = "n", Name = "取值", Type = GraphParameterType.Real, DefaultValue = "0" };
        var function = new GraphExecutionPlan([
            GraphRuntimeNode.ForAssetNode("in", "入口", NodeKind.FunctionEntry),
            GraphRuntimeNode.ForAssetNode("out", "返回", NodeKind.FunctionReturn, [result]),
            Range("v", -100, 100, NodeKind.RandomFloat)
        ], [Exec("in", "out"), new("v", "value", PinKind.Float, "out", "n", PinKind.Float)]) { GraphId = "number" };
        var main = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("s", "开始"),
            GraphRuntimeNode.ForFunctionCall("call", "数值", "number", outputParameters: [result]),
            GraphRuntimeNode.ForPrintLog("log", "打印", "")
        ], [Exec("s", "call"), Exec("call", "log"), new("call", "n", PinKind.Float, "log", "message", PinKind.String)]);
        var steps = Run(main, function);
        var ret = steps.Single(s => s.NodeId == "out").Values!;
        Assert.AreEqual(ret.MathValues!["v"], ret.Inputs["n"]);
        Assert.AreEqual(ret.Inputs["n"], steps.Single(s => s.NodeId == "call").Values!.Outputs["n"]);
        Assert.AreEqual(ret.Inputs["n"], steps.Last().Values!.Inputs["message"]);
    }

    [TestMethod]
    public void DisabledNodeDoesNotPresentEarlierRandomOutputAsAnInput()
    {
        var plan = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("s", "开始"), Range("v", 4, 4),
            GraphRuntimeNode.ForPrintLog("used", "打印", ""),
            GraphRuntimeNode.ForPrintLog("skipped", "禁用", "") with { Disabled = true }
        ], [Exec("s", "used"), Exec("used", "skipped"),
            new("v", "value", PinKind.Integer, "used", "message", PinKind.String),
            new("v", "value", PinKind.Integer, "skipped", "message", PinKind.String)]);
        var rows = Run(plan);
        Assert.AreEqual("4", rows[1].Values!.Inputs["message"]);
        Assert.AreEqual("未读取", rows[2].Values!.Inputs["message"]);
        Assert.IsNull(rows[2].Values!.MathValues);
    }

    [TestMethod]
    public void RunStepsCountRepeatedVisitsAndKeepTheirOrderAcrossInterleavedRuns()
    {
        var journal = new ExecutionJournal();
        var node = GraphRuntimeNode.ForStart("n", "同一节点");
        var plan = new GraphExecutionPlan([node], []);
        var a = journal.Begin("main");
        var b = journal.Begin("main");
        var first = a.Enter(plan, node);
        b.Enter(plan, node);
        var second = a.Enter(plan, node);
        a.Update(first, StepState.Paused);
        a.Exit(second, NodeExecutionResult.Ok("done"), TimeSpan.Zero);
        a.Exit(first, NodeExecutionResult.Ok("done"), TimeSpan.Zero);
        b.Enter(plan, node);
        CollectionAssert.AreEqual(new long[] { 1, 1, 2, 2 }, journal.Snapshot().Select(s => s.RunStep).ToArray());
        CollectionAssert.AreEqual(new long[] { 1, 2, 3, 4 }, journal.Snapshot().Select(s => s.Sequence).ToArray());
    }

    [TestMethod]
    public void RunStepsDoNotRestartWhenCapacityIsExceeded()
    {
        var journal = new ExecutionJournal();
        var node = GraphRuntimeNode.ForStart("n", "循环");
        var plan = new GraphExecutionPlan([node], []);
        var run = journal.Begin("main");
        for (int i = 0; i < ExecutionJournal.Capacity + 7; i++) run.Enter(plan, node);
        var steps = journal.Snapshot();
        Assert.AreEqual(8L, steps[0].RunStep);
        Assert.AreEqual(ExecutionJournal.Capacity + 7L, steps[^1].RunStep);
        Assert.AreEqual(1L, journal.Begin("main").Enter(plan, node).Value.RunStep);
    }

    [TestMethod]
    public void ClearingJournalInvalidatesOldHandlesAndPreservesMonotonicIdentity()
    {
        var journal = new ExecutionJournal();
        var node = GraphRuntimeNode.ForStart("n", "开始");
        var plan = new GraphExecutionPlan([node], []);
        var run = journal.Begin("main");
        var handle = run.Enter(plan, node);
        long sequence = handle.Value.Sequence;
        long version = journal.Version;
        run.Update(handle, StepState.Paused);
        Assert.AreEqual(sequence, handle.Value.Sequence);
        journal.Clear();
        Assert.IsTrue(journal.Version > version);
        run.Exit(handle, NodeExecutionResult.Ok("old"), TimeSpan.Zero);
        Assert.IsEmpty(journal.Snapshot());
        var next = journal.Begin("main").Enter(plan, node);
        Assert.IsTrue(next.Value.Sequence > sequence);
        Assert.IsTrue(next.Value.RunId > handle.Value.RunId);
    }
}
