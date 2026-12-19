using System.Drawing;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ExecutionBoundaryTests
{
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void OnlyUnwiredLegacyReturnMayRunImplicitly(bool condition, bool explicitWire)
    {
        GraphRuntimeConnection Exec(string from, string to, string pin = "exec_out") =>
            new(from, pin, PinKind.Execution, to, "exec_in", PinKind.Execution);
        var output = new GraphParameterDefinition { Id = "ok", Name = "许可", Type = GraphParameterType.Boolean, DefaultValue = "True" };
        var wires = new List<GraphRuntimeConnection> { Exec("entry", "if"), Exec("if", "skip", "exec_false") };
        if (explicitWire) wires.Add(Exec("if", "ret", "exec_true"));
        var fn = new GraphExecutionPlan([
            GraphRuntimeNode.ForAssetNode("entry", "入口", FunctionEntry),
            GraphRuntimeNode.ForIf("if", "判断", condition),
            GraphRuntimeNode.ForPrintLog("skip", "跳过", "skip"),
            GraphRuntimeNode.ForAssetNode("ret", "返回", FunctionReturn, [output])
        ], wires) { GraphId = "fn" };
        var main = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("start", "开始"),
            GraphRuntimeNode.ForFunctionCall("call", "函数", "fn", outputParameters: [output]),
            GraphRuntimeNode.ForPrintLog("after", "输出", "")
        ], [Exec("start", "call"), Exec("call", "after"),
            new("call", "ok", PinKind.Boolean, "after", "message", PinKind.String)]);
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor { Journal = journal };
        var result = runtime.Execute(main, ".", new RuntimeAssetLibrary(
            new Dictionary<string, GraphExecutionPlan> { ["fn"] = fn }, new Dictionary<string, RuntimeCustomEventTarget>()));
        bool succeeds = condition || !explicitWire;
        Assert.AreEqual(succeeds, result.Success);
        Assert.AreEqual(succeeds, journal.Snapshot().Any(x => x.NodeId == "after" && x.Message == "已输出：True"));
        if (!succeeds) StringAssert.Contains(result.Message, "未执行");
    }

    [TestMethod]
    [DataRow("   ")]
    [DataRow(" A ")]
    [DataRow("\t第一行\n第二行  ")]
    public void TextWhitespaceSurvivesObjectOrderAndSerialization(string text)
    {
        var p = new GraphParameterDefinition { DefaultValue = text, Type = GraphParameterType.String };
        var entry = new FunctionEntryNodeViewModel("entry");
        entry.Parameters.Add(p);
        entry.SyncPins();
        var file = NodeSerializer.ToFileModel(entry);
        Assert.AreEqual(text, p.Clone().DefaultValue);
        var reloaded = (FunctionEntryNodeViewModel)NodeSerializer.FromFileModel(file)!;
        Assert.AreEqual(text, reloaded.Parameters.Single().DefaultValue);
        var call = new NodeFactory().CreateFunctionCallNode("fn", "传递", [p], [], 0, 0);
        var restored = (FunctionCallNodeViewModel)NodeSerializer.FromFileModel(NodeSerializer.ToFileModel(call))!;
        Assert.AreEqual(text, restored.InputParameters.Single().DefaultValue);
    }

    [TestMethod]
    [DataRow(ForLoop)]
    [DataRow(WhileLoop)]
    [DataRow(ForRange)]
    [DataRow(ForEachLoop)]
    public void EarlyExitReadsFailEvenBeforeTheLoop(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = g.Add(kind);
        var print = g.Print(g.Start, "");
        g.Link(print, loop);
        g.Link(loop, print, IterationCatalog.ConditionExit, "message");
        Assert.IsTrue(new GraphValidator().Validate(g.Reload(false)).Issues.Any(i =>
            i.NodeId == print.Id && i.Severity == GraphValidationSeverity.Error && i.Message.Contains("条件退出")));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void OnlyTheSelectedConstantArmIsChecked(bool active, bool wired)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 1;
        g.Link(g.Start, loop);
        var choose = g.Tool(SelectBoolean);
        choose.SetDefault("b", "True");
        if (wired) g.Link(g.Tool(BooleanLiteral, active.ToString()), choose, "value", "condition");
        else choose.SetDefault("condition", active.ToString());
        g.Link(loop, choose, IterationCatalog.ConditionExit, "a");
        g.Link(choose, g.Print(loop, "", "exec_loop_body"), "value", "message");
        var plan = g.Reload(false);
        Assert.AreEqual(active, new GraphValidator().Validate(plan).HasErrors);
        if (!active) g.Run("True", plan);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ParallelRecursionIsRejectedBeforeAndDuringExecution(bool nested)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        g.Link(g.Start, fork);
        var mid = g.Add(nested ? MultiThread : DoOnce);
        g.Link(fork, mid, MT.ThreadOutputPinName(1));
        g.Link(mid, fork, nested ? MT.ThreadOutputPinName(1) : "exec_out");
        var plan = g.Reload(false);
        Assert.IsTrue(new GraphValidator().Validate(plan).HasErrors);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var runtime = new GraphRuntimeExecutor { Journal = new() };
        var result = runtime.Execute(plan, ".", timeout.Token);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "回接自身");
        Assert.IsTrue(runtime.Journal.Snapshot().Length <= 5);
    }

    [TestMethod]
    public void ReenterAfterJoinIsLegal()
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN, ("limit", "2"));
        var fork = g.Add(MultiThread);
        g.Link(g.Start, gate);
        g.Link(gate, fork);
        g.Print(fork, "round", MT.ThreadOutputPinName(1));
        g.Link(fork, gate, MT.CompletedPinName);
        g.Run("round|round");
    }

    [TestMethod]
    public void LastRealPollWinsOverASecondReaderOfTheInitialSample()
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var wait = g.Flow(WaitUntil, ("timeout_ms", "2000"), ("interval_ms", "10"));
        var stream = g.Number(StreamInteger, 1, 10, 42);
        var cmp = g.Number(IntegerGreaterEqual, 0, 5);
        g.Link(g.Start, fork);
        g.Link(stream, cmp, "value", "a");
        g.Link(cmp, wait, "value", "condition");
        g.Link(fork, wait, MT.ThreadOutputPinName(1));
        var sibling = g.Add(If);
        g.Link(fork, sibling, MT.ThreadOutputPinName(2));
        g.Link(cmp, sibling, "value", "condition");
        g.Link(stream, g.Print(wait, ""), "value", "message");
        var joined = g.Print(fork, "", MT.CompletedPinName);
        g.Link(cmp, joined, "value", "message");
        g.Link(stream, g.Print(joined, ""), "value", "message");
        var rows = g.Run("5|True|5");
        Assert.AreEqual("exec_false", rows.Single(r => r.NodeId == sibling.Id).NextPin);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SharedLogIsNotAnOutputConflictButRealWritesAre(bool log)
    {
        var g = new BlueprintGraph();
        var source = new VariableBinding("源", Type: PinKind.Integer, Literal: "0");
        var destination = new VariableBinding("目标", Type: PinKind.Integer, Literal: "0");
        VariableDefinitions.Save(g.Canvas, null, source);
        VariableDefinitions.Save(g.Canvas, null, destination);
        var get = (VariableNodeViewModel)g.Add(GetVariable);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        get.Binding = inc.Binding = source;
        var action = g.Add(log ? PrintLog : SetVariable);
        if (action is VariableNodeViewModel set) set.Binding = destination;
        var fork = g.Add(MultiThread);
        g.Link(g.Start, fork);
        g.Link(fork, inc, MT.ThreadOutputPinName(1));
        g.Link(inc, action);
        g.Link(fork, action, MT.ThreadOutputPinName(2));
        g.Link(get, action, "value", log ? "message" : "input");
        var done = g.Print(fork, "done", MT.CompletedPinName);
        var runtime = new GraphRuntimeExecutor { Journal = new() };
        var result = runtime.Execute(g.Reload(), ".");
        Assert.AreEqual(log, result.Success, result.Message);
        Assert.AreEqual(log, runtime.Journal.Snapshot().Any(s => s.NodeId == done.Id));
        if (!log) StringAssert.Contains(result.Message, "输出冲突");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ParallelCollectionsCompareContentAndOrder(bool same)
    {
        foreach (var kind in new[] { PinKind.PointArray, PinKind.IntegerArray, PinKind.Array })
        {
            object Sample(bool reversed) => kind switch
            {
                PinKind.PointArray => new[] { new Point(reversed ? 2 : 1, 3) },
                PinKind.IntegerArray => ArrayValue.Parse(kind, reversed ? "[2,1]" : "[1,2]"),
                _ => RuntimeVariables.Parse(new("数组", Type: kind, Literal: reversed ? "[2,1]" : "[1,2]"))
            };
            using var root = new RuntimeContext();
            var baseline = root.SnapshotValues();
            using var a = root.Fork(baseline);
            using var b = root.Fork(baseline);
            a.Set("find", "matches", Sample(false));
            b.Set("find", "matches", Sample(!same));
            Assert.IsTrue(root.TryMergeChanges(a.GetChangesSince(baseline), baseline, out _));
            Assert.AreEqual(same, root.TryMergeChanges(b.GetChangesSince(baseline), baseline, out _));
        }
    }
}
