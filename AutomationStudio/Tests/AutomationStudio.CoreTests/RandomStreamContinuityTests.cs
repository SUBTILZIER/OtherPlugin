using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RandomStreamContinuityTests
{
    [TestMethod]
    [DataRow(SetVariable, false)]
    [DataRow(SetVariable, true)]
    [DataRow(Increment, false)]
    [DataRow(Increment, true)]
    [DataRow(Delay, false)]
    [DataRow(Delay, true)]
    public void AlternatingWritersCanFeedASeededInputDirectly(NodeKind kind, bool reverse)
    {
        var g = new BlueprintGraph();
        var range = (IterationNodeViewModel)g.Add(ForRange);
        range.SetBound("first_index", 8);
        range.SetBound("last_index", 15);
        g.Link(g.Start, range);
        var fork = g.Add(MultiThread);
        var action = g.Add(kind);
        if (action is VariableNodeViewModel variable)
        {
            variable.Binding = new VariableBinding("直接输入", Type: PinKind.Integer, Literal: "0");
            VariableDefinitions.Save(g.Canvas, null, variable.Binding);
        }
        if (kind == Increment)
        {
            var reset = (VariableNodeViewModel)g.Add(SetVariable);
            reset.Binding = ((VariableNodeViewModel)action).Binding;
            g.Link(range, reset, "exec_loop_body");
            g.Link(range, reset, "index", "input");
            g.Link(reset, fork);
        }
        else
        {
            g.Link(range, fork, "exec_loop_body");
            g.Link(range, action, "index", kind == Delay ? "delay_ms" : "input");
        }
        var even = g.Number(IntegerEven);
        g.Link(range, even, "index", "input");
        for (int i = 0; i < 2; i++)
        {
            var branch = g.Add(If);
            g.Link(fork, branch, MT.ThreadOutputPinName(i + 1));
            g.Link(even, branch, "value", "condition");
            g.Link(branch, action, (i == 0) != reverse ? "exec_true" : "exec_false");
        }
        var draw = g.Number(StreamInteger, 1, 100, 42);
        g.Link(action, draw, kind == Delay ? "duration_ms" : "value", "max");
        g.Link(draw, g.Print(action, ""), "value", "message");
        var rng = new Random(42);
        g.Run(string.Join("|", Enumerable.Range(8, 8).Select(upper =>
            rng.NextInt64(1, upper + (kind == Increment ? 2 : 1)))));
    }

    [TestMethod]
    [DataRow("oneExpression", false)]
    [DataRow("oneExpression", true)]
    [DataRow("bothExpressions", false)]
    [DataRow("bothExpressions", true)]
    [DataRow("late", true)]
    [DataRow("alternate", false)]
    [DataRow("nested", false)]
    [DataRow("increments", true)]
    [DataRow("sameIncrement", false)]
    [DataRow("function", true)]
    public void EquivalentInputsAdvanceOnceAcrossParallelReaders(string mode, bool debug)
    {
        var graph = new BlueprintGraph();
        bool stepping = mode is "increments" or "sameIncrement" or "function";
        var slot = new VariableBinding("上界", mode == "function" ? VariableScope.Script : VariableScope.Local,
            PinKind.Integer, "0");
        VariableDefinitions.Save(graph.Canvas, null, slot);
        var read = (VariableNodeViewModel)graph.Add(GetVariable);
        read.Binding = slot;
        var range = (IterationNodeViewModel)graph.Add(ForRange);
        range.SetBound("first_index", 100);
        range.SetBound("last_index", 111);
        var fork = graph.Add(MultiThread);
        graph.Link(graph.Start, range);
        if (stepping)
        {
            var reset = (VariableNodeViewModel)graph.Add(SetVariable);
            reset.Binding = slot;
            graph.Link(range, reset, "exec_loop_body");
            graph.Link(range, reset, "index", "input");
            graph.Link(reset, fork);
        }
        else graph.Link(range, fork, "exec_loop_body");
        var sample = graph.Number(StreamInteger, 1, 100, 42);
        graph.Link(read, sample, "value", "max");

        var library = new Dictionary<string, GraphExecutionPlan>();
        if (mode == "function")
        {
            var step = new VariableNodeViewModel("inc", Increment, slot);
            library["fn"] = new GraphExecutionPlan([
                GraphRuntimeNode.ForAssetNode("entry", "入口", FunctionEntry, []),
                NodeSerializer.ToRuntimeNode(step),
                GraphRuntimeNode.ForAssetNode("ret", "返回", FunctionReturn, [])
            ], [
                new("entry", "exec_out", PinKind.Execution, "inc", "exec_in", PinKind.Execution),
                new("inc", "exec_out", PinKind.Execution, "ret", "exec_in", PinKind.Execution)
            ]) { GraphId = "fn" };
        }
        var logs = new List<string>();
        NodeBaseViewModel? shared = null;
        for (int i = 0; i < 2; i++)
        {
            var from = fork;
            string port = MT.ThreadOutputPinName(i + 1);
            if (mode == "nested")
            {
                from = graph.Add(MultiThread);
                graph.Link(fork, from, port);
                port = MT.ThreadOutputPinName(1);
            }
            if (mode == "alternate" || mode == "late" && i == 1)
            {
                bool even = mode == "alternate";
                var condition = graph.Number(even ? IntegerEven : IntegerGreater, even ? [0] : [0, 102]);
                graph.Link(range, condition, "index", even ? "input" : "a");
                var branch = graph.Add(If);
                graph.Link(condition, branch, "value", "condition");
                graph.Link(from, branch, port);
                from = branch;
                port = even && i == 1 ? "exec_false" : "exec_true";
            }
            if (shared != null)
            {
                graph.Link(from, shared, port);
                continue;
            }

            NodeBaseViewModel write;
            if (mode == "function")
            {
                write = graph.Factory.CreateFunctionCallNode("fn", "自增", [], [], 0, 0);
                graph.Canvas.AddNode(write);
            }
            else
            {
                var assignment = (VariableNodeViewModel)graph.Add(stepping ? Increment : SetVariable);
                assignment.Binding = slot;
                write = assignment;
                if (mode == "sameIncrement") shared = assignment;
            }
            graph.Link(from, write, port);
            if (!stepping)
            {
                if (mode != "bothExpressions" && i == 0) graph.Link(range, write, "index", "input");
                else
                {
                    var add = graph.Number(IntegerAdd, 0, 0);
                    graph.Link(range, add, "index", "a");
                    graph.Link(add, write, "value", "input");
                }
            }
            var log = graph.Print(write, "");
            graph.Link(sample, log, "value", "message");
            logs.Add(log.Id);
        }

        var plan = graph.Reload(validate: mode != "function");
        for (int run = 0; run < 2; run++)
        {
            var journal = new ExecutionJournal();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = new GraphRuntimeExecutor { Journal = journal }.Execute(plan, ".",
                new(library, new Dictionary<string, RuntimeCustomEventTarget>()), timeout.Token, debug ? new(new()) : null);
            Assert.IsTrue(result.Success, result.Message);
            var rng = new Random(42);
            var expected = Enumerable.Range(100, 12).SelectMany(bound =>
                Enumerable.Repeat($"已输出：{rng.NextInt64(1, bound + (stepping ? 2 : 1))}",
                    mode == "alternate" || mode == "late" && bound <= 102 ? 1 : 2)).ToArray();
            var actual = journal.Snapshot().Where(row => logs.Contains(row.NodeId)).Select(row => row.Message).ToArray();
            CollectionAssert.AreEqual(expected, actual);
        }
    }

    [TestMethod]
    [DataRow(2, false)]
    [DataRow(2, true)]
    [DataRow(3, false)]
    [DataRow(3, true)]
    public void SplitsMergesAndUnequalRawDrawCountsAreIndependentOfArrivalOrder(int width, bool sparse)
    {
        // A range can consume more than one rejection sample. Exercise
        // identical, disjoint, crossing and intermittently absent readers.
        long[] Run(bool reverse)
        {
            var streams = new RandomStreams();
            var callers = Enumerable.Range(0, width).Select(i =>
                new RandomStreams.Source(new object(), $"write-{i}", "上界", false, width)).ToArray();
            var workers = callers.Select(c => new RandomSamples(streams, null, _ => c)).ToArray();
            var schedule = new Random(13);
            var parent = new RandomSamples(streams);
            var results = new long[width * 128];
            for (int turn = 0; turn < results.Length / width; turn++)
            {
                var bounds = Enumerable.Range(0, width).Select(i =>
                    sparse && schedule.Next(6) == 0 ? 0 : schedule.Next(1, 6) * 50).ToArray();
                parent.Clear();
                var stage = parent.Stage();
                for (int slot = 0; slot < width; slot++)
                {
                    int reader = reverse ? width - 1 - slot : slot;
                    int max = bounds[reader];
                    if (max == 0) continue;
                    var worker = workers[reader];
                    worker.Clear();
                    worker.Inherit(stage);
                    results[turn * width + reader] = worker.Draw("n", new(1, max, 42), 42, r => r.NextInt64(1, max + 1));
                }
                stage.CopyTo(parent);
            }
            return results;
        }
        CollectionAssert.AreEqual(Run(false), Run(true));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RejectedInputDoesNotChangeTheSeedOfTheRecoveryPass(bool changeSeed)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 6;
        var fork = g.Add(MultiThread);
        g.Link(g.Start, loop);
        g.Link(loop, fork, "exec_loop_body");
        var even = g.Number(IntegerEven);
        g.Link(loop, even, "index", "input");
        var bound = g.Number(SelectInteger, 1, 100, 0);
        var seed = g.Number(SelectInteger, 1, 42, changeSeed ? 43 : 42);
        g.Link(even, bound, "value", "condition");
        g.Link(even, seed, "value", "condition");
        var draw = g.Number(StreamInteger, 1, 100, 42);
        g.Link(bound, draw, "value", "max");
        g.Link(seed, draw, "value", "seed");
        var log = g.Print(fork, "", MT.ThreadOutputPinName(1));
        g.Link(draw, log, "value", "message");
        var recovery = g.Print(fork, "bad", MT.FailedPinName);
        var journal = new ExecutionJournal();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(g.Reload(), ".", timeout.Token);
        Assert.IsTrue(result.Success, result.Message);
        var rows = journal.Snapshot();
        Assert.AreEqual(3, rows.Count(s => s.NodeId == recovery.Id));
        var reference = new Random(42);
        var expected = Enumerable.Range(0, 3).Select(_ => $"已输出：{reference.NextInt64(1, 101)}").ToArray();
        var actual = rows.Where(s => s.NodeId == log.Id && s.Message.StartsWith("已输出：")).Select(s => s.Message).ToArray();
        CollectionAssert.AreEqual(expected, actual);
    }

    [TestMethod]
    public void RealBooleanIntegerAndShuffleFollowTheFrameworkSeededSequence()
    {
        var streams = new RandomStreams();
        var scope = new RandomStreams.Source(new object(), "w", "v", false, 2);
        var samples = new RandomSamples(streams, null, _ => scope);
        var numbers = new Random(42);
        var real = new Random(-42);
        var flags = new Random(0);
        var shuffle = new Random(100);
        for (int i = 0; i < 128; i++)
        {
            samples.Clear();
            long upper = (long)int.MaxValue - i + 1;
            Assert.AreEqual(numbers.NextInt64(int.MinValue, upper),
                samples.Draw("n", new(int.MinValue, upper, 42), 42, r => r.NextInt64(int.MinValue, upper)));
            Assert.AreEqual(real.NextDouble(), samples.Draw("f", new(i), -42, r => r.NextDouble()));
            Assert.AreEqual(flags.Next(2), samples.Draw("b", new(i), 0, r => r.Next(2)));
            var items = Enumerable.Range(i, i % 12 + 1).ToArray();
            var array = ArrayValue.Parse(PinKind.IntegerArray, "[" + string.Join(",", items) + "]");
            shuffle.Shuffle(items);
            Assert.AreEqual("[" + string.Join(",", items) + "]", samples.Shuffle("s", array, 100).ToString());
        }
    }
}
