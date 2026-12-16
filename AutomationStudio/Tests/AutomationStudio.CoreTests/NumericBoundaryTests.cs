using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class NumericBoundaryTests
{
    [TestMethod]
    public void ExistingFloatTextKeepsItsOriginalWireAndNewArgumentsAreNumeric()
    {
        Assert.AreEqual(GraphParameterType.Float, System.Text.Json.JsonSerializer.Deserialize<GraphParameterType>("2"));
        Assert.AreEqual(GraphParameterType.String, System.Text.Json.JsonSerializer.Deserialize<GraphParameterType>("6"));
        Assert.AreEqual(PinKind.String, GraphParameterDefinition.PinFor(GraphParameterType.Float));
        Assert.AreEqual(PinKind.Integer, GraphParameterDefinition.PinFor(GraphParameterType.Integer));
        Assert.AreEqual(PinKind.Float, GraphParameterDefinition.PinFor(GraphParameterType.Real));
        Assert.IsFalse(GraphParameterDefinition.TryNumber(GraphParameterType.Integer, "1.5", out _));
        Assert.IsFalse(GraphParameterDefinition.TryNumber(GraphParameterType.Real, "Infinity", out _));
        Assert.IsTrue(GraphParameterDefinition.TryNumber(GraphParameterType.Real, "-0.125", out var value));
        Assert.AreEqual(-.125, value);
    }

    [TestMethod]
    public void ExtractDelayWithRandomInputAndPassBackTheActualInteger()
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        script.EventGraphs.Add(main);
        var editor = new GraphEditorService();
        editor.LoadFromModel(StarterGraph.CreateDataFlow(main.Name));
        var random = editor.Nodes.OfType<NumberNodeViewModel>().Single();
        random.TrySetDefault("min", 4);
        random.TrySetDefault("max", 4);
        foreach (var n in editor.Nodes) n.IsSelected = n.NodeKind == NodeKind.Delay;
        var factory = new NodeFactory();
        factory.ResetCounter(4);
        var change = FunctionExtraction.Plan(editor, factory, "等待一次");
        Assert.AreEqual(GraphParameterType.Real, change.Call.InputParameters.Single().Type);
        Assert.AreEqual(GraphParameterType.Integer, change.Call.OutputParameters.Single().Type);
        var history = new GraphCommandService(editor, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        history.Extract(change, new(script.Functions, script.EventGraphs, change.Function, main.Id));
        main.Graph = editor.ExportGraphModel(main.Name);
        var compiled = new GraphCompileService().CompileAsset([script], script);
        Assert.IsTrue(compiled.Success, string.Join(" / ", compiled.Issues.Select(i => i.Message)));
        Assert.AreEqual(0, compiled.RemovedConnections);
        var run = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(run.Success);
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        Assert.IsTrue(executor.Execute(run.MainPlan!, ".", run.AssetLibrary!).Success);
        Assert.IsTrue(journal.Snapshot().Any(step => step.Message.Contains("4ms")));
        StringAssert.EndsWith(journal.Snapshot().Last().Message, "4");
        Assert.IsTrue(history.Undo());
        Assert.AreEqual(0, script.Functions.Count);
        Assert.AreEqual(4, editor.Connections.Count);
    }

    [TestMethod]
    public void PaletteUnderstandsCompoundSearchAndVariableTypes()
    {
        var registry = NodeRegistry.CreateDefault();
        Assert.IsTrue(registry.TryGetDefinition(NodeKind.RandomFloat, out var result));
        Assert.IsTrue(NodePaletteController.MatchesFilter(result, "随机 浮点"));
        Assert.IsTrue(NodePaletteController.MatchesFilter(result, "random Float range"));
        Assert.IsFalse(NodePaletteController.MatchesFilter(result, "随机 整数"));
        var pin = new DelayNodeViewModel("a").FindPin("delay_ms")!;
        Assert.AreEqual(0, NodePaletteController.ConnectionRank(result, pin));
        Assert.IsTrue(registry.TryGetDefinition(NodeKind.RandomInteger, out var integer));
        Assert.AreEqual(1, NodePaletteController.ConnectionRank(integer, pin));
        Assert.IsTrue(registry.TryGetDefinition(NodeKind.GetVariable, out var variable));
        Assert.AreEqual(0, NodePaletteController.ConnectionRank(variable, pin));
        Assert.IsTrue(registry.TryGetDefinition(NodeKind.If, out var branch));
        Assert.AreEqual(-1, NodePaletteController.ConnectionRank(branch, pin));
    }

    [TestMethod]
    public void PreferencesAreStableKeysAndDoNotShareMutableCollections()
    {
        var settings = new AppSettings
        {
            FavoriteNodes = ["delay", "Delay", "random_integer_in_range", "bogus", "start", "comment"],
            RecentNodes = ["set_variable", "random_float_in_range"],
        };
        settings.Normalize();
        CollectionAssert.AreEqual(new[] { "delay", "random_integer_in_range" }, settings.FavoriteNodes);
        CollectionAssert.AreEqual(new[] { "random_float_in_range" }, settings.RecentNodes);
        var copy = settings.Clone();
        copy.FavoriteNodes.Clear();
        Assert.HasCount(2, settings.FavoriteNodes);
    }

    [TestMethod]
    public void NumericSourceShortcutNeverReplacesAnExistingWire()
    {
        var editor = new GraphEditorService();
        var factory = new NodeFactory();
        var delay = (DelayNodeViewModel)factory.CreateNode(NodeKind.Delay, 500, 100);
        delay.DelayMs = 800;
        editor.AddNode(delay);
        var source = NumericSourceBuilder.Attach(editor, factory, delay);
        Assert.IsNotNull(source);
        Assert.AreEqual(400d, source.Default("min"));
        Assert.AreEqual(1200d, source.Default("max"));
        Assert.IsNull(NumericSourceBuilder.Attach(editor, factory, delay));
        Assert.AreSame(source, NumericSourceBuilder.Source(editor, delay, "delay_ms"));
        Assert.IsNull(InlineNodeValue.Read(delay));
        Assert.IsNotNull(InlineNodeValue.Apply(delay, "5"));
        Assert.AreEqual(800, delay.DelayMs);
        Assert.AreEqual(1, editor.Connections.Count);
    }

    [TestMethod]
    public void LegacyDelayAndForLoopRoundTripWithNewPinsAndNoExtraConnections()
    {
        var d = (DelayNodeViewModel)NodeSerializer.FromFileModel(new() { NodeTypeKey = "delay", Id = "d", DelayMs = 40 })!;
        var loop = (ForLoopNodeViewModel)NodeSerializer.FromFileModel(new() { NodeTypeKey = "for_loop", Id = "f", LoopCount = 7 })!;
        Assert.AreEqual(40, d.DelayMs);
        Assert.AreEqual(7, loop.LoopCount);
        Assert.AreEqual("exec_in", loop.InputPins[0].Name);
        Assert.AreEqual("end_condition", loop.InputPins[1].Name);
        Assert.AreEqual("exec_completed", loop.OutputPins[1].Name);
        Assert.AreEqual("exec_out", d.OutputPins[0].Name);
        Assert.AreEqual("40", InlineNodeValue.Read(d));
        Assert.AreEqual("7", InlineNodeValue.Read(loop));
    }
}
