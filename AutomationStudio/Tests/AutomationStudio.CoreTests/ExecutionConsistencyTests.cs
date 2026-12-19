using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ExecutionConsistencyTests
{
    private sealed class Probe : IMouseAdapter
    {
        internal int Clicks;
        internal List<Point> Moves { get; } = [];
        public void MoveTo(Point point) => Moves.Add(point);
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => Clicks++;
        public Point GetPosition() => throw new NotSupportedException();
        public void ExecuteScroll(ScrollWheelAction action, int speed, int intervalMs, int durationMs, CancellationToken ct)
            => throw new NotSupportedException();
        public GraphRuntimeExecutor Executor() =>
            new(new RuntimeAdapters(this, null!, null!, null!, null!, null!), NodeRegistry.CreateDefault());
    }

    [TestMethod]
    [DataRow("35O,217", false)]
    [DataRow("35O,217", true)]
    [DataRow(",217", false)]
    [DataRow("1,2,3", false)]
    [DataRow("NaN,1", false)]
    [DataRow("Infinity,0", false)]
    [DataRow("2147483648,1", true)]
    [DataRow("-2147483649,1", false)]
    public void InvalidFunctionCoordinatesAreRejectedBeforeActions(string literal, bool useReturn)
    {
        var g = new BlueprintGraph();
        var parameter = new GraphParameterDefinition { Type = GraphParameterType.Vector2D, Name = "位置", DefaultValue = literal };
        var fn = new GraphEditorService();
        fn.NewFunctionGraph();
        var entry = fn.Nodes.OfType<FunctionEntryNodeViewModel>().Single();
        var end = fn.Nodes.OfType<FunctionReturnNodeViewModel>().Single();
        var definition = useReturn ? (ParameterNodeBaseViewModel)end : entry;
        definition.Parameters.Add(parameter);
        definition.SyncPins();
        var call = g.Factory.CreateFunctionCallNode("target", "坐标测试", entry.Parameters, end.Parameters, 0, 0);
        g.Canvas.AddNode(call);
        g.Link(g.Start, call);
        var issues = new GraphValidator().Validate(g.Reload(false)).Issues;
        Assert.IsTrue(issues.Any(i => i.NodeId == call.Id && i.Message.Contains("坐标")));
        Assert.IsTrue(new GraphValidator().Validate(fn.BuildExecutionPlan(), GraphPlanEntryKind.Function)
            .Issues.Any(i => i.NodeId == definition.Id && i.Message.Contains("坐标")));
    }

    [TestMethod]
    [DataRow(MouseClick)]
    [DataRow(MouseMove)]
    public void UnsafeCoordinatesNeverReachDeviceEvenWithoutPreflight(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var node = g.Add(kind);
        g.Link(g.Start, node);
        if (node is MouseClickNodeViewModel click) click.PositionX = 2147483648d;
        else ((MouseMoveNodeViewModel)node).PositionX = 2147483648d;
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        script.EventGraphs.Add(main);
        Assert.IsFalse(ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id).Success);
        var plan = g.Reload(false);
        Assert.IsTrue(new GraphValidator().Validate(plan).HasErrors);
        var probe = new Probe();
        Assert.IsFalse(probe.Executor().Execute(plan, ".").Success);
        Assert.IsEmpty(probe.Moves);
        Assert.AreEqual(0, probe.Clicks);
    }

    [TestMethod]
    [DataRow(12.5, -20.5, 13, -21)]
    [DataRow(0d, 0d, 0, 0)]
    [DataRow(-1920d, 60d, -1920, 60)]
    public void ManualAndCalculatedPositionsAgree(double x, double y, int expectedX, int expectedY)
    {
        var g = new BlueprintGraph();
        var click = (MouseClickNodeViewModel)g.Add(MouseClick);
        click.OperationMode = PressReleaseMode.Click;
        click.PositionX = x;
        click.PositionY = y;
        var manual = (MouseMoveNodeViewModel)g.Add(MouseMove);
        manual.PositionX = x;
        manual.PositionY = y;
        var wired = g.Add(MouseMove);
        g.Link(g.Start, click);
        g.Link(click, manual);
        g.Link(manual, wired);
        g.Link(g.Number(MakePoint, x, y), wired, "value", "position");
        var probe = new Probe();
        Assert.IsTrue(probe.Executor().Execute(g.Reload(), ".").Success);
        var expected = new Point(expectedX, expectedY);
        CollectionAssert.AreEqual(new[] { expected, expected, expected }, probe.Moves);
        Assert.AreEqual(1, probe.Clicks);
        Assert.IsTrue(PixelCoordinates.TryParse(FormattableString.Invariant($"({x}, {y})"), out var parsed));
        Assert.AreEqual(expected, parsed);
    }

    [TestMethod]
    [DataRow(ForLoop)]
    [DataRow(ForEachLoop)]
    [DataRow(ForRange)]
    [DataRow(WhileLoop)]
    public void ConditionExitCannotFeedItsOwnBodyEvenThroughDataNodes(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = g.Add(kind);
        g.Link(g.Start, loop);
        var conversion = g.Tool(BooleanToText);
        g.Link(loop, conversion, IterationCatalog.ConditionExit, "input");
        var print = g.Print(loop, "", "exec_loop_body");
        g.Link(conversion, print, "value", "message");
        var result = new GraphValidator().Validate(g.Reload(false));
        Assert.IsTrue(result.HasErrors);
        Assert.IsTrue(result.Issues.Any(i => i.NodeId == print.Id && i.Message.Contains("条件退出")));
    }

    [TestMethod]
    [DataRow(LoopBreak)]
    [DataRow(LoopContinue)]
    public void ValidateEverySignalPathButAllowInnerCompletionInsideOuterLoop(NodeKind signal)
    {
        var g = new BlueprintGraph();
        var loop = g.Add(ForLoop);
        var marker = g.Add(signal);
        g.Link(g.Start, loop);
        g.Link(loop, marker, "exec_loop_body");
        g.Link(loop, marker, "exec_completed");
        Assert.IsTrue(new GraphValidator().Validate(g.Reload(false)).HasErrors);
        var good = new BlueprintGraph();
        var outer = good.Add(ForLoop);
        var inner = good.Add(ForLoop);
        good.Link(good.Start, outer);
        good.Link(outer, inner, "exec_loop_body");
        good.Link(inner, good.Add(signal), "exec_completed");
        good.Print(outer, "done", "exec_completed");
        good.Run("done");
    }

    [TestMethod]
    [DataRow(500)]
    [DataRow(2000)]
    public void LongLoopRetainsFinalComparisonWhenTraceRollsOver(int capacity)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = capacity + 1;
        var comparison = g.Number(IntegerGreaterEqual, 0, capacity);
        var branch = g.Add(If);
        g.Link(g.Start, loop);
        g.Link(loop, comparison, "index", "a");
        g.Link(comparison, loop, "value", "end_condition");
        g.Link(loop, branch, "exec_loop_body");
        g.Link(comparison, branch, "value", "condition");
        g.Link(loop, g.Print(loop, "", "exec_completed"), IterationCatalog.ConditionExit, "message");
        var journal = new ExecutionJournal { Limit = capacity };
        var runtime = new GraphRuntimeExecutor { Journal = journal };
        var result = runtime.Execute(g.Reload(), ".", new(new Dictionary<string, GraphExecutionPlan>(),
            new Dictionary<string, RuntimeCustomEventTarget>()), default, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        var rows = journal.Snapshot();
        Assert.HasCount(capacity, rows);
        Assert.AreEqual(3L, journal.Dropped);
        Assert.AreEqual(LoopExitReason.Condition, rows.Single(step => step.NodeId == loop.Id).LoopExit);
        Assert.IsTrue(DebugValues.LatestSamples(rows)[comparison.Id].Comparison!.Result);
        Assert.AreEqual("已输出：True", rows.Last().Message);
        CollectionAssert.AreEqual(rows.Select(r => r.RunStep).Order().ToArray(), rows.Select(r => r.RunStep).ToArray());
    }
}
