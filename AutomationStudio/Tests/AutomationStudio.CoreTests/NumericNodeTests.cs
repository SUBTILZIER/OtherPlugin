using System.Drawing;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class NumericNodeTests
{
    private static NumberNodeViewModel MathNode(NodeKind kind, params double[] values)
    {
        var spec = NumericCatalog.Find(kind)!;
        return new(Guid.NewGuid().ToString("N"), spec,
            values.Select((value, i) => (key: spec.Arguments[i].Name, value)).ToDictionary(p => p.key, p => p.value));
    }

    private static object[] Read(NumberNodeViewModel node, int count = 1)
    {
        var runtime = NodeSerializer.ToRuntimeNode(node);
        return GraphRuntimeExecutor.PreviewNumbers(new([runtime], []), node.Id, count, CancellationToken.None);
    }

    private static GraphEditorService Canvas(params NodeBaseViewModel[] nodes)
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        foreach (var node in nodes) editor.AddNode(node);
        return editor;
    }

    private static void Link(GraphEditorService canvas, NodeBaseViewModel a, string from, NodeBaseViewModel b, string to)
    {
        var source = a.OutputPins.Single(p => p.Name == from);
        var target = b.InputPins.Single(p => p.Name == to);
        Assert.IsTrue(canvas.CanConnect(source, target, out string reason), reason);
        canvas.CreateConnection(source, target);
        canvas.UpdatePinConnectionStates();
    }

    private static ContentAssetViewModel Script(GraphFileModel graph)
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = graph;
        script.EventGraphs.Add(main);
        return script;
    }

    [TestMethod]
    public void AllMathNodesAreDataOnlyAndRoundTripThroughTheRegistryAndSnapshots()
    {
        var registry = NodeRegistry.CreateDefault();
        foreach (var spec in NumericCatalog.All)
        {
            var node = MathNode(spec.Kind);
            Assert.IsTrue(NodeTraits.IsPure(node.NodeKind));
            Assert.IsFalse(NodeTraits.IsToDoTarget(node.NodeKind));
            Assert.IsFalse(NodeTraits.ShouldAssignNodeNumber(node.NodeKind));
            Assert.IsTrue(node.InputPins.Concat(node.OutputPins).All(p => p.IsData));
            Assert.AreEqual(spec.Output, node.OutputPins.Single().Kind);
            Assert.IsTrue(registry.TryGetDefinition(spec.Kind, out var definition));
            Assert.AreEqual(spec.Arguments.Length, definition.DefaultValues.Count);
            var saved = NodeSerializer.ToFileModel(node);
            var copy = GraphModelCopyMapper.Copy(saved);
            var json = JsonSerializer.Serialize(copy);
            string first = spec.Arguments[0].Name;
            saved.NumericInputs![first] += 2;
            Assert.AreNotEqual(saved.NumericInputs[first], copy.NumericInputs![first]);
            var reloaded = (NumberNodeViewModel)NodeSerializer.FromFileModel(JsonSerializer.Deserialize<NodeFileModel>(json)!)!;
            Assert.AreEqual(node.Default(first), reloaded.Default(first));
            Assert.AreEqual(spec.Output, reloaded.OutputPins.Single().Kind);
            var value = Read(reloaded).Single();
            Assert.IsTrue(spec.Output switch
            {
                PinKind.Integer => value is int,
                PinKind.Float => value is double,
                PinKind.Boolean => value is bool,
                PinKind.Vector2D => value is Point,
                _ => false,
            }, spec.Title);
        }
    }

    [TestMethod]
    public void RandomIntegerIncludesBothEndsAndHandlesInt32Extremes()
    {
        Assert.AreEqual(int.MaxValue, Read(MathNode(NodeKind.RandomInteger, int.MaxValue, int.MaxValue)).Single());
        Assert.AreEqual(int.MinValue, Read(MathNode(NodeKind.RandomInteger, int.MinValue, int.MinValue)).Single());
        var wide = Read(MathNode(NodeKind.RandomInteger, int.MinValue, int.MaxValue), 64);
        Assert.IsTrue(wide.All(x => x is int));
        var negative = Read(MathNode(NodeKind.RandomInteger, -17, -5), 100);
        Assert.IsTrue(negative.Cast<int>().All(x => x is >= -17 and <= -5));
    }

    [TestMethod]
    public void RandomFloatSupportsNegativeBoundsEqualEndsAndNearDoubleLimits()
    {
        var samples = Read(MathNode(NodeKind.RandomFloat, -1.25, .007), 128);
        Assert.IsTrue(samples.Cast<double>().All(x => x is >= -1.25 and < .007));
        Assert.AreEqual(-.5, Read(MathNode(NodeKind.RandomFloat, -.5, -.5)).Single());
        Assert.AreEqual(double.MinValue, NumericEvaluator.RandomBetween(double.MinValue, double.MaxValue, 0));
        Assert.AreEqual(0d, NumericEvaluator.RandomBetween(double.MinValue, double.MaxValue, .5));
        Assert.IsLessThan(double.MaxValue, NumericEvaluator.RandomBetween(double.MinValue, double.MaxValue, 1));
        Assert.AreEqual(1d, NumericEvaluator.RandomBetween(1, Math.BitIncrement(1), .9999));
    }

    [TestMethod]
    public void ChanceHasDeterministicEndpoints()
    {
        Assert.IsTrue(Read(MathNode(NodeKind.RandomChance, 0), 32).All(x => x is false));
        Assert.IsTrue(Read(MathNode(NodeKind.RandomChance, 100), 32).All(x => x is true));
    }

    [TestMethod]
    [DataRow(NodeKind.MathAdd, 2.5, -1, 0, 1.5)]
    [DataRow(NodeKind.MathSubtract, 2.5, -1, 0, 3.5)]
    [DataRow(NodeKind.MathMultiply, -2.5, 3, 0, -7.5)]
    [DataRow(NodeKind.MathDivide, 7, 2, 0, 3.5)]
    [DataRow(NodeKind.MathModulo, -5, 3, 0, -2)]
    [DataRow(NodeKind.MathModulo, int.MinValue, -1, 0, 0)]
    [DataRow(NodeKind.MathAbs, -9.25, 0, 0, 9.25)]
    [DataRow(NodeKind.MathClamp, 4, 1, 2.5, 2.5)]
    [DataRow(NodeKind.MathLerp, -4, 12, .25, 0)]
    [DataRow(NodeKind.MathLerp, 3, 5, 1.5, 6)]
    [DataRow(NodeKind.MathMin, -3, -12.2, 0, -12.2)]
    [DataRow(NodeKind.MathMax, -3, -12.2, 0, -3)]
    [DataRow(NodeKind.MathRound, -2.5, 0, 0, -3)]
    [DataRow(NodeKind.MathFloor, -1.1, 0, 0, -2)]
    [DataRow(NodeKind.MathCeiling, -1.1, 0, 0, -1)]
    public void ArithmeticIsTypedAndConsistent(NodeKind kind, double a, double b, double c, double result)
    {
        double[] inputs = [a, b, c];
        var node = MathNode(kind, inputs[..NumericCatalog.Find(kind)!.Arguments.Length]);
        Assert.AreEqual(result, Convert.ToDouble(Read(node).Single()), 1e-10);
    }

    [TestMethod]
    public void MakePointRoundsAndPreservesNegativeScreenOrigins()
    {
        Assert.AreEqual(new Point(-241, 70), Read(MathNode(NodeKind.MakePoint, -240.5, 69.9)).Single());
        Assert.AreEqual(true, Read(MathNode(NodeKind.InRange, 3.5, -4, 3.5)).Single());
    }

    [TestMethod]
    public void RejectBadRangesAndOverflowRatherThanInventingAValue()
    {
        foreach (var node in new[]
        {
            MathNode(NodeKind.RandomInteger, 9, 3), MathNode(NodeKind.RandomInteger, .1, 8),
            MathNode(NodeKind.RandomFloat, 4.1, -2), MathNode(NodeKind.RandomChance, -1),
            MathNode(NodeKind.MathDivide, 2, 0), MathNode(NodeKind.MathModulo, 6, 0),
            MathNode(NodeKind.MathClamp, 1, 4, 2), MathNode(NodeKind.MathMultiply, double.MaxValue, 2),
            MathNode(NodeKind.MathRound, (double)int.MaxValue + 1), MathNode(NodeKind.FloatConstant, double.PositiveInfinity),
        })
            Assert.ThrowsExactly<PureNodeEvaluationException>(() => Read(node), node.Title);
    }

    [TestMethod]
    public void ConnectedBoundsReplaceDefaultsAndKeepOriginalValuesWhenDisconnected()
    {
        var min = MathNode(NodeKind.IntegerConstant, -3);
        var max = MathNode(NodeKind.FloatConstant, .5);
        var random = MathNode(NodeKind.RandomFloat, 12, 14);
        var editor = Canvas(min, max, random);
        Link(editor, min, "value", random, "min");
        Link(editor, max, "value", random, "max");
        Assert.IsNull(random.ValidationError);
        var fields = new InspectorViewModel();
        var provider = new NumberInspectorProvider();
        provider.Load(random, fields);
        Assert.IsFalse(fields.Find("min")!.IsEnabled);
        fields.Find("min")!.Value = "999";
        provider.Apply(random, fields);
        Assert.AreEqual(12d, random.Default("min"));
        var result = GraphRuntimeExecutor.PreviewNumbers(editor.BuildExecutionPlan(), random.Id, 64, default);
        Assert.IsTrue(result.Cast<double>().All(x => x is >= -3 and < .5));
        editor.ClearConnectionsForPin(random.FindPin("min")!);
        editor.UpdatePinConnectionStates();
        Assert.IsTrue(random.FindPin("min")!.ShowsLiteral);
        Assert.AreEqual(12d, random.Default("min"));
    }

    [TestMethod]
    public void DelayConsumesBothKindsAndPrintsTheSampleItActuallyUsed()
    {
        var graph = StarterGraph.CreateDataFlow("random");
        var random = graph.Nodes.Single(n => n.NodeTypeKey == "random_integer_in_range");
        random.NumericInputs!["min"] = 1;
        random.NumericInputs["max"] = 2;
        var script = Script(graph);
        Assert.IsTrue(new GraphCompileService().CompileAsset([script], script).Success);
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(prepared.Success);
        Assert.IsFalse(prepared.Reachability.RequiresPython);
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor { Journal = journal };
        var run = runtime.Execute(prepared.MainPlan!, ".", prepared.AssetLibrary!, default, new(new()));
        Assert.IsTrue(run.Success);
        var rows = journal.Snapshot();
        Assert.HasCount(3, rows);
        string sample = rows[1].Values!.MathValues![random.Id];
        // The integer sample widens on the Float input; the delay emits an Integer.
        Assert.AreEqual(sample + ".0", rows[1].Values!.Inputs["delay_ms"]);
        Assert.AreEqual(sample, rows[1].Values!.Outputs["duration_ms"]);
        Assert.AreEqual(sample, rows[2].Values!.Inputs["message"]);

        var frac = MathNode(NodeKind.RandomFloat, 2.5, 2.5);
        var delay = new DelayNodeViewModel("delay");
        var editor = Canvas(frac, delay);
        Link(editor, editor.Nodes[0], "exec_out", delay, "exec_in");
        Link(editor, frac, "value", delay, "delay_ms");
        Assert.IsTrue(runtime.Execute(editor.BuildExecutionPlan(), ".").Success);
        StringAssert.Contains(journal.Snapshot().Last().Message, "3ms");
    }

    [TestMethod]
    public void FanOutSharesOneDrawPerConsumerEvenViaDataReroutes()
    {
        var random = MathNode(NodeKind.RandomFloat, -100000, 100000);
        var route = new RerouteNodeViewModel("r", PinKind.Float);
        var difference = MathNode(NodeKind.MathSubtract);
        var g = Canvas(random, route, difference);
        Link(g, random, "value", difference, "a");
        Link(g, random, "value", route, "in");
        Link(g, route, "out", difference, "b");
        var samples = GraphRuntimeExecutor.PreviewNumbers(g.BuildExecutionPlan(), difference.Id, 64, default);
        Assert.IsTrue(samples.Cast<double>().All(x => x == 0));
    }

    [TestMethod]
    public void CompilingAndConnectingDetectCyclesThroughReroutes()
    {
        var a = MathNode(NodeKind.MathMultiply);
        var b = MathNode(NodeKind.MathAdd);
        var via = new RerouteNodeViewModel("via", PinKind.Float);
        var g = Canvas(a, via, b);
        Link(g, a, "value", via, "in");
        Link(g, via, "out", b, "a");
        Assert.IsFalse(g.CanConnect(b.FindPin("value")!, a.FindPin("a")!, out _));
        g.CreateConnection(b.FindPin("value")!, a.FindPin("a")!);
        var script = Script(g.ExportGraphModel("cycle"));
        var check = new GraphCompileService().CompileAsset([script], script);
        Assert.IsFalse(check.Success);
        Assert.IsTrue(check.Issues.Any(i => i.Message.Contains("环路") && i.NodeId is not null));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() =>
            GraphRuntimeExecutor.PreviewNumbers(g.BuildExecutionPlan(), b.Id, 1, default));
    }

    [TestMethod]
    public void RuntimeDependentPreviewDoesNotRunTheProducer()
    {
        var number = MathNode(NodeKind.MathAdd);
        var delay = new DelayNodeViewModel("wait");
        var g = Canvas(delay, number);
        Link(g, delay, "duration_ms", number, "a");
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            GraphRuntimeExecutor.PreviewNumbers(g.BuildExecutionPlan(), number.Id, 1, default));
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            GraphRuntimeExecutor.PreviewNumbers(g.BuildExecutionPlan(), number.Id, 1, new CancellationToken(true)));
    }

    [TestMethod]
    public void MissingAndNegativeSourcesStopInsteadOfSleepingForTheFallback()
    {
        var disabled = new DelayNodeViewModel("unused") { Disabled = true };
        var negative = MathNode(NodeKind.IntegerConstant, -1);
        var consumer = new DelayNodeViewModel("delay") { DelayMs = 5 };
        var editor = Canvas(disabled, negative, consumer);
        Link(editor, editor.Nodes[0], "exec_out", consumer, "exec_in");
        var executor = new GraphRuntimeExecutor();
        Link(editor, negative, "value", consumer, "delay_ms");
        Assert.IsFalse(executor.Execute(editor.BuildExecutionPlan(), ".").Success);
        Link(editor, disabled, "duration_ms", consumer, "delay_ms");
        Assert.IsFalse(executor.Execute(editor.BuildExecutionPlan(), ".").Success);
    }

    [TestMethod]
    public void RangeInputRoundTripAndCodePreviewFollowReroutes()
    {
        var graph = StarterGraph.CreateDataFlow("练习");
        var editor = new GraphEditorService();
        editor.LoadFromModel(graph);
        var random = editor.Nodes.OfType<NumberNodeViewModel>().Single();
        var delay = editor.Nodes.OfType<DelayNodeViewModel>().Single();
        var route = new RerouteNodeViewModel("route", PinKind.Integer);
        editor.AddNode(route);
        Link(editor, random, "value", route, "in");
        Link(editor, route, "out", delay, "delay_ms");
        var code = new FinalCodePreviewGenerator().Generate(editor.BuildExecutionPlan(), "demo", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        StringAssert.Contains(code.Text, "delay_ms(random_integer_in_range(200, 800))");
        Assert.IsFalse(GraphEditorService.CompatibleKinds(PinKind.Float, PinKind.Integer));
        Assert.IsFalse(GraphEditorService.CompatibleKinds(PinKind.Boolean, PinKind.Float));
        Assert.IsFalse(GraphEditorService.CompatibleKinds(PinKind.Execution, PinKind.String));
        Assert.IsTrue(GraphEditorService.CompatibleKinds(PinKind.Integer, PinKind.Float));
    }

    [TestMethod]
    public void NumericLoopExposesZeroBasedIndices()
    {
        var range = MathNode(NodeKind.RandomInteger, 3, 3);
        var loop = new ForLoopNodeViewModel("for") { LoopCount = 9 };
        var log = new PrintLogNodeViewModel("log");
        var editor = Canvas(range, loop, log);
        Link(editor, editor.Nodes[0], "exec_out", loop, "exec_in");
        Link(editor, range, "value", loop, "loop_count");
        Link(editor, loop, "exec_loop_body", log, "exec_in");
        Link(editor, loop, "index", log, "message");
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        Assert.IsTrue(executor.Execute(editor.BuildExecutionPlan(), ".").Success);
        var rows = journal.Snapshot().Where(s => s.NodeId == "log").ToArray();
        Assert.HasCount(3, rows);
        for (int i = 0; i < rows.Length; i++) StringAssert.EndsWith(rows[i].Message, i.ToString());
    }

    [TestMethod]
    public void SteppedRandomSamplesDiscreteValuesAndKeepsFullIntegerBounds()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Read(MathNode(NodeKind.RandomSteppedInteger), 129));
        var values = Read(MathNode(NodeKind.RandomSteppedInteger, -5, 11, 5), 128).Cast<int>().ToArray();
        Assert.IsTrue(values.All(x => x is -5 or 0 or 5 or 10));
        Assert.AreEqual(-15, Read(MathNode(NodeKind.RandomSteppedInteger, -15, -10, 20)).Single());
        Assert.IsTrue(Read(MathNode(NodeKind.RandomSteppedInteger, int.MinValue, int.MaxValue, int.MaxValue), 128)
            .All(x => x is int.MinValue or -1 or 2147483646));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() =>
            Read(MathNode(NodeKind.RandomSteppedInteger, 0, 50, 0)));
    }

    [TestMethod]
    public void MappingAndNormalizationHandleReversedRangesAndOverflowingSubtractions()
    {
        static double Map(double x, double a, double b, double c, double d) =>
            (double)Read(MathNode(NodeKind.MapRangeClamped, x, a, b, c, d)).Single();
        Assert.AreEqual(650, Map(.25, 0, 1, 800, 200), 1e-9);
        Assert.AreEqual(650, Map(.25, 1, 0, 200, 800), 1e-9);
        Assert.AreEqual(200d, Map(3, 0, 1, 800, 200));
        Assert.AreEqual(800d, Map(-2, 0, 1, 800, 200));
        Assert.AreEqual(0d, Map(0, -double.MaxValue, double.MaxValue, double.MaxValue, -double.MaxValue));
        Assert.AreEqual(-1d, Read(MathNode(NodeKind.NormalizeRange, 4, 3, 2)).Single());
        Assert.IsNotNull(MathNode(NodeKind.NormalizeRange, 1, 2, 2).ValidationError);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Map(10, 3, 3, 0, 1));
        Assert.AreEqual(-2, Read(MathNode(NodeKind.MathTruncate, -2.8)).Single());
        Assert.AreEqual(350d, Read(MathNode(NodeKind.SnapToStep, 347, 50)).Single());
        Assert.AreEqual(-.5d, Read(MathNode(NodeKind.SnapToStep, -.25, .5)).Single());
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Read(MathNode(NodeKind.SnapToStep, 12, -1)));
    }

    [TestMethod]
    public void SelectionSkipsUnusedInputsAndPreservesIntegerOutputType()
    {
        var choice = MathNode(NodeKind.SelectInteger, 0, 3, 4);
        Assert.AreEqual(4, Read(choice).Single());
        Assert.IsTrue(choice.TrySetDefault("condition", 1));
        Assert.IsFalse(choice.TrySetDefault("condition", .5));
        Assert.AreEqual(3, Read(choice).Single());

        var chance = MathNode(NodeKind.RandomChance, 100);
        var select = MathNode(NodeKind.SelectFloat, 0, .375, -1);
        var divider = MathNode(NodeKind.MathDivide, 1, 0);
        var editor = Canvas(chance, divider, select);
        Link(editor, chance, "value", select, "condition");
        Link(editor, divider, "value", select, "b");
        Assert.AreEqual(.375d, GraphRuntimeExecutor.PreviewNumbers(editor.BuildExecutionPlan(), select.Id, 1, default).Single());
        chance.TrySetDefault("chance", 0);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() =>
            GraphRuntimeExecutor.PreviewNumbers(editor.BuildExecutionPlan(), select.Id, 1, default));
    }

    [TestMethod]
    public void RoundingIsExplicitUndoableAndCannotCloseACycle()
    {
        var source = MathNode(NodeKind.RandomFloat, 1.5, 1.5);
        source.X = 10; source.Y = 340;
        var target = new ForLoopNodeViewModel("target") { X = 660, Y = 340 };
        var old = MathNode(NodeKind.IntegerConstant, 5);
        var graph = Canvas(source, target, old);
        Link(graph, old, "value", target, "loop_count");
        var factory = new NodeFactory();
        factory.ResetCounter(10);
        var output = source.FindPin("value")!;
        var input = target.FindPin("loop_count")!;
        Assert.IsFalse(graph.CanConnect(output, input, out _));
        Assert.IsTrue(NumericSourceBuilder.CanInsertRounding(graph, output, input));
        Assert.IsNull(NumericSourceBuilder.InsertRounding(graph, factory, output, input, NodeKind.RandomInteger));
        Assert.AreSame(old, graph.Connections.Single().SourcePin.Owner);
        var commands = new GraphCommandService(graph, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        NumberNodeViewModel? bridge = null;
        commands.Execute("convert", () =>
            bridge = NumericSourceBuilder.InsertRounding(graph, factory, output, input, NodeKind.MathFloor));
        Assert.IsNotNull(bridge);
        Assert.IsTrue(bridge.X > source.X + source.Width && bridge.X + bridge.Width < target.X);
        Assert.AreEqual(2, graph.Connections.Count);
        Assert.AreEqual(1, GraphRuntimeExecutor.PreviewNumbers(graph.BuildExecutionPlan(), bridge.Id, 1, default).Single());
        Assert.IsTrue(commands.Undo());
        Assert.AreEqual(old.Id, graph.Connections.Single().SourcePin.Owner.Id);
        Assert.IsFalse(NumericSourceBuilder.CanInsertRounding(graph, output, input), "stale menu after undo");

        var a = MathNode(NodeKind.MathAdd);
        var mod = MathNode(NodeKind.MathModulo);
        var second = Canvas(a, mod);
        Link(second, mod, "value", a, "a");
        Assert.IsFalse(NumericSourceBuilder.CanInsertRounding(second, a.FindPin("value")!, mod.FindPin("b")!));
    }
}
