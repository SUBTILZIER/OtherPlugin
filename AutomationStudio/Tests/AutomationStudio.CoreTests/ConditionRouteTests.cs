using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ConditionRouteTests
{
    // Never send a key. Compare export/reload, editor compilation, and the
    // detached execution preflight before the first action could run.
    private static void Check(BlueprintGraph g, NodeBaseViewModel consumer, bool ok)
    {
        var asset = TestGraphFactory.Script();
        var graph = GraphStructureNormalizer.CreateMainEventGraph("main");
        graph.Graph = g.Canvas.ExportGraphModel(graph.Name);
        asset.EventGraphs.Add(graph);
        var model = GraphWorkspaceReadModel.Create([asset]);
        var build = ScriptBuild.Prepare(model, asset.Id);
        var run = model.ConfiguredPlan(asset.Id);
        foreach (var issues in new[] { new GraphValidator().Validate(g.Reload(false)).Issues, build.Issues, run.Issues })
        {
            var errors = issues.Where(i => i.Severity == GraphValidationSeverity.Error).ToList();
            Assert.AreEqual(ok, errors.Count == 0, string.Join("; ", errors.Select(i => i.Message)));
            if (!ok) Assert.IsTrue(errors.Any(i => i.NodeId == consumer.Id && i.Message.Contains("条件")));
        }
        Assert.AreEqual(ok, build.Success);
        Assert.AreEqual(ok, run.Success);
    }

    private static KeyboardNodeViewModel Action(BlueprintGraph g)
    {
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "X";
        return key;
    }

    private static ToDoNodeViewModel Jump(BlueprintGraph g, NodeBaseViewModel target)
    {
        var jump = (ToDoNodeViewModel)g.Add(ToDo);
        jump.TargetNodeTitle = target.Title;
        jump.TargetNodeNumber = target.NodeNumber;
        jump.TargetNodeId = target.Id;
        jump.ReturnAfterTarget = true;
        return jump;
    }

    [TestMethod]
    [DataRow("fork")]
    [DataRow("jump")]
    [DataRow("orphan")]
    [DataRow("orphan-join")]
    [DataRow("and")]
    [DataRow("or")]
    [DataRow("numeric")]
    [DataRow("reroute")]
    public void ADisconnectedNodeCannotHideAMissingSource(string mode)
    {
        var g = new BlueprintGraph();
        var before = Action(g);
        var producer = Action(g);
        var consumer = g.Add(If);
        g.Link(g.Start, before);
        g.Link(before, consumer);
        if (mode == "fork") g.Add(MultiThread);
        if (mode == "jump") Jump(g, before);
        if (mode.StartsWith("orphan"))
        {
            g.Link(g.Add(Delay), producer);
            if (mode == "orphan-join") g.Link(producer, consumer);
        }
        if (mode is "and" or "or")
        {
            var op = g.Add(mode == "and" ? BooleanAnd : BooleanOr);
            g.Link(producer, op, "result", "left");
            g.Link(op, consumer, "result", "condition");
        }
        else if (mode == "numeric")
        {
            var check = g.Number(IntegerGreater);
            g.Link(g.Add(Delay), check, "duration_ms", "a");
            g.Link(check, consumer, "value", "condition");
        }
        else if (mode == "reroute")
        {
            var relay = g.Factory.CreateRerouteNode(PinKind.Boolean, 0, 0);
            g.Canvas.AddNode(relay);
            g.Link(producer, relay, "result", "in");
            g.Link(relay, consumer, "out", "condition");
        }
        else g.Link(producer, consumer, "result", "condition");
        Check(g, consumer, false);
    }

    [TestMethod]
    [DataRow("later", false)]
    [DataRow("sibling", false)]
    [DataRow("failure", false)]
    [DataRow("prior", true)]
    [DataRow("joined", true)]
    [DataRow("external", true)]
    [DataRow("jump", true)]
    [DataRow("dynamic", true)]
    public void ReadOnlyAfterTheResultBecomesAvailable(string mode, bool ok)
    {
        var g = new BlueprintGraph();
        var producer = Action(g);
        var consumer = g.Add(If);
        g.Link(producer, consumer, "result", "condition");
        if (mode is "jump" or "dynamic")
        {
            var jump = Jump(g, producer);
            if (mode == "dynamic")
            {
                var get = (VariableNodeViewModel)g.Add(GetVariable);
                get.Binding = new("target", Type: PinKind.String, Literal: producer.Title);
                VariableDefinitions.Save(g.Canvas, null, get.Binding);
                g.Link(get, jump, "value", "target_title");
            }
            g.Link(g.Start, jump);
            g.Link(jump, consumer);
        }
        else if (mode is "prior" or "later")
        {
            var seq = g.Flow(Sequence);
            g.Link(g.Start, seq);
            g.Link(seq, mode == "prior" ? producer : consumer, FlowSpec.Path(0));
            g.Link(seq, mode == "prior" ? consumer : producer, FlowSpec.Path(1));
        }
        else
        {
            var fork = g.Add(MultiThread);
            if (mode == "external")
            {
                g.Link(g.Start, producer);
                g.Link(producer, fork);
            }
            else
            {
                g.Link(g.Start, fork);
                g.Link(fork, producer, MT.ThreadOutputPinName(1));
            }
            g.Link(fork, consumer, mode == "joined" ? MT.CompletedPinName :
                mode == "failure" ? MT.FailedPinName : MT.ThreadOutputPinName(2));
        }
        Check(g, consumer, ok);
    }

    [TestMethod]
    [DataRow("exec_reset", false)]
    [DataRow("exec_close", false)]
    [DataRow("exec_open", false)]
    [DataRow("exec_toggle", false)]
    [DataRow("exec_in", true)]
    public void GateCommandsDoNotRunTheOutputChain(string port, bool ok)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var gate = port == "exec_reset" ? g.Flow(DoOnce) : g.Flow(Gate, ("closed", "False"));
        var producer = Action(g);
        var consumer = g.Add(If);
        g.Link(g.Start, seq);
        g.Link(seq, gate, FlowSpec.Path(0), port);
        g.Link(gate, producer);
        g.Link(seq, consumer, FlowSpec.Path(1));
        g.Link(producer, consumer, "result", "condition");
        Check(g, consumer, ok);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DistinctEventsInTheSameGraphDoNotShareExecutionResults(bool same)
    {
        var g = new BlueprintGraph();
        var first = (CustomEventNodeViewModel)g.Add(CustomEvent);
        var other = (CustomEventNodeViewModel)g.Add(CustomEvent);
        first.Title = "alpha";
        other.Title = "beta";
        first.AddParameter();
        var consumer = g.Add(If);
        g.Link(first, consumer, first.Parameters.Single().Id, "condition");
        g.Link(same ? first : other, consumer);
        Check(g, consumer, same);
    }

    [TestMethod]
    [DataRow("lazy", true)]
    [DataRow("selected", false)]
    [DataRow("cold", true)]
    [DataRow("disabled", false)]
    [DataRow("result", true)]
    [DataRow("body", false)]
    [DataRow("index", true)]
    [DataRow("empty", true)]
    [DataRow("empty-range", true)]
    [DataRow("self-wait", false)]
    public void TestTheActiveInputInThisPass(string mode, bool ok)
    {
        var g = new BlueprintGraph();
        var producer = Action(g);
        NodeBaseViewModel consumer = g.Add(mode switch
        {
            "index" or "body" => ForLoop, "empty" => ForEachLoop,
            "empty-range" => ForRange, "self-wait" => WaitUntil, _ => If
        });
        switch (mode)
        {
            case "lazy":
            case "selected":
                var select = g.Tool(SelectBoolean);
                select.SetDefault("condition", (mode == "selected").ToString());
                g.Link(g.Start, consumer);
                g.Link(producer, select, "result", "a");
                g.Link(select, consumer, "value", "condition");
                break;
            case "cold":
                var route = (IfNodeViewModel)g.Add(If);
                route.ConditionValue = false;
                g.Link(g.Start, route);
                g.Link(route, consumer, "exec_true");
                g.Link(producer, consumer, "result", "condition");
                break;
            case "disabled":
                var setter = (VariableNodeViewModel)g.Add(SetVariable);
                setter.Binding = new("ok", Type: PinKind.Boolean, Literal: "True");
                setter.Disabled = true;
                g.Link(g.Start, setter);
                g.Link(setter, consumer);
                g.Link(setter, consumer, "value", "condition");
                break;
            case "result":
                producer.Disabled = true;
                g.Link(g.Start, producer);
                g.Link(producer, consumer);
                g.Link(producer, consumer, "result", "condition");
                break;
            case "index":
                var cmp = g.Number(IntegerEqual);
                g.Link(g.Start, consumer);
                g.Link(consumer, cmp, "index", "a");
                g.Link(cmp, consumer, "value", "end_condition");
                break;
            case "self-wait":
                var not = g.Add(BooleanNot);
                g.Link(g.Start, consumer);
                g.Link(consumer, not, "result", "value");
                g.Link(not, consumer, "result", "condition");
                break;
            default:
                if (mode == "empty-range") ((IterationNodeViewModel)consumer).SetBound("first_index", 7);
                g.Link(g.Start, consumer);
                g.Link(consumer, producer, FlowSemantics.Body);
                g.Link(producer, consumer, "result", "end_condition");
                break;
        }
        Check(g, consumer, ok);
    }

    [TestMethod]
    [DataRow(ForLoop, "once", true)]
    [DataRow(ForEachLoop, "once", true)]
    [DataRow(ForRange, "once", true)]
    [DataRow(ForLoop, "limit", true)]
    [DataRow(ForLoop, "break", true)]
    [DataRow(ForLoop, "continue", true)]
    [DataRow(ForLoop, "inner", true)]
    [DataRow(ForLoop, "reset", false)]
    [DataRow(ForLoop, "one-pass", false)]
    [DataRow(ForLoop, "dynamic", false)]
    public void AOneShotSourceDoesNotSupplyTheNextPass(NodeKind kind, string mode, bool warn)
    {
        var g = new BlueprintGraph();
        var loop = g.Add(kind);
        if (loop is ForLoopNodeViewModel count) count.LoopCount = mode == "one-pass" ? 1 : 2;
        if (kind == ForEachLoop) ((IterationNodeViewModel)loop).Items = """["a","b"]""";
        if (mode == "dynamic")
        {
            var get = (VariableNodeViewModel)g.Add(GetVariable);
            get.Binding = new("count", Type: PinKind.Integer, Literal: "1");
            VariableDefinitions.Save(g.Canvas, null, get.Binding);
            g.Link(get, loop, "value", "loop_count");
        }
        var seq = g.Flow(Sequence);
        var gate = mode == "limit" ? g.Flow(DoN, ("limit", "1")) : g.Flow(DoOnce);
        var producer = Action(g);
        var consumer = g.Add(If);
        if (mode == "inner")
        {
            var top = g.Flow(Sequence);
            g.Link(g.Start, top);
            g.Link(top, loop, FlowSpec.Path(0));
            g.Link(top, consumer, FlowSpec.Path(1));
        }
        else
        {
            g.Link(g.Start, loop);
            g.Link(seq, consumer);
        }
        g.Link(loop, seq, FlowSemantics.Body);
        if (mode == "reset") g.Link(seq, gate, FlowSpec.Path(0), "exec_reset");
        g.Link(seq, gate, FlowSpec.Path(1));
        g.Link(gate, producer);
        if (mode is "break" or "continue")
            g.Link(consumer, g.Add(mode == "break" ? LoopBreak : LoopContinue), "exec_true");
        g.Link(producer, consumer, "result", "condition");
        Check(g, consumer, true);
        var issues = new GraphValidator().Validate(g.Reload()).Issues;
        Assert.AreEqual(warn, issues.Any(i => i.NodeId == consumer.Id &&
            i.Severity == GraphValidationSeverity.Warning && i.Message.Contains("一次性门控")));
    }
}
