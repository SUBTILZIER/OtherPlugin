using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RandomFanOutTests
{
    private static ExecutionStep[] Trace(BlueprintGraph g, bool debug = true)
    {
        var journal = new ExecutionJournal();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(g.Reload(), ".",
            new(new Dictionary<string, GraphExecutionPlan>(), new Dictionary<string, RuntimeCustomEventTarget>()),
            timeout.Token, debug ? new(new()) : null);
        Assert.IsTrue(result.Success, result.Message);
        return journal.Snapshot();
    }

    [TestMethod]
    [DataRow(RandomInteger)]
    [DataRow(RandomFloat)]
    [DataRow(RandomSteppedInteger)]
    [DataRow(RandomBoolean)]
    [DataRow(RandomChance)]
    [DataRow(StreamInteger)]
    [DataRow(StreamFloat)]
    [DataRow(StreamBoolean)]
    [DataRow(StreamChance)]
    public void RandomScalarsAgreeAcrossActionsAndRedrawOnNextPass(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 32;
        var random = g.Add(kind);
        g.Link(g.Start, loop);
        var a = g.Print(loop, "", "exec_loop_body");
        var b = g.Print(a, "");
        g.Link(random, a, "value", "message");
        g.Link(random, b, "value", "message");
        var steps = Trace(g);
        var first = steps.Where(s => s.NodeId == a.Id).Select(s => s.Message).ToArray();
        var second = steps.Where(s => s.NodeId == b.Id).Select(s => s.Message).ToArray();
        Assert.HasCount(loop.LoopCount, first);
        CollectionAssert.AreEqual(first, second);
        if (kind is StreamInteger or StreamFloat or StreamBoolean or StreamChance)
        {
            var expected = GraphRuntimeExecutor.PreviewNumbers(g.Reload(), random.Id, 32, default)
                .Select(v => "已输出：" + RuntimeContext.FormatValue(v)).ToArray();
            CollectionAssert.AreEqual(expected, first);
        }
    }

    [TestMethod]
    [DataRow(ArrayRandom)]
    [DataRow(ArrayRandomText)]
    [DataRow(ArrayRandomPoint)]
    public void RandomArrayIndexAndValueAreOneChoice(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var draw = g.Tool(kind);
        if (kind == ArrayRandom) draw.ChangeArrayType(PinKind.IntegerArray);
        draw.SetDefault("items", kind switch
        {
            ArrayRandomPoint => "[[0,9],[1,9],[2,9],[3,9]]",
            ArrayRandomText => """["0","1","2","3"]""",
            _ => "[0,1,2,3]"
        });
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 24;
        g.Link(g.Start, loop);
        var valid = g.Add(If);
        g.Link(loop, valid, "exec_loop_body");
        g.Link(draw, valid, "valid", "condition");
        var a = g.Print(valid, "", "exec_true");
        var b = g.Print(a, "");
        g.Link(draw, a, "index", "message");
        g.Link(draw, b, "value", "message");
        var trace = Trace(g);
        var indices = trace.Where(s => s.NodeId == a.Id).Select(s => s.Values!.Inputs["message"]).ToArray();
        var values = trace.Where(s => s.NodeId == b.Id).Select(s => s.Values!.Inputs["message"]).ToArray();
        Assert.HasCount(24, indices);
        CollectionAssert.AreEqual(indices.Select(i => kind == ArrayRandomPoint ? $"({i}, 9)" : i).ToArray(), values);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShuffleDoesNotDriftBetweenConsumers(bool seeded)
    {
        var g = new BlueprintGraph();
        var shuffle = g.Tool(ArrayShuffle);
        shuffle.ChangeArrayType(PinKind.IntegerArray);
        shuffle.SetDefault("items", "[1,2,3,4,5,6,7,8]");
        shuffle.SetDefault("seeded", seeded.ToString());
        var a = g.Print(g.Start, "");
        var b = g.Print(a, "");
        g.Link(shuffle, a, "value", "message");
        g.Link(shuffle, b, "value", "message");
        var steps = Trace(g, false);
        Assert.AreEqual(steps[1].Message, steps[2].Message);
    }

    [TestMethod]
    public void FirstReadInsideParallelBlockIsSharedWithSiblingsAndJoin()
    {
        var g = new BlueprintGraph();
        var split = g.Add(MultiThread);
        var draw = g.Number(RandomFloat);
        g.Link(g.Start, split);
        foreach (var port in new[] { MultiThreadNodeViewModel.ThreadOutputPinName(1), MultiThreadNodeViewModel.ThreadOutputPinName(2), MultiThreadNodeViewModel.CompletedPinName })
            g.Link(draw, g.Print(split, "", port), "value", "message");
        for (int i = 0; i < 8; i++)
        {
            var rows = Trace(g).Where(s => s.Message.StartsWith("已输出：")).ToArray();
            Assert.HasCount(3, rows);
            Assert.AreEqual(1, rows.Select(r => r.Message).Distinct().Count());
        }
    }

    [TestMethod]
    public void TwoConsumersWithChangedBoundsMustNotUseStaleSamples()
    {
        var g = new BlueprintGraph();
        var variable = new VariableBinding("区间", Type: PinKind.Integer, Literal: "9");
        VariableDefinitions.Save(g.Canvas, null, variable);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        var write = (VariableNodeViewModel)g.Add(Increment);
        read.Binding = write.Binding = variable;
        var random = g.Number(RandomInteger);
        g.Link(read, random, "value", "min");
        g.Link(read, random, "value", "max");
        var first = g.Print(g.Start, "");
        g.Link(first, write);
        g.Link(random, first, "value", "message");
        g.Link(random, g.Print(write, ""), "value", "message");
        g.Run("9|10");
    }

    [TestMethod]
    public void BackEdgeAndNewRunsObtainFreshDraws()
    {
        var g = new BlueprintGraph();
        var print = g.Add(PrintLog);
        var gate = g.Flow(DoN, ("limit", "3"));
        var random = g.Number(StreamInteger, 1, 10, 42);
        g.Link(g.Start, gate); g.Link(gate, print); g.Link(print, gate);
        g.Link(random, print, "value", "message");
        var plan = g.Reload();
        g.Run("3|5|3", plan);
        g.Run("3|5|3", plan);
    }

    [TestMethod]
    public void PlainBranchAndBothDownstreamConversionsUseOneDraw()
    {
        var g = new BlueprintGraph();
        var pick = g.Number(StreamInteger, 1, 10, 42);
        var compare = g.Number(IntegerGreater, 0, 4);
        var check = g.Add(If);
        g.Link(g.Start, check);
        g.Link(pick, compare, "value", "a");
        g.Link(compare, check, "value", "condition");
        var first = g.Print(check, "", "exec_false");
        var next = g.Print(first, "");
        g.Link(pick, first, "value", "message");
        var toFloat = g.Number(IntegerToFloat);
        var toText = g.Tool(FloatToText);
        g.Link(pick, toFloat, "value", "input");
        g.Link(toFloat, toText, "value", "input");
        g.Link(toText, next, "value", "message");
        var rows = Trace(g, false);
        CollectionAssert.AreEqual(new[] { "已输出：3", "已输出：3.0" }, rows.Where(r => r.Message.StartsWith("已输出：")).Select(r => r.Message).ToArray());
    }
}
