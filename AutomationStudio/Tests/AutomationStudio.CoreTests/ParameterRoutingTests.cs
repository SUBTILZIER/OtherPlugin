using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ParameterRoutingTests
{
    [TestMethod]
    [DataRow(LoopBreak, false)]
    [DataRow(LoopBreak, true)]
    [DataRow(LoopContinue, false)]
    [DataRow(LoopContinue, true)]
    public void ConstantJumpKeepsItsLoopScope(NodeKind signal, bool reroute)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 2;
        var jump = (ToDoNodeViewModel)g.Add(ToDo);
        var log = (PrintLogNodeViewModel)g.Add(PrintLog);
        log.Message = "inside";
        g.Link(g.Start, loop);
        g.Link(loop, jump, "exec_loop_body");
        g.Link(log, g.Add(signal));
        g.Link(g.Tool(TextLiteral, "  " + log.Title + "  "), jump, "value", "target_title");
        var number = g.Tool(TextLiteral, log.NodeNumber);
        if (reroute)
        {
            var route = g.Factory.CreateRerouteNode(PinKind.String, 0, 0);
            g.Canvas.AddNode(route);
            g.Link(number, route, "value", "in");
            g.Link(route, jump, "out", "target_number");
        }
        else g.Link(number, jump, "value", "target_number");
        g.Print(loop, "done", "exec_completed");
        g.Run(signal == LoopBreak ? "inside|done" : "inside|inside|done");
    }

    [TestMethod]
    public void WiredMissingStaticTargetIsAnError()
    {
        var g = new BlueprintGraph();
        var jump = g.Add(ToDo);
        g.Link(g.Start, jump);
        g.Link(g.Tool(TextLiteral, "不存在"), jump, "value", "target_title");
        g.Link(g.Tool(TextLiteral, "N909"), jump, "value", "target_number");
        var validation = new GraphValidator().Validate(g.Reload(false));
        Assert.IsTrue(validation.Issues.Any(i => i.NodeId == jump.Id && i.Message.Contains("目标不存在")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DifferentBoundsWithNoParentReadDoNotCompeteForOneSlot(bool privateFirst)
    {
        var g = new BlueprintGraph();
        var upper = new VariableBinding("上界", Type: PinKind.Integer, Literal: "100");
        VariableDefinitions.Save(g.Canvas, null, upper);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        var get = (VariableNodeViewModel)g.Add(GetVariable);
        inc.Binding = get.Binding = upper;
        var sample = g.Number(StreamInteger, 1, 100, 42);
        g.Link(get, sample, "value", "max");
        var fork = g.Add(MultiThread);
        g.Link(g.Start, fork);
        var delay = (DelayNodeViewModel)g.Add(Delay);
        delay.DelayMs = 75;
        int slow = privateFirst ? 2 : 1;
        g.Link(fork, delay, MT.ThreadOutputPinName(slow));
        var ordinary = (PrintLogNodeViewModel)g.Add(PrintLog);
        if (privateFirst)
        {
            g.Link(fork, inc, MT.ThreadOutputPinName(1));
            g.Link(delay, ordinary);
        }
        else
        {
            g.Link(delay, inc);
            g.Link(fork, ordinary, MT.ThreadOutputPinName(2));
        }
        var child = g.Print(inc, "");
        var joined = g.Print(fork, "", MT.CompletedPinName);
        foreach (var log in new[] { child, ordinary, joined }) g.Link(sample, log, "value", "message");
        var expected = GraphRuntimeExecutor.PreviewNumbers(g.Reload(), sample.Id, 1, default).Single();
        var childGraph = new BlueprintGraph();
        var alternate = childGraph.Sample(childGraph.Number(StreamInteger, 1, 101, 42));
        var values = privateFirst ? new[] { alternate, expected, expected } : new[] { expected, alternate, expected };
        var steps = g.Run(string.Join("|", values));
        Assert.AreEqual(steps.Single(s => s.NodeId == ordinary.Id).Message, steps.Single(s => s.NodeId == joined.Id).Message);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChangingBoundAdvancesAcrossParallelIterations(bool loopInside)
    {
        var g = new BlueprintGraph();
        var loop = (IterationNodeViewModel)g.Add(ForRange);
        loop.SetBound("first_index", 100);
        loop.SetBound("last_index", 111);
        loop.SetBound("step", 1);
        var sample = g.Number(StreamInteger, 1, 100, 42);
        g.Link(loop, sample, "index", "max");
        var fork = g.Add(MultiThread);
        g.Link(g.Start, loopInside ? fork : loop);
        var port = MT.ThreadOutputPinName(1);
        if (loopInside) g.Link(fork, loop, port);
        else g.Link(loop, fork, "exec_loop_body");
        var print = g.Print(loopInside ? loop : fork, "", loopInside ? "exec_loop_body" : port);
        g.Link(sample, print, "value", "message");
        var expected = new Random(42);
        g.Run(string.Join("|", Enumerable.Range(100, 12).Select(max => expected.NextInt64(1, max + 1))));
    }

    [TestMethod]
    [DataRow("seed", false, false)]
    [DataRow("seed", true, false)]
    [DataRow("max", false, false)]
    [DataRow("max", true, false)]
    [DataRow("seed", true, true)]
    [DataRow("max", true, true)]
    public void JoiningReaderCannotTakeOverAnExistingStream(string parameter, bool delayFixed, bool shareFirst)
        => CheckStreamSplit(parameter, delayFixed, shareFirst, writeBoth: false, changeInput: false, debug: false);

    [TestMethod]
    [DataRow("seed", false, false)]
    [DataRow("seed", true, false)]
    [DataRow("max", false, false)]
    [DataRow("max", true, false)]
    [DataRow("seed", false, true)]
    [DataRow("seed", true, true)]
    [DataRow("max", false, true)]
    [DataRow("max", true, true)]
    public void UnrelatedWritesDoNotChangeTheReaderOfSeededInputs(string parameter, bool delayFixed, bool debug)
        => CheckStreamSplit(parameter, delayFixed, shareFirst: true, writeBoth: true, changeInput: false, debug);

    [TestMethod]
    [DataRow("seed", false)]
    [DataRow("seed", true)]
    [DataRow("max", false)]
    [DataRow("max", true)]
    public void EqualPrivateInputsRemainSharedUntilTheyDiverge(string parameter, bool delayFixed)
        => CheckStreamSplit(parameter, delayFixed, shareFirst: true, writeBoth: true, changeInput: true, debug: false);

    private static void CheckStreamSplit(string parameter, bool delayFixed, bool shareFirst,
        bool writeBoth, bool changeInput, bool debug)
    {
        var g = new BlueprintGraph();
        int firstValue = parameter == "seed" ? 42 : 100;
        var v = new VariableBinding("参数", Type: PinKind.Integer,
            Literal: (firstValue - (changeInput ? 1 : 0)).ToString());
        VariableDefinitions.Save(g.Canvas, null, v);
        var get = (VariableNodeViewModel)g.Add(GetVariable);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        get.Binding = inc.Binding = v;
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 5;
        var fork = g.Add(MultiThread);
        var draw = g.Number(StreamInteger, 1, 100, 42);
        g.Link(g.Start, loop);
        g.Link(loop, fork, "exec_loop_body");
        if (debug)
        {
            // A pure expression between the variable and the draw must not
            // hide the source of the parameter.
            var identity = g.Number(IntegerAdd, 0, 0);
            g.Link(get, identity, "value", "a");
            g.Link(identity, draw, "value", parameter);
        }
        else g.Link(get, draw, "value", parameter);
        var pause = (DelayNodeViewModel)g.Add(Delay);
        pause.DelayMs = 40;
        var branch = g.Add(If);
        var afterFirst = g.Number(IntegerGreater, 0, 0);
        g.Link(loop, afterFirst, "index", "a");
        g.Link(afterFirst, branch, "value", "condition");
        var ordinary = g.Add(PrintLog);
        NodeBaseViewModel fixedInput = ordinary;
        NodeBaseViewModel privateInput = branch;
        if (writeBoth)
        {
            var variable = changeInput ? v : new VariableBinding("其他", Type: PinKind.Integer, Literal: "0");
            if (!changeInput) VariableDefinitions.Save(g.Canvas, null, variable);
            NodeBaseViewModel Before(NodeBaseViewModel next)
            {
                var write = (VariableNodeViewModel)g.Add(Increment);
                write.Binding = variable;
                g.Link(write, next);
                return write;
            }
            fixedInput = Before(ordinary);
            privateInput = Before(branch);
        }
        g.Link(fork, pause, MT.ThreadOutputPinName(1));
        g.Link(pause, delayFixed ? fixedInput : privateInput);
        g.Link(fork, delayFixed ? privateInput : fixedInput, MT.ThreadOutputPinName(2));
        g.Link(branch, inc, "exec_true");
        var other = g.Print(inc, "");
        foreach (var print in new[] { ordinary, other }) g.Link(draw, print, "value", "message");
        var shared = shareFirst ? g.Print(branch, "", "exec_false") : null;
        if (shared != null) g.Link(draw, shared, "value", "message");
        var journal = new ExecutionJournal();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(g.Reload(), ".",
            new(new Dictionary<string, GraphExecutionPlan>(), new Dictionary<string, RuntimeCustomEventTarget>()),
            timeout.Token, debug ? new(new()) : null);
        Assert.IsTrue(result.Success, result.Message);
        void AssertValues(NodeBaseViewModel log, int seed, int max, int count)
        {
            var rng = new Random(seed);
            var expected = Enumerable.Range(0, count).Select(_ => $"已输出：{rng.NextInt64(1, max + 1)}").ToArray();
            CollectionAssert.AreEqual(expected, journal.Snapshot().Where(s => s.NodeId == log.Id)
                .Select(s => s.Message).ToArray());
        }
        AssertValues(ordinary, 42, 100, 5);
        if (shared != null) AssertValues(shared, 42, 100, 1);
        AssertValues(other, parameter == "seed" ? 43 : 42, parameter == "max" ? 101 : 100, 4);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("100")]
    public void SharedDynamicBoundAdvancesThroughParallelAssignments(string initial)
    {
        var g = new BlueprintGraph();
        var upper = new VariableBinding("上界", Type: PinKind.Integer, Literal: initial);
        VariableDefinitions.Save(g.Canvas, null, upper);
        var get = (VariableNodeViewModel)g.Add(GetVariable);
        get.Binding = upper;
        var loop = (IterationNodeViewModel)g.Add(ForRange);
        loop.SetBound("first_index", 100);
        loop.SetBound("last_index", 111);
        loop.SetBound("step", 1);
        var fork = g.Add(MultiThread);
        g.Link(g.Start, loop);
        g.Link(loop, fork, "exec_loop_body");
        var sample = g.Number(StreamInteger, 1, 100, 42);
        g.Link(get, sample, "value", "max");
        for (int i = 1; i <= 2; i++)
        {
            var set = (VariableNodeViewModel)g.Add(SetVariable);
            set.Binding = upper;
            g.Link(fork, set, MT.ThreadOutputPinName(i));
            g.Link(loop, set, "index", "input");
            g.Link(sample, g.Print(set, ""), "value", "message");
        }
        var expected = new Random(42);
        g.Run(string.Join("|", Enumerable.Range(100, 12)
            .SelectMany(max => Enumerable.Repeat(expected.NextInt64(1, max + 1), 2))));
    }

    [TestMethod]
    public void PoolMaintainsOrderWhenTheFirstReaderChangesEveryRound()
    {
        var root = new RandomSamples(new RandomStreams());
        var a = new RandomSamples.Input(1, 100, 42);
        var b = new RandomSamples.Input(1, 500, 42);
        var left = new Random(42);
        var right = new Random(42);
        for (int pass = 0; pass < 24; pass++)
        {
            root.Clear();
            var pending = root.Stage();
            int Draw(RandomSamples.Input args) =>
                pending.Draw("source", args, 42, rng => rng.Next(1, (int)args.B + 1));
            if (pass % 2 == 0) Draw(b);
            int x = Draw(a);
            int y = Draw(b);
            pending.CopyTo(root);
            Assert.AreEqual(left.Next(1,101), x);
            Assert.AreEqual(right.Next(1,501), y);
            Assert.AreEqual(x, root.Draw<int>("source", a, 42, _ => throw new InvalidOperationException("unexpected redraw")));
        }
    }
}
