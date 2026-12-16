using System.Drawing;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class IndexedIterationTests
{
    private sealed class Graph
    {
        public readonly GraphEditorService Editor = new();
        public readonly NodeFactory Factory = new();
        public readonly NodeBaseViewModel Start;
        public Graph()
        {
            Start = Factory.CreateStartNode();
            Editor.AddNode(Start);
        }
        public NodeBaseViewModel Add(NodeKind kind)
        {
            var node = Factory.CreateNode(kind, 0, 0);
            Editor.AddNode(node);
            return node;
        }
        public VariableNodeViewModel Var(VariableBinding b, bool set = false)
        {
            var v = (VariableNodeViewModel)Add(set ? NodeKind.SetVariable : NodeKind.GetVariable);
            v.Binding = b;
            return v;
        }
        public IterationNodeViewModel Range(int first = 0, int last = 4, int step = 1)
        {
            var node = (IterationNodeViewModel)Add(NodeKind.ForRange);
            node.SetBound("first_index", first);
            node.SetBound("last_index", last);
            node.SetBound("step", step);
            return node;
        }
        public void Link(NodeBaseViewModel a, NodeBaseViewModel b, string from = "exec_out", string to = "exec_in")
        {
            var source = a.OutputPins.Single(p => p.Name == from);
            var input = b.InputPins.Single(p => p.Name == to);
            Assert.IsTrue(Editor.CanConnect(source, input, out var why), why);
            Editor.CreateConnection(source, input);
        }
        public NodeBaseViewModel Print(NodeBaseViewModel prior, string exec, NodeBaseViewModel value, string output)
        {
            var print = Add(NodeKind.PrintLog);
            Link(prior, print, exec); Link(value, print, output, "message");
            return print;
        }
        public GraphExecutionPlan Reload()
        {
            var saved = Editor.ExportGraphModel("测试");
            var json = JsonSerializer.Serialize(GraphModelCopyMapper.Copy(saved));
            var copy = new GraphEditorService();
            copy.LoadFromModel(JsonSerializer.Deserialize<GraphFileModel>(json)!);
            Assert.AreEqual(Editor.Connections.Count, copy.Connections.Count);
            return copy.BuildExecutionPlan();
        }
        public string Run()
        {
            var plan = Reload();
            var issues = new GraphValidator().Validate(plan);
            Assert.IsFalse(issues.HasErrors, string.Join("\n", issues.Issues.Select(x => x.Message)));
            var journal = new ExecutionJournal();
            var engine = new GraphRuntimeExecutor { Journal = journal };
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var result = engine.Execute(plan, ".", limit.Token);
            Assert.IsTrue(result.Success, result.Message);
            var trace = journal.Snapshot();
            Assert.IsTrue(trace.All(row => row.State == StepState.Completed));
            return string.Join("|", trace.Where(row => row.Message.StartsWith("已输出：")).Select(row => row.Message[4..]));
        }
    }

    [TestMethod]
    [DataRow(0, 4, 1, "0|1|2|3|4|5")]
    [DataRow(1, 5, 2, "1|3|5|3")]
    [DataRow(4, 0, -2, "4|2|0|3")]
    [DataRow(3, -2, -2, "3|1|-1|3")]
    [DataRow(-2, 2, 3, "-2|1|2")]
    [DataRow(4, 4, -8, "4|1")]
    [DataRow(0, -1, 1, "0")]
    [DataRow(-1, 0, -1, "0")]
    [DataRow(int.MaxValue, int.MaxValue, 1, "2147483647|1")]
    [DataRow(int.MinValue, int.MinValue, -1, "-2147483648|1")]
    [DataRow(0, int.MinValue, int.MinValue, "0|-2147483648|2")]
    public void InclusiveRangeAndCount(int a, int b, int step, string expected)
    {
        var g = new Graph(); var loop = g.Range(a, b, step);
        g.Link(g.Start, loop);
        g.Print(loop, "exec_loop_body", loop, "index");
        g.Print(loop, "exec_completed", loop, "count");
        Assert.AreEqual(expected, g.Run());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StaticAndWiredZeroStepFailBeforeBody(bool wired)
    {
        var g = new Graph(); var range = g.Range(0, 10, wired ? 1 : 0);
        if (wired) g.Link(g.Add(NodeKind.IntegerConstant), range, "value", "step");
        g.Link(g.Start, range);
        var print = g.Print(range, "exec_loop_body", range, "index");
        var plan = g.Reload();
        var errors = new GraphValidator().Validate(plan);
        Assert.IsTrue(errors.Issues.Any(i => i.NodeId == range.Id && i.Message.Contains("步长")));
        var journal = new ExecutionJournal();
        var run = new GraphRuntimeExecutor { Journal = journal }.Execute(plan, ".");
        Assert.IsFalse(run.Success);
        Assert.IsFalse(journal.Snapshot().Any(row => row.NodeId == print.Id));
    }

    [TestMethod]
    public void ExtremeRangeIsRejectedAndCancellationObserved()
    {
        var g = new Graph(); var loop = g.Range(int.MinValue, int.MaxValue);
        g.Link(g.Start, loop);
        var plan = g.Reload();
        Assert.IsTrue(new GraphValidator().Validate(plan).HasErrors);
        var engine = new GraphRuntimeExecutor();
        Assert.IsFalse(engine.Execute(plan, ".").Success);
        Assert.Throws<OperationCanceledException>(() => engine.Execute(plan, ".", new CancellationToken(true)));
    }

    [TestMethod]
    [DataRow("[]", "0")]
    [DataRow("[7]", "0")]
    [DataRow("[100,200,300,400,500]", "200|400|2")]
    public void DeclaredArrayLastIndexGetAndIntegerStep(string literal, string expected)
    {
        var g = new Graph();
        var b = new VariableBinding("等待列表", Type: PinKind.IntegerArray, Literal: literal);
        VariableDefinitions.Save(g.Editor, null, b);
        var read = g.Var(b with { Literal = "[]" });
        var step = g.Var(new("步长", Type: PinKind.Integer, Literal: "2"));
        var end = g.Add(NodeKind.ArrayLastIndex); var get = g.Add(NodeKind.ArrayGet);
        var loop = g.Range(1, 99);
        g.Link(read, end, "value", "items"); g.Link(read, get, "value", "items");
        Assert.AreEqual(PinKind.Integer, get.FindPin("value")!.Kind);
        g.Link(end, loop, "value", "last_index"); g.Link(step, loop, "value", "step");
        g.Link(loop, get, "index", "index"); g.Link(g.Start, loop);
        g.Print(loop, "exec_loop_body", get, "value"); g.Print(loop, "exec_completed", loop, "count");
        Assert.AreEqual(expected, g.Run());
        string code = new FinalCodePreviewGenerator().Generate(g.Reload(), "range", GraphAssetKind.EventGraph).Text;
        StringAssert.Contains(code, "range_inclusive(");
        StringAssert.Contains(code, "array_last_index(");
        StringAssert.Contains(code, "array_get(");
        StringAssert.Contains(code, "等待列表");
    }

    [TestMethod]
    [DataRow(PinKind.IntegerArray, "[2,4,8]", "2|4|8|3")]
    [DataRow(PinKind.FloatArray, "[1.5,2.75]", "1.5|2.75|2")]
    [DataRow(PinKind.PointArray, "[[-200,10],[0,51]]", "(-200, 10)|(0, 51)|2")]
    [DataRow(PinKind.StringArray, "[\"🌱\",\"山海\",\"\"]", "🌱|山海||3")]
    [DataRow(PinKind.BooleanArray, "[true,false]", "True|False|2")]
    [DataRow(PinKind.ColorArray, "[\"#4fa3ff\"]", "#4FA3FF|1")]
    [DataRow(PinKind.PointArray, "[]", "0")]
    public void EachPreservesTheElementType(PinKind type, string items, string expected)
    {
        var g = new Graph(); var each = (IterationNodeViewModel)g.Add(NodeKind.ForEachLoop);
        var v = g.Var(new("列表", Type: type, Literal: items));
        g.Link(g.Start, each); g.Link(v, each, "value", "items");
        Assert.AreEqual(type, each.ArrayKind);
        Assert.AreEqual(ArrayKinds.Element(type), each.FindPin("item")!.Kind);
        g.Print(each, "exec_loop_body", each, "item");
        g.Print(each, "exec_completed", each, "count");
        Assert.AreEqual(expected, g.Run());
    }

    [TestMethod]
    public void LoopUsesSnapshotWhenItsSourceIsUpdatedAndResetsEachRun()
    {
        var g = new Graph();
        var b = new VariableBinding("待处理", VariableScope.Script, PinKind.IntegerArray, "[1,2,3]");
        VariableDefinitions.Save(g.Editor, null, b);
        var read = g.Var(b); var write = g.Var(b, true);
        var each = g.Add(NodeKind.ForEachLoop);
        var append = g.Add(NodeKind.ArrayAdd);
        g.Link(read, each, "value", "items"); g.Link(read, append, "value", "items");
        g.Link(each, append, "item", "item"); g.Link(append, write, "value", "input");
        g.Link(g.Start, each); g.Link(each, write, "exec_loop_body");
        g.Print(write, "exec_out", each, "item"); g.Print(each, "exec_completed", read, "value");
        Assert.AreEqual("1|2|3|[1,2,3,1,2,3]", g.Run());
        Assert.AreEqual("1|2|3|[1,2,3,1,2,3]", g.Run());
    }

    [TestMethod]
    public void RangeEndIsReadOnlyOnce()
    {
        var g = new Graph(); var r = g.Range(); var initial = new VariableBinding("上限", Type: PinKind.Integer, Literal: "2");
        var read = g.Var(initial); var write = g.Var(initial with { Literal = "0" }, true);
        g.Link(read, r, "value", "last_index"); g.Link(g.Start, r); g.Link(r, write, "exec_loop_body");
        g.Print(write, "exec_out", r, "index"); g.Print(r, "exec_completed", read, "value");
        Assert.AreEqual("0|1|2|0", g.Run());
    }

    [TestMethod]
    public void EarlyExitTestsCurrentIndexBeforeBody()
    {
        var g = new Graph(); var loop = g.Range(0, 10); var compare = (CommonNodeViewModel)g.Add(NodeKind.Compare);
        compare.Text2 = "3"; compare.Text3 = "==";
        g.Link(g.Start, loop); g.Link(loop, compare, "index", "left"); g.Link(compare, loop, "result", "end_condition");
        g.Print(loop, "exec_loop_body", loop, "index"); g.Print(loop, "exec_completed", loop, "count");
        Assert.AreEqual("0|1|2|3", g.Run());
    }

    [TestMethod]
    [DataRow(NodeKind.LoopBreak, "1|2|3")]
    [DataRow(NodeKind.LoopContinue, "1|2|4|5|5")]
    public void LoopMarkersOnlyAffectTheirBranch(NodeKind marker, string expected)
    {
        var g = new Graph(); var loop = g.Range(1, 5); var compare = (CommonNodeViewModel)g.Add(NodeKind.Compare);
        compare.Text2 = "3"; compare.Text3 = "==";
        var branch = g.Add(NodeKind.If);
        g.Link(g.Start, loop); g.Link(loop, branch, "exec_loop_body");
        g.Link(loop, compare, "index", "left"); g.Link(compare, branch, "result", "condition");
        g.Link(branch, g.Add(marker), "exec_true");
        g.Print(branch, "exec_false", loop, "index"); g.Print(loop, "exec_completed", loop, "count");
        Assert.AreEqual(expected, g.Run());
    }

    [TestMethod]
    public void NestedBreakExitsOnlyInnerLoopAndOrphanFails()
    {
        var g = new Graph(); var outer = g.Range(4, 6); var inner = g.Range(0, 19);
        g.Link(g.Start, outer); g.Link(outer, inner, "exec_loop_body");
        g.Link(inner, g.Add(NodeKind.LoopBreak), "exec_loop_body");
        g.Print(inner, "exec_completed", outer, "index"); g.Print(outer, "exec_completed", outer, "count");
        Assert.AreEqual("4|5|6|3", g.Run());
        var orphan = new Graph();
        orphan.Link(orphan.Start, orphan.Add(NodeKind.LoopBreak));
        Assert.IsTrue(new GraphValidator().Validate(orphan.Reload()).HasErrors);
        Assert.IsFalse(new GraphRuntimeExecutor().Execute(orphan.Reload(), ".").Success);
    }

    [TestMethod]
    public void OldCountLoopStillStartsFromZero()
    {
        var g = new Graph(); var count = (ForLoopNodeViewModel)g.Add(NodeKind.ForLoop);
        count.LoopCount = 3; g.Link(g.Start, count);
        g.Print(count, "exec_loop_body", count, "index");
        Assert.AreEqual("0|1|2", g.Run());
    }
}
