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
