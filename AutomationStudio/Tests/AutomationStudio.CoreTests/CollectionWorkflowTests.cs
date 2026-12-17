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
public sealed class CollectionWorkflowTests
{
    private static (GraphEditorService Editor, NodeFactory Factory, StartNodeViewModel Entry) New()
    {
        var editor = new GraphEditorService(); var factory = new NodeFactory();
        var start = factory.CreateStartNode(); editor.AddNode(start);
        return (editor, factory, start);
    }

    private static void Wire(GraphEditorService g, NodeBaseViewModel a, NodeBaseViewModel b, string output = "exec_out", string input = "exec_in")
    {
        var source = a.OutputPins.Single(p => p.Name == output);
        var target = b.InputPins.Single(p => p.Name == input);
        Assert.IsTrue(g.CanConnect(source, target, out string reason), reason);
        g.CreateConnection(source, target);
    }

    private static string Run(GraphEditorService graph)
    {
        var plan = graph.BuildExecutionPlan();
        var errors = new GraphValidator().Validate(plan);
        Assert.IsFalse(errors.HasErrors, string.Join(", ", errors.Issues.Select(i => i.Message)));
        var journal = new ExecutionJournal(); var runtime = new GraphRuntimeExecutor { Journal = journal };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var result = runtime.Execute(plan, ".", limit.Token);
        Assert.IsTrue(result.Success, result.Message);
        return string.Join("|", journal.Snapshot().Where(row => row.Message.StartsWith("已输出：")).Select(row => row.Message[4..]));
    }

    [TestMethod]
    [DataRow("each", "第 0 项：X=120，Y=80|第 1 项：X=-24，Y=255|第 2 项：X=620，Y=360")]
    [DataRow("range", "[1] 200|[3] 400")]
    [DataRow("sum", "60")]
    [DataRow("cast", "-3.75 → -3 → -3.00")]
    public void ReadyToUseProjectsSurviveCompilationAndPreflight(string sample, string expected)
    {
        var script = TestGraphFactory.Script(); var item = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        script.EventGraphs.Add(item);
        item.Graph = sample switch
        {
            "each" => StarterGraph.CreatePointArray("main"),
            "range" => StarterGraph.CreateIndexedArray("main"),
            "sum" => StarterGraph.CreateAccumulator("main"),
            _ => StarterGraph.CreateConversion("main")
        };
        var compiled = new GraphCompileService().CompileAsset([script], script);
        Assert.IsTrue(compiled.Success); Assert.AreEqual(0, compiled.RemovedConnections);
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(prepared.Success);
        var journal = new ExecutionJournal(); var engine = new GraphRuntimeExecutor { Journal = journal };
        var result = engine.Execute(prepared.MainPlan!, ".", prepared.AssetLibrary!);
        Assert.IsTrue(result.Success);
        Assert.AreEqual(expected, string.Join("|", journal.Snapshot().Where(row => row.Title == "打印日志").Select(row => row.Message[4..])));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CountToRangeRetainsControlAndDataWires(bool dynamicCount)
    {
        var (g, f, entry) = New();
        var loop = (ForLoopNodeViewModel)f.CreateNode(NodeKind.ForLoop, 460, 60);
        loop.LoopCount = 3; loop.Breakpoint = true; loop.Annotation = new("note", "原循环");
        var print = f.CreateNode(NodeKind.PrintLog, 880, 60);
        var done = (PrintLogNodeViewModel)f.CreateNode(NodeKind.PrintLog, 880, 300);
        done.Message = "结束";
        g.AddNode(loop); g.AddNode(print); g.AddNode(done);
        if (dynamicCount)
        {
            var count = (NumberNodeViewModel)f.CreateNode(NodeKind.IntegerConstant, 0, 0);
            g.AddNode(count); count.TrySetDefault("literal", 3); Wire(g, count, loop, "value", "loop_count");
        }
        Wire(g, entry, loop); Wire(g, loop, print, "exec_loop_body"); Wire(g, loop, done, "exec_completed");
        Wire(g, loop, print, "index", "message");
        var oldNumber = loop.NodeNumber;
        var history = new GraphCommandService(g, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        Assert.AreEqual("0|1|2|结束", Run(g));
        history.Execute("改为范围", () => ArrayBlueprints.ConvertCount(g, f, loop));
        var range = g.Nodes.OfType<IterationNodeViewModel>().Single();
        Assert.AreEqual(oldNumber, range.NodeNumber); Assert.AreEqual(loop.Id, range.Id);
        Assert.IsTrue(range.Breakpoint); Assert.AreEqual(loop.Annotation, range.Annotation);
        Assert.AreEqual("0|1|2|结束", Run(g));
        Assert.AreEqual(dynamicCount, g.Nodes.Any(n => n.NodeKind == NodeKind.IntegerSubtract));
        Assert.IsTrue(history.Undo()); Assert.AreEqual(NodeKind.ForLoop, g.Nodes.Single(n => n.Id == loop.Id).NodeKind);
        Assert.AreEqual("0|1|2|结束", Run(g));
        Assert.IsTrue(history.Redo()); Assert.AreEqual("0|1|2|结束", Run(g));
    }

    [TestMethod]
    public void MacroLeavesAnExistingExecutionChainAlone()
    {
        var (g, f, start) = New(); var old = f.CreateNode(NodeKind.PrintLog, 300, 0); g.AddNode(old); Wire(g, start, old);
        var v = new VariableBinding("目标", Type: PinKind.PointArray, Literal: "[]");
        VariableDefinitions.Save(g, null, v);
        var loop = ArrayBlueprints.FromVariable(g, f, v, "each");
        Assert.AreEqual(old, g.Connections.Single(w => w.SourcePin.Owner == start).TargetPin.Owner);
        Assert.IsFalse(loop.FindPin("exec_in")!.HasConnection);
    }

    [TestMethod]
    [DataRow("add", "[20,40,88]")]
    [DataRow("set", "[20,88]")]
    [DataRow("remove", "[20]")]
    public void MutableWorkflowReadsThenReplacesValueAndDoesNotAffectNextRun(string operation, string expected)
    {
        var (g, f, _) = New(); var initial = new VariableBinding("条目", Type: PinKind.IntegerArray, Literal: "[20,40]");
        VariableDefinitions.Save(g, null, initial);
        var tool = (ValueToolNodeViewModel)ArrayBlueprints.FromVariable(g, f, initial, operation);
        tool.SetDefault("index", "1"); tool.SetDefault("item", "88");
        var print = f.CreateNode(NodeKind.PrintLog, 1400, 200); g.AddNode(print);
        Wire(g, g.Nodes.Single(n => n.NodeKind == NodeKind.SetVariable), print);
        Wire(g, g.Nodes.Single(n => n.NodeKind == NodeKind.GetVariable), print, "value", "message");
        Assert.AreEqual(expected, Run(g)); Assert.AreEqual(expected, Run(g));
        Assert.AreEqual(initial, g.Variables.Single());
    }

    [TestMethod]
    [DataRow(PinKind.IntegerArray, GraphParameterType.IntegerArray)]
    [DataRow(PinKind.FloatArray, GraphParameterType.FloatArray)]
    [DataRow(PinKind.StringArray, GraphParameterType.StringArray)]
    [DataRow(PinKind.BooleanArray, GraphParameterType.BooleanArray)]
    [DataRow(PinKind.PointArray, GraphParameterType.PointArray)]
    [DataRow(PinKind.ColorArray, GraphParameterType.ColorArray)]
    [DataRow(PinKind.RectArray, GraphParameterType.RectArray)]
    [DataRow(PinKind.DateTimeArray, GraphParameterType.DateTimeArray)]
    [DataRow(PinKind.ImageArray, GraphParameterType.ImageArray)]
    [DataRow(PinKind.WindowArray, GraphParameterType.WindowArray)]
    [DataRow(PinKind.Array, GraphParameterType.Array)]
    [DataRow(PinKind.Color, GraphParameterType.Color)]
    [DataRow(PinKind.Rect, GraphParameterType.Rect)]
    [DataRow(PinKind.Image, GraphParameterType.Image)]
    [DataRow(PinKind.Window, GraphParameterType.Window)]
    [DataRow(PinKind.DateTime, GraphParameterType.DateTime)]
    public void ExtractTypedInputAndReturnThenExecute(PinKind kind, GraphParameterType parameterType)
    {
        var script = TestGraphFactory.Script(); var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        script.EventGraphs.Add(main);
        var (g, f, start) = New();
        string example = kind switch
        {
            PinKind.Color => "#F45365",
            PinKind.Rect => "-14,32,10,80",
            PinKind.Image => "图标.png",
            PinKind.Window => "notepad.exe",
            PinKind.DateTime => "2025-05-09T15:00:00+08:00",
            _ => ArrayKinds.Sample(kind),
        };
        var v = new VariableBinding("源", Type: kind, Literal: example);
        var source = new VariableNodeViewModel(f.CreateNodeId(), NodeKind.GetVariable, v);
        var destination = new VariableNodeViewModel(f.CreateNodeId(), NodeKind.SetVariable, new("接收", VariableScope.Script, kind, VariableBinding.Default(kind)));
        var log = f.CreateNode(NodeKind.PrintLog, 900, 0);
        foreach (var n in new[] { source, destination, log }) g.AddNode(n);
        Wire(g, start, destination); Wire(g, source, destination, "value", "input"); Wire(g, destination, log); Wire(g, destination, log, "value", "message");
        string before = Run(g);
        destination.IsSelected = true;
        var change = FunctionExtraction.Plan(g, f, "传递数组");
        Assert.AreEqual(parameterType, change.Call.InputParameters.Single().Type);
        Assert.AreEqual(parameterType, change.Call.OutputParameters.Single().Type);
        Assert.AreEqual(VariableBinding.Default(kind), GraphParameterDefinition.DefaultValueForType(parameterType));
        var history = new GraphCommandService(g, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        history.Extract(change, new(script.Functions, script.EventGraphs, change.Function, main.Id));
        main.Graph = g.ExportGraphModel(main.Name);
        var json = JsonSerializer.Serialize(GraphLibraryMapper.ToContentAssetModel(script));
        script = GraphLibraryMapper.ToContentAssetViewModel(JsonSerializer.Deserialize<ContentAssetModel>(json)!);
        var compiled = new GraphCompileService().CompileAsset([script], script);
        Assert.IsTrue(compiled.Success, string.Join("/", compiled.Issues.Select(i => i.Message)));
        Assert.AreEqual(0, compiled.RemovedConnections);
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(prepared.Success);
        var journal = new ExecutionJournal();
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(prepared.MainPlan!, ".", prepared.AssetLibrary!);
        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("已输出：" + before, journal.Snapshot().Last().Message);
    }

    [TestMethod]
    public void PreviewReadsEntryBoundsAndExecutesNoBody()
    {
        var g = new GraphEditorService();
        g.LoadFromModel(StarterGraph.CreateIndexedArray("试算"));
        var loop = g.Nodes.OfType<IterationNodeViewModel>().Single();
        var sample = GraphRuntimeExecutor.PreviewLoop(g.BuildExecutionPlan(), loop.Id, default);
        StringAssert.Contains(sample, "按初始值"); StringAssert.Contains(sample, "1 → 3");
        g.ClearConnectionsForPin(loop.FindPin("last_index")!);
        loop.SetBound("first_index", 8); loop.SetBound("last_index", 0); loop.SetBound("step", -3);
        StringAssert.Contains(GraphRuntimeExecutor.PreviewLoop(g.BuildExecutionPlan(), loop.Id, default), "8 → 5 → 2");
        loop.SetBound("step", 0);
        Assert.ThrowsExactly<FormatException>(() => GraphRuntimeExecutor.PreviewLoop(g.BuildExecutionPlan(), loop.Id, default));
    }

    [TestMethod]
    public void DirectConversionOfSplitAndFindIsStrict()
    {
        var (g, f, start) = New();
        var split = (ValueToolNodeViewModel)f.CreateNode(NodeKind.TextSplit, 0, 0);
        split.SetDefault("text", "甲,乙,丙");
        var loop = (IterationNodeViewModel)f.CreateNode(NodeKind.ForEachLoop, 440, 0);
        var print = f.CreateNode(NodeKind.PrintLog, 700, 0);
        foreach (var n in new NodeBaseViewModel[] { split, loop, print }) g.AddNode(n);
        Wire(g, start, loop); Wire(g, split, loop, "value", "items"); Wire(g, loop, print, "exec_loop_body"); Wire(g, loop, print, "item", "message");
        Assert.AreEqual("甲|乙|丙", Run(g));
        Assert.AreEqual("3 次\n[0] 甲　[1] 乙　[2] 丙", GraphRuntimeExecutor.PreviewLoop(g.BuildExecutionPlan(), loop.Id, default));
    }

    [TestMethod]
    public void LegacyArrayReadAndTypedLenJoinAndGetWorkTogether()
    {
        var (g, f, start) = New();
        var binding = new VariableBinding("点", Type: PinKind.PointArray, Literal: "[[1,5],[4,7]]");
        VariableDefinitions.Save(g, null, binding);
        var read = new VariableNodeViewModel(f.CreateNodeId(), NodeKind.GetVariable, binding);
        var len = f.CreateNode(NodeKind.ArrayLength, 300, 0); var get = f.CreateNode(NodeKind.ArrayGetPoint, 400, 0);
        var join = f.CreateNode(NodeKind.TextJoin, 500, 0);
        foreach (var n in new[] { read, len, get, join }) g.AddNode(n);
        foreach (var n in new[] { len, get, join }) Wire(g, read, n, "value", "items");
        object Eval(NodeBaseViewModel n) => GraphRuntimeExecutor.PreviewTool(g.BuildExecutionPlan(), n.Id, default)["value"];
        Assert.AreEqual(2, Eval(len)); Assert.AreEqual(new Point(1, 5), Eval(get)); Assert.AreEqual("(1, 5),(4, 7)", Eval(join));
    }

    [TestMethod]
    [DataRow("[1,2,3]", PinKind.IntegerArray)]
    [DataRow("[1,-2.5]", PinKind.FloatArray)]
    [DataRow("[\"1\",\"2\"]", PinKind.StringArray)]
    [DataRow("[false,true]", PinKind.BooleanArray)]
    [DataRow("[[1,2],[-3,4]]", PinKind.PointArray)]
    [DataRow("[1,\"text\"]", PinKind.Array)]
    [DataRow("[]", PinKind.Array)]
    public void LegacyJsonCanSuggestATypeWithoutChangingStoredPins(string literal, PinKind suggestion)
    {
        var v = new VariableNodeViewModel("n", NodeKind.GetVariable, new("旧数据", Type: PinKind.Array, Literal: literal));
        var pin = v.FindPin("value")!;
        Assert.AreEqual(suggestion, ArrayKinds.Hint(pin));
        Assert.AreEqual(PinKind.Array, pin.Kind);
        Assert.AreEqual(literal, NodeSerializer.ToFileModel(v).Variable!.Literal);
        Assert.AreEqual(PinKind.Array, v.Binding.Type);
    }

    [TestMethod]
    public void PromoteAnInputAndAnOutputWithoutReplacingExistingExecutionLinks()
    {
        var (g, f, start) = New();
        var find = f.CreateFindImageNode(); var delay = (DelayNodeViewModel)f.CreateNode(NodeKind.Delay, 720, 100);
        g.AddNode(find); g.AddNode(delay); Wire(g, start, find); Wire(g, find, delay);
        var pin = find.FindPin("matches")!;
        var definition = new VariableBinding("符合条件", Type: PinKind.PointArray, Literal: "[]");
        var history = new GraphCommandService(g, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        history.Execute("promote", () => VariableDefinitions.Promote(g, f, pin, definition, 950, 245));
        Assert.AreEqual(definition, g.Variables.Single());
        Assert.AreEqual(delay, g.Connections.Single(c => c.SourcePin == find.FindPin("exec_out")).TargetPin.Owner);
        var write = g.Nodes.OfType<VariableNodeViewModel>().Single();
        Assert.IsTrue(write.IsWrite && write.FindPin("input")!.HasConnection);
        Assert.IsFalse(write.FindPin("exec_in")!.HasConnection);
        Assert.IsTrue(history.Undo());
        Assert.AreEqual(0, g.Variables.Count);
        var duration = g.Nodes.Single(n => n.Id == delay.Id).FindPin("delay_ms")!;
        var read = VariableDefinitions.Promote(g, f, duration, new("时长", Type: duration.Kind, Literal: VariableDefinitions.DefaultFor(duration)), 150, 300);
        Assert.IsFalse(read.IsWrite);
        Assert.AreEqual(PinKind.Float, read.Binding.Type);
        Assert.AreEqual(delay.DelayMs.ToString(), read.Binding.Literal);
        Assert.AreEqual(read, g.Connections.Single(c => c.TargetPin == duration).SourcePin.Owner);
    }

    [TestMethod]
    public void MismatchedTypedConsumerDoesNotDropOrReinterpretEditedDefaults()
    {
        var (g, f, start) = New();
        var data = new VariableNodeViewModel(f.CreateNodeId(), NodeKind.GetVariable, new("坐标", Type: PinKind.PointArray, Literal: "[[100,200]]"));
        var get = (ValueToolNodeViewModel)f.CreateNode(NodeKind.ArrayGet, 0, 0);
        get.SetDefault("items", "[\"保留\"]");
        g.AddNode(data); g.AddNode(get);
        Assert.IsFalse(g.CanConnect(data.FindPin("value")!, get.FindPin("items")!, out _));
        Assert.AreEqual("[\"保留\"]", get.Default("items"));
        Assert.AreEqual(PinKind.StringArray, get.ArrayKind);
    }

    [TestMethod]
    public void RepeatedPointReadsStayNativeAndNoValueLeaksAcrossEmptyLoops()
    {
        var (g, f, start) = New();
        var v = new VariableBinding("候选", Type: PinKind.PointArray, Literal: "[[31,22]]");
        VariableDefinitions.Save(g, null, v);
        var outer = (IterationNodeViewModel)f.CreateNode(NodeKind.ForRange, 0, 0); outer.SetBound("last_index", 1);
        var inner = (IterationNodeViewModel)f.CreateNode(NodeKind.ForEachLoop, 0, 0);
        var source = new VariableNodeViewModel(f.CreateNodeId(), NodeKind.GetVariable, v);
        var write = new VariableNodeViewModel(f.CreateNodeId(), NodeKind.SetVariable, v with { Literal = "[]" });
        var log = f.CreateNode(NodeKind.PrintLog, 0, 0);
        foreach (var n in new NodeBaseViewModel[] { outer, inner, source, write, log }) g.AddNode(n);
        Wire(g, start, outer); Wire(g, outer, inner, "exec_loop_body"); Wire(g, source, inner, "value", "items");
        Wire(g, inner, write, "exec_loop_body"); Wire(g, inner, log, "exec_completed"); Wire(g, inner, log, "count", "message");
        Assert.AreEqual("1|0", Run(g));
    }
}
