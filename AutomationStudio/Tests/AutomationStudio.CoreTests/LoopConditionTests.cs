using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class LoopConditionTests
{
    // Same wires as the reported graph. Do not let the inspector or this test
    // consume the live random stream to obtain the expected samples.
    [TestMethod]
    [DataRow(42, 5)]
    [DataRow(42, 3)]
    [DataRow(42, 0)]
    [DataRow(42, 10)]
    public void SharedStream(int seed, int threshold)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 5;
        var random = g.Number(StreamInteger, 1, 10, seed);
        var compare = g.Number(IntegerGreater, 0, threshold);
        var branch = g.Add(If);
        var text = g.Tool(IntegerToText);
        var log = g.Print(branch, "", "exec_false");
        var done = g.Print(loop, "满足条件，退出", "exec_completed");
        g.Link(g.Start, loop);
        g.Link(loop, branch, "exec_loop_body");
        g.Link(random, compare, "value", "a");
        g.Link(compare, loop, "value", "end_condition");
        g.Link(compare, branch, "value", "condition");
        g.Link(random, text, "value", "input");
        g.Link(text, log, "value", "message");
        var plan = g.Reload();
        var preview = GraphRuntimeExecutor.PreviewNumbers(plan, random.Id, 5, default).Cast<int>().ToArray();
        var actual = preview.TakeWhile(x => x <= threshold).ToArray();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor { Journal = journal };
        var result = runtime.Execute(plan, ".", new(new Dictionary<string, GraphExecutionPlan>(),
            new Dictionary<string, RuntimeCustomEventTarget>()), limit.Token, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        var rows = journal.Snapshot();
        Console.WriteLine($"seed={seed}, limit={threshold}, independent preview={string.Join(",", preview)}, steps={rows.Length}");
        foreach (var row in rows)
            Console.WriteLine($"{row.RunStep} {row.Title} {row.Message} {row.Values?.MathValues?.GetValueOrDefault(random.Id)} {row.Values?.MathValues?.GetValueOrDefault(compare.Id)}");
        var branches = rows.Where(s => s.NodeId == branch.Id).ToArray();
        var prints = rows.Where(s => s.NodeId == log.Id).ToArray();
        Assert.AreEqual(actual.Length, branches.Length);
        Assert.IsTrue(branches.All(s => s.NextPin == "exec_false"), "A rejected iteration ran the loop body");
        CollectionAssert.AreEqual(actual.Select(x => x.ToString()).ToArray(), prints.Select(s => s.Values!.Inputs["message"]).ToArray());
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.AreEqual(actual[i].ToString(), branches[i].Values!.MathValues![random.Id]);
            Assert.AreEqual(actual[i].ToString(), prints[i].Values!.MathValues![random.Id]);
        }
        Assert.AreEqual(1, rows.Count(s => s.NodeId == done.Id));
        Assert.AreEqual(done.Id, rows.Last().NodeId);
        Assert.AreEqual(3 + 2 * actual.Length, rows.Length);
        var loopInfo = rows.Single(s => s.NodeId == loop.Id);
        bool stopped = actual.Length < preview.Length;
        Assert.AreEqual(stopped.ToString(), loopInfo.Values!.Inputs["end_condition"]);
        Assert.AreEqual(stopped.ToString(), loopInfo.Values.Outputs[IterationCatalog.ConditionExit]);
        var latest = DebugValues.LatestSamples(rows);
        int last = preview[Math.Min(actual.Length, preview.Length - 1)];
        Assert.AreEqual(last.ToString(), latest[random.Id].Text);
        Assert.AreEqual($"{last} > {threshold} → {stopped}", latest[compare.Id].Text);
        Assert.AreEqual(stopped, latest[compare.Id].Comparison!.Result);
        Assert.IsNull(rows.Last().Iteration);
        CollectionAssert.AreEqual(Enumerable.Range(1, actual.Length).ToArray(), branches.Select(b => b.Iteration!.Value).ToArray());
        Assert.AreEqual(stopped, loopInfo.Message.Contains("结束条件为真"));
        if (stopped) StringAssert.Contains(loopInfo.Message, $"第 {actual.Length + 1} 次");
        Assert.AreEqual(loopInfo.LoopExit.ToString(), TraceEntry.From(loopInfo, "g", "ok").LoopExit);
        if (branches.Length > 0) Assert.AreEqual(1, TraceEntry.From(branches[0], "g", "ok").Iteration);
        var code = new FinalCodePreviewGenerator().Generate(plan, "循环", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        StringAssert.Contains(code.Text, "sample_once_per_pass(");
        StringAssert.Contains(code.Text, ".condition_exit = true; break;");
    }

    [TestMethod]
    [DataRow(ForLoop)]
    [DataRow(WhileLoop)]
    [DataRow(ForRange)]
    [DataRow(ForEachLoop)]
    public void SecondCheckStopsBeforeSecondBody(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = g.Add(kind);
        if (loop is IterationNodeViewModel { IsEach: true } each) each.Items = """["a","b","c"]""";
        if (loop is IterationNodeViewModel { IsEach: false } range)
        {
            range.SetBound("first_index", 5);
            range.SetBound("last_index", 1);
            range.SetBound("step", -1);
        }
        var draw = g.Number(StreamInteger, 1, 10, 42);
        var compare = g.Number(IntegerGreaterEqual, 0, 5);
        var branch = g.Add(If);
        var route = g.Factory.CreateRerouteNode(PinKind.Integer, 50, 40);
        g.Canvas.AddNode(route);
        g.Link(g.Start, loop);
        g.Link(draw, route, "value", "in");
        g.Link(route, compare, "out", "a");
        g.Link(compare, loop, "value", kind == WhileLoop ? "condition" : "end_condition");
        g.Link(loop, branch, "exec_loop_body");
        g.Link(compare, branch, "value", "condition");
        g.Link(draw, g.Print(branch, "", "exec_false"), "value", "message");
        g.Print(branch, "wrong", "exec_true");
        var reason = g.Add(If);
        g.Link(loop, reason, "exec_completed");
        g.Link(loop, reason, IterationCatalog.ConditionExit, "condition");
        g.Print(reason, "met", "exec_true");
        g.Print(reason, "wrong", "exec_false");
        var rows = g.Run("3|met");
        Assert.HasCount(1, rows.Where(s => s.NodeId == branch.Id).ToArray());
        var record = rows.Single(s => s.NodeId == loop.Id);
        Assert.AreEqual(LoopExitReason.Condition, record.LoopExit);
        StringAssert.Contains(record.Message, "第 2 次");
        StringAssert.Contains(record.Message, "循环体执行 1 次");
        Assert.AreEqual(kind == ForRange ? "5" : "0", record.Values!.Outputs["index"]);
        Assert.AreEqual("5 >= 5 → True", DebugValues.LatestSamples(rows)[compare.Id].Text);
    }

    [TestMethod]
    [DataRow(ForLoop)]
    [DataRow(WhileLoop)]
    [DataRow(ForRange)]
    [DataRow(ForEachLoop)]
    public void ExplicitBreakIsNotAConditionExit(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = g.Add(kind);
        if (loop is IterationNodeViewModel { IsEach: true } each) each.Items = """["a","b"]""";
        g.Link(g.Start, loop);
        g.Link(loop, g.Add(LoopBreak), "exec_loop_body");
        g.Link(loop, g.Print(loop, "", "exec_completed"), IterationCatalog.ConditionExit, "message");
        var rows = g.Run("False");
        Assert.AreEqual(LoopExitReason.Break, rows[1].LoopExit);
        StringAssert.Contains(rows[1].Message, "循环体执行 1 次");
    }

    [TestMethod]
    public void EmptyArrayIsNotAnExitHitAndDoesNotReadGuard()
    {
        var g = new BlueprintGraph();
        var each = g.Add(ForEachLoop);
        g.Link(g.Start, each);
        g.Link(g.Number(StreamBoolean, 42), each, "value", "end_condition");
        g.Print(each, "wrong", "exec_loop_body");
        g.Link(each, g.Print(each, "", "exec_completed"), IterationCatalog.ConditionExit, "message");
        var steps = g.Run("False");
        Assert.AreEqual(LoopExitReason.Exhausted, steps[1].LoopExit);
        Assert.AreEqual("未读取", steps[1].Values!.Inputs["end_condition"]);
    }

    [TestMethod]
    public void NestedLoopRestoresOuterSampleAndIterationNumber()
    {
        var g = new BlueprintGraph();
        var outer = (ForLoopNodeViewModel)g.Add(ForLoop);
        var inner = (ForLoopNodeViewModel)g.Add(ForLoop);
        outer.LoopCount = inner.LoopCount = 2;
        var random = g.Number(StreamInteger, 1, 10, 42);
        g.Link(g.Start, outer);
        var before = g.Print(outer, "", "exec_loop_body");
        g.Link(before, inner);
        var inside = g.Print(inner, "", "exec_loop_body");
        var after = g.Print(inner, "", "exec_completed");
        foreach (var print in new[] { before, inside, after }) g.Link(random, print, "value", "message");
        var expected = GraphRuntimeExecutor.PreviewNumbers(g.Reload(), random.Id, 6, default);
        var values = new[] { 0, 1, 2, 0, 3, 4, 5, 3 }.Select(i => expected[i].ToString());
        var steps = g.Run(string.Join("|", values));
        CollectionAssert.AreEqual(new[] { 1, 2, 1, 2 }, steps.Where(s => s.NodeId == inside.Id).Select(s => s.Iteration!.Value).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2 }, steps.Where(s => s.NodeId == after.Id).Select(s => s.Iteration!.Value).ToArray());
    }

    [TestMethod]
    public void VariableUpdatesStayLiveEvenWhenRandomValueIsShared()
    {
        var g = new BlueprintGraph();
        var variable = new VariableBinding("上限", Type: PinKind.Integer, Literal: "3");
        VariableDefinitions.Save(g.Canvas, null, variable);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        read.Binding = inc.Binding = variable;
        var draw = g.Number(StreamInteger, 1, 10, 42);
        var check = g.Number(IntegerGreaterEqual);
        g.Link(draw, check, "value", "a"); g.Link(read, check, "value", "b");
        var first = g.Print(g.Start, "");
        g.Link(first, inc);
        var second = g.Print(inc, "");
        g.Link(check, first, "value", "message");
        g.Link(check, second, "value", "message");
        var steps = g.Run("True|False");
        Assert.AreEqual("3 >= 4 → False", steps.Last().Values!.MathValues![check.Id]);
    }

    [TestMethod]
    public void WaitUntilRepollsInsteadOfLockingFirstDraw()
    {
        var g = new BlueprintGraph();
        var node = g.Flow(WaitUntil, ("timeout_ms", "1000"), ("interval_ms", "10"));
        var draw = g.Number(StreamInteger, 1, 10, 42);
        var check = g.Number(IntegerGreaterEqual, 0, 5);
        g.Link(g.Start, node);
        g.Link(draw, check, "value", "a");
        g.Link(check, node, "value", "condition");
        g.Link(draw, g.Print(node, ""), "value", "message");
        g.Print(node, "timeout", "exec_timeout");
        var rows = g.Run("5");
        StringAssert.Contains(rows[1].Message, "检查 2 次");
    }

    [TestMethod]
    public void ParallelConsumersInheritGuardValueWithoutSharingMutableCaches()
    {
        var g = new BlueprintGraph();
        var loop = g.Add(ForLoop);
        var draw = g.Number(StreamInteger, 1, 10, 42);
        var check = g.Number(IntegerGreater, 0, 5);
        var fork = g.Add(MultiThread);
        g.Link(g.Start, loop);
        g.Link(draw, check, "value", "a");
        g.Link(check, loop, "value", "end_condition");
        g.Link(loop, fork, "exec_loop_body");
        for (int i = 1; i <= 2; i++)
            g.Link(draw, g.Print(fork, "", MultiThreadNodeViewModel.ThreadOutputPinName(i)), "value", "message");
        g.Run("3|3|5|5|3|3|5|5");
    }
}
