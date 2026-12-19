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
public sealed class ParallelSampleScopeTests
{
    private sealed class Recorder : IKeyboardAdapter
    {
        internal int Keys;
        public void ExecuteKey(string key, PressReleaseMode mode)
        {
            Assert.AreEqual("Q", key);
            Assert.AreEqual(PressReleaseMode.Click, mode);
            Interlocked.Increment(ref Keys);
        }
        public void ReleaseAllKeys() => Assert.Fail("No global cleanup");
    }

    private static (ExecutionStep[] Steps, int Keys) Run(GraphExecutionPlan plan)
    {
        var device = new Recorder();
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, device, null!, null!, null!, null!),
            NodeRegistry.CreateDefault()) { Journal = journal };
        using var timeout = new CancellationTokenSource(5000);
        var result = runtime.Execute(plan, ".", timeout.Token);
        Assert.IsTrue(result.Success, result.Message);
        return (journal.Snapshot().ToArray(), device.Keys);
    }

    private static void IfBelowFour(BlueprintGraph graph, NodeBaseViewModel before, NodeBaseViewModel stream)
    {
        var compare = graph.Number(IntegerLess, 0, 4);
        graph.Link(stream, compare, "value", "a");
        var gate = graph.Add(If);
        graph.Link(before, gate);
        graph.Link(compare, gate, "value", "condition");
        var key = (KeyboardNodeViewModel)graph.Add(Keyboard);
        key.Key = "Q";
        key.OperationMode = PressReleaseMode.Click;
        graph.Link(gate, key, "exec_true");
    }

    private static string[] Values(ExecutionStep[] rows, NodeBaseViewModel print) =>
        rows.Where(s => s.NodeId == print.Id).Select(s => s.Message.Replace("已输出：", "")).ToArray();

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(1, 0)]
    [DataRow(2, 0)]
    [DataRow(1, 1)]
    [DataRow(1, 2)]
    [DataRow(2, 1)]
    [DataRow(2, 2)]
    public void ALoopInOneOrBothWorkersDoesNotChangeWhichActionFires(int loops, int delayed)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var stream = g.Number(StreamInteger, 1, 10, 42);
        g.Link(g.Start, fork);
        var outputs = new List<NodeBaseViewModel>();
        for (int i = 1; i <= 2; i++)
        {
            var before = fork;
            string pin = MT.ThreadOutputPinName(i);
            if (i == delayed)
            {
                var pause = (DelayNodeViewModel)g.Add(Delay);
                pause.DelayMs = 30;
                g.Link(before, pause, pin);
                before = pause;
                pin = "exec_out";
            }
            if (i <= loops)
            {
                var body = (ForLoopNodeViewModel)g.Add(ForLoop);
                body.LoopCount = 1;
                g.Link(before, body, pin);
                before = body;
                pin = FlowSemantics.Body;
            }
            var print = g.Print(before, "", pin);
            g.Link(stream, print, "value", "message");
            outputs.Add(print);
            if (i == 1) IfBelowFour(g, print, stream);
        }
        var joined = g.Print(fork, "", MT.CompletedPinName);
        g.Link(stream, joined, "value", "message");
        outputs.Add(joined);
        var plan = g.Reload();
        for (int trial = 0; trial < (delayed == 0 ? 24 : 2); trial++)
        {
            var (rows, keys) = Run(plan);
            foreach (var print in outputs) Assert.AreEqual("3", Values(rows, print).Single());
            Assert.AreEqual(1, keys);
        }
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(0, true)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    [DataRow(5, true)]
    public void FailedWorkersConsumeTheirDrawButCannotPublishItToTheRecoveryPin(int depth, bool fail)
    {
        var g = new BlueprintGraph();
        var head = g.Start;
        string pin = "exec_out";
        for (int i = 0; i < depth; i++)
        {
            var outer = g.Add(MultiThread);
            g.Link(head, outer, pin);
            head = outer;
            pin = MT.ThreadOutputPinName(1);
        }
        var fork = g.Add(MultiThread);
        g.Link(head, fork, pin);
        var stream = g.Number(StreamInteger, 1, 10, 42);
        var work = g.Print(fork, "", MT.ThreadOutputPinName(1));
        g.Link(stream, work, "value", "message");
        var counter = new VariableBinding("counter", Type: PinKind.Integer, Literal: fail ? "2147483647" : "0");
        VariableDefinitions.Save(g.Canvas, null, counter);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        inc.Binding = counter;
        g.Link(work, inc);

        var success = g.Print(fork, "", MT.CompletedPinName);
        var recovery = g.Print(fork, "", MT.FailedPinName);
        g.Link(stream, success, "value", "message");
        g.Link(stream, recovery, "value", "message");
        IfBelowFour(g, recovery, stream);
        var (rows, keys) = Run(g.Reload());
        Assert.AreEqual("3", Values(rows, work).Single());
        Assert.AreEqual(fail ? "5" : "3", Values(rows, fail ? recovery : success).Single());
        Assert.AreEqual(0, keys);
    }

    [TestMethod]
    [DataRow(1, 1, false)]
    [DataRow(1, 2, false)]
    [DataRow(2, 3, true)]
    [DataRow(0, 3, true)]
    public void JoinContinuesAtTheFurthestLogicalDraw(int left, int right, bool prime)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 5;
        g.Link(g.Start, loop);
        var fork = g.Add(MultiThread);
        var stream = g.Number(StreamInteger, 1, 100, 42);
        if (prime)
        {
            var initial = g.Print(loop, "", FlowSemantics.Body);
            g.Link(stream, initial, "value", "message");
            g.Link(initial, fork);
        }
        else g.Link(loop, fork, FlowSemantics.Body);
        NodeBaseViewModel Output(int branch, int count)
        {
            var before = fork;
            string port = branch == 0 ? MT.CompletedPinName : MT.ThreadOutputPinName(branch);
            if (count > 0)
            {
                var local = (ForLoopNodeViewModel)g.Add(ForLoop);
                local.LoopCount = count;
                g.Link(before, local, port);
                before = local;
                port = FlowSemantics.Body;
            }
            var print = g.Print(before, "", port);
            g.Link(stream, print, "value", "message");
            return print;
        }
        var a = Output(1, left);
        var b = Output(2, right);
        var after = Output(0, 0);
        var rng = new Random(42);
        var first = new List<string>();
        var second = new List<string>();
        var joined = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            if (prime)
            {
                var initial = rng.NextInt64(1, 101);
                if (left == 0) first.Add(initial.ToString());
            }
            var pass = Enumerable.Range(0, right).Select(_ => rng.NextInt64(1, 101).ToString()).ToArray();
            first.AddRange(pass.Take(left));
            second.AddRange(pass);
            joined.Add(pass[^1]);
        }
        var (rows, _) = Run(g.Reload());
        CollectionAssert.AreEqual(first, Values(rows, a));
        CollectionAssert.AreEqual(second, Values(rows, b));
        CollectionAssert.AreEqual(joined, Values(rows, after));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RejoiningAfterAConstantRangeUsesTheSharedProgress(bool reverse)
    {
        var g = new BlueprintGraph();
        var slot = new VariableBinding("maximum", Type: PinKind.Integer, Literal: "100");
        VariableDefinitions.Save(g.Canvas, null, slot);
        var get = (VariableNodeViewModel)g.Add(GetVariable);
        get.Binding = slot;
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 6;
        g.Link(g.Start, loop);
        var first = g.Number(IntegerLess, 0, 3);
        g.Link(loop, first, "index", "a");
        var fork = g.Add(MultiThread);
        var stream = g.Number(StreamInteger, 1, 100, 42);
        g.Link(get, stream, "value", "max");
        NodeBaseViewModel Set(int upper)
        {
            var choose = g.Number(SelectInteger, 1, upper, 107);
            g.Link(first, choose, "value", "condition");
            var write = (VariableNodeViewModel)g.Add(SetVariable);
            write.Binding = slot;
            g.Link(choose, write, "value", "input");
            return write;
        }
        var parent = Set(100);
        var child = Set(1);
        g.Link(loop, parent, FlowSemantics.Body);
        g.Link(parent, fork);
        g.Link(fork, child, MT.ThreadOutputPinName(reverse ? 1 : 2));
        var a = g.Print(fork, "", MT.ThreadOutputPinName(reverse ? 2 : 1));
        var b = g.Print(child, "");
        var after = g.Print(fork, "", MT.CompletedPinName);
        foreach (var action in new[] { a, b, after }) g.Link(stream, action, "value", "message");
        var (rows, _) = Run(g.Reload());
        var rng = new Random(42);
        var expected = Enumerable.Range(0, 6).Select(i => rng.NextInt64(1, i < 3 ? 101 : 108).ToString()).ToArray();
        CollectionAssert.AreEqual(expected, Values(rows, a));
        CollectionAssert.AreEqual(expected, Values(rows, after));
        CollectionAssert.AreEqual(new[] { "1", "1", "1" }.Concat(expected.Skip(3)).ToArray(), Values(rows, b));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void UnseededReadSurvivesOnlyThroughACommittedOrIndependentConsumer(bool fail, bool peerReads)
    {
        int issued = 0;
        int Draw(RandomSamples scope) => scope.Draw("sample", default, null, _ => ++issued);
        RandomSamples Child(RandomSamples stage)
        {
            var worker = new RandomSamples(stage.Streams.Fork());
            worker.Inherit(stage);
            return worker;
        }
        var root = new RandomSamples(new RandomStreams());
        var outerStage = root.Stage();
        var caller = Child(outerStage);
        var nested = caller.Stage();
        var worker = Child(nested);
        var deepest = worker.Stage();
        var leaf = Child(deepest);
        Assert.AreEqual(1, Draw(leaf));
        leaf.CopyTo(deepest);
        deepest.Publish(worker);
        if (peerReads) Assert.AreEqual(1, Draw(Child(outerStage)));
        if (fail) nested.Dispose();
        else
        {
            worker.CopyTo(nested);
            nested.Publish(caller);
        }
        Assert.AreEqual(fail && !peerReads ? 2 : 1, Draw(caller));
    }

    [TestMethod]
    [DataRow(false, 6, false)]
    [DataRow(true, 6, false)]
    [DataRow(false, 9, false)]
    [DataRow(true, 9, false)]
    [DataRow(false, 6, true)]
    [DataRow(true, 6, true)]
    public void JointValueAndNextStreamPositionComeFromTheSameFurthestDraw(bool reverse, int shortRangeVisits, bool nested)
    {
        var graph = new BlueprintGraph();
        var upper = new VariableBinding("upper", Type: PinKind.Integer, Literal: "107");
        VariableDefinitions.Save(graph.Canvas, null, upper);
        var read = (VariableNodeViewModel)graph.Add(GetVariable);
        read.Binding = upper;
        var stream = graph.Number(StreamInteger, 1, 100, 42);
        graph.Link(read, stream, "value", "max");
        var fork = graph.Add(MultiThread);
        graph.Link(graph.Start, fork);

        NodeBaseViewModel Worker(int port, int count, int initial)
        {
            var parent = fork;
            string entry = MT.ThreadOutputPinName(port);
            if (nested)
            {
                parent = graph.Add(MultiThread);
                graph.Link(fork, parent, entry);
                entry = MT.ThreadOutputPinName(1);
            }
            var loop = (ForLoopNodeViewModel)graph.Add(ForLoop);
            loop.LoopCount = count;
            graph.Link(parent, loop, entry);
            var early = graph.Number(IntegerLess, 0, count - 3);
            graph.Link(loop, early, "index", "a");
            var choice = graph.Number(SelectInteger, 1, initial, 107);
            graph.Link(early, choice, "value", "condition");
            var assign = (VariableNodeViewModel)graph.Add(SetVariable);
            assign.Binding = upper;
            graph.Link(loop, assign, FlowSemantics.Body);
            graph.Link(choice, assign, "value", "input");
            var output = graph.Print(assign, "");
            graph.Link(stream, output, "value", "message");
            return output;
        }

        // Both end on the same seed/arguments, but the other branch spent
        // several visits generating the only possible number (no entropy).
        var advancing = Worker(reverse ? 2 : 1, 6, 100);
        var shorter = Worker(reverse ? 1 : 2, shortRangeVisits, 1);
        var joined = graph.Print(fork, "", MT.CompletedPinName);
        graph.Link(stream, joined, "value", "message");
        var future = (ForLoopNodeViewModel)graph.Add(ForLoop);
        future.LoopCount = 3;
        graph.Link(joined, future);
        var next = graph.Print(future, "", FlowSemantics.Body);
        graph.Link(stream, next, "value", "message");
        var (rows, _) = Run(graph.Reload());
        var rng = new Random(42);
        var expected = Enumerable.Range(0, 9).Select(i => rng.NextInt64(1, i < 3 ? 101 : 108).ToString()).ToArray();
        CollectionAssert.AreEqual(expected[..6], Values(rows, advancing));
        Assert.AreEqual(shortRangeVisits, Values(rows, shorter).Length);
        Assert.AreEqual(expected[5], Values(rows, joined).Single());
        CollectionAssert.AreEqual(expected[6..], Values(rows, next));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DifferentSeedAndArgumentGroupsAreIndependentOfCommitOrder(bool mixedReaders)
    {
        long[] Replay(bool reverse)
        {
            var schedule = new Random(26);
            object root = new();
            var samples = new RandomSamples(new RandomStreams(), root);
            var readers = Enumerable.Range(0, 3).Select(i => i == 0 && mixedReaders ? root :
                new RandomStreams.Source(new object(), $"port{i}", "max", false, 3)).ToArray();
            var output = new List<long>();
            for (int pass = 0; pass < 60; pass++)
            {
                samples.Clear();
                using var stage = samples.Stage();
                var workers = new List<RandomSamples>();
                foreach (var reader in readers)
                {
                    var worker = new RandomSamples(samples.Streams.Fork(), root, _ => reader);
                    worker.Inherit(stage);
                    int turns = schedule.Next(0, 6), last = schedule.Next(1, 4) * 64;
                    for (int j = 0; j < turns; j++)
                    {
                        if (j > 0) worker.Clear();
                        int upper = j == turns - 1 ? last : schedule.Next(1, 5) * 31;
                        int seed = schedule.Next(42, 44);
                        output.Add(worker.Draw("n", new(1, upper, seed), seed, rng => rng.NextInt64(1, upper + 1)));
                    }
                    workers.Add(worker);
                }
                if (reverse) workers.Reverse();
                samples.Streams.Join(workers.Select(worker => worker.Streams));
                foreach (var worker in workers) worker.CopyTo(stage);
                stage.Publish(samples);
                int bound = schedule.Next(1, 4) * 64;
                output.Add(samples.Draw("n", new(1, bound, 42), 42, rng => rng.NextInt64(1, bound + 1)));
            }
            return output.ToArray();
        }
        CollectionAssert.AreEqual(Replay(false), Replay(true));
    }
}
