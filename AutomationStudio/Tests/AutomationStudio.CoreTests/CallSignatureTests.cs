using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class CallSignatureTests
{
    private static GraphParameterFileModel Arg(string id = "p", GraphParameterType type = GraphParameterType.Boolean,
        string value = "False") => new() { Id = id, Name = id, Type = type, DefaultValue = value };

    private static NodeFileModel Caller(bool evt) => new()
    {
        NodeTypeKey = evt ? "custom_event_call" : "function_call", Id = "call", Title = "用户标题",
        CustomEventId = evt ? "evt" : null, FunctionId = evt ? null : "fn", InputParameters = [Arg()]
    };

    private static string? Reconcile(bool evt, GraphFileModel graph, GraphFileModel before, params GraphParameterFileModel[] args)
    {
        var fn = new GraphFileModel { Nodes = [new NodeFileModel { NodeTypeKey = "function_entry", Parameters = [.. args] }] };
        var functions = new Dictionary<string, CallableGraphItem>();
        var events = new Dictionary<string, CallableCustomEventItem>();
        if (evt) events.Add("evt", new("evt", "新事件名", "", args, "eventGraph", new()));
        else functions.Add("fn", new("fn", "新函数名", "", fn));
        return GraphReferenceGuard.AlignCalls(graph, before, functions, events, new HashSet<string>());
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public void ANewEdgeToAnExistingCallIsCheckedAgainstTheLivePin(bool evt, bool removed)
    {
        var old = new GraphFileModel { Nodes = [Caller(evt)] };
        var proposed = GraphModelCopyMapper.Copy(old);
        proposed.Connections.Add(new() { SourceNodeId = "source", SourcePinName = "value",
            TargetNodeId = "call", TargetPinName = "p" });
        var issue = removed ? Reconcile(evt, proposed, old) :
            Reconcile(evt, proposed, old, Arg(type: GraphParameterType.Integer, value: "5"));
        StringAssert.Contains(issue, "连线");
        Assert.IsEmpty(old.Connections);
        Assert.AreEqual(GraphParameterType.Boolean, old.Nodes.Single().InputParameters.Single().Type);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HistoryAndPasteDoNotDropRemovedUnwiredInputs(bool evt)
    {
        var call = Caller(evt);
        call.InputParameters.Single().DefaultValue = "True";
        var pin = new GraphReferenceGuard.RemovedPin(evt ? "evt" : null, false, "p", "flag", "False");
        var graph = new GraphFileModel { Nodes = [call] };
        Assert.IsTrue(GraphReferenceGuard.HasOverride(graph, "fn", pin));
        Assert.IsFalse(GraphReferenceGuard.HasOverride(graph, "fn", pin with { Output = true }));
        Assert.IsFalse(GraphReferenceGuard.HasOverride(graph, "fn", pin with { DefaultValue = "True" }));
        StringAssert.Contains(Reconcile(evt, GraphModelCopyMapper.Copy(graph), new()), "原值");
        Assert.IsNull(Reconcile(evt, graph, new(), Arg("extra"), Arg()));
        Assert.AreEqual("True", call.InputParameters.Last().DefaultValue);
        Assert.AreEqual("用户标题", call.Title);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CompatibleChangesKeepOriginalPinIdentityAndCustomInput(bool evt)
    {
        NodeBaseViewModel call = evt ? new CustomEventCallNodeViewModel("call", "evt", "call") :
            new FunctionCallNodeViewModel("call", "fn", "call");
        GraphParameterDefinition Text(GraphParameterType type, string name) =>
            new() { Id = "body", Name = name, Type = type, DefaultValue = "text" };
        void Configure(params GraphParameterDefinition[] pins)
        {
            if (call is CustomEventCallNodeViewModel e) e.ConfigurePins(pins);
            else ((FunctionCallNodeViewModel)call).ConfigurePins(pins, []);
        }
        Configure(Text(GraphParameterType.Float, "old"));
        var input = call.InputPins.Single(n => n.Name == "body");
        input.HasConnection = true;
        var exec = call.OutputPins.Single(n => n.IsExecution);
        var original = call is CustomEventCallNodeViewModel c ? c.InputParameters : ((FunctionCallNodeViewModel)call).InputParameters;
        original.Single().DefaultValue = "  3.0  ";
        Configure(new() { Id = "other" }, Text(GraphParameterType.String, "renamed"));
        Assert.AreSame(input, call.InputPins[2]);
        Assert.IsTrue(input.HasConnection);
        Assert.AreEqual("renamed", input.DisplayName);
        Assert.AreSame(exec, call.OutputPins.Single(n => n.IsExecution));
        Assert.AreEqual("  3.0  ", original.Last().DefaultValue);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompilerSyncNeverUnplugsTheOppositeSideAndFollowsStableJumpIds(bool removeInput)
    {
        var library = TestGraphFactory.FunctionLibrary();
        var target = TestGraphFactory.ValidFunction("target", "fn");
        library.Functions.Add(target);
        target.IsPublicToLibrary = true;
        target.Graph.Nodes.Single(n => n.NodeTypeKey == (removeInput ? "function_return" : "function_entry"))
            .Parameters.Add(Arg());
        var call = Caller(false);
        call.OutputParameters = [Arg()];
        call.NodeNumber = "N003";
        var jump = new NodeFileModel { NodeTypeKey = "todo", Id = "jump", TargetNodeId = "call",
            TargetNodeTitle = call.Title, TargetNodeNumber = call.NodeNumber };
        var caller = TestGraphFactory.Script();
        var graph = GraphStructureNormalizer.CreateMainEventGraph("main");
        caller.EventGraphs.Add(graph);
        graph.Graph.Nodes.AddRange([call, jump]);
        graph.Graph.Connections.AddRange([
            new ConnectionFileModel { SourceNodeId = "from", SourcePinName = "value", TargetNodeId = call.Id, TargetPinName = "p" },
            new ConnectionFileModel { SourceNodeId = call.Id, SourcePinName = "p", TargetNodeId = "to", TargetPinName = "input" }
        ]);
        var result = new GraphCallReferenceSyncService(new CallableGraphResolver()).Sync([caller, library]);
        Assert.AreEqual(1, result.RemovedConnections);
        Assert.AreEqual(1, result.UpdatedCallNodes);
        var wire = graph.Graph.Connections.Single(e => e.TargetNodeId == "to" || e.SourceNodeId == "from");
        Assert.AreEqual(removeInput, wire.SourceNodeId == call.Id);
        Assert.AreEqual("target", call.Title);
        Assert.AreEqual(call.Title, jump.TargetNodeTitle);
        Assert.AreEqual(call.NodeNumber, jump.TargetNodeNumber);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void CompileRenamedCallSynchronizesBoundJumpAndCompatibleInput(bool jump, bool legacy)
    {
        var library = TestGraphFactory.FunctionLibrary("API");
        var fn = GraphStructureNormalizer.CreateFunctionGraph("Current");
        fn.IsPublicToLibrary = true;
        fn.Graph.Nodes.Single(n => n.NodeTypeKey == "function_entry").Parameters.Add(Arg("value", GraphParameterType.String, "0"));
        library.Functions.Add(fn);
        var input = new GraphParameterDefinition
        {
            Id = "value", Name = "value", DefaultValue = " 0.125 ",
            Type = legacy ? GraphParameterType.Float : GraphParameterType.String
        };
        var g = new BlueprintGraph();
        var call = g.Factory.CreateFunctionCallNode(fn.Id, "Old", [input], [], 0, 0);
        g.Canvas.AddNode(call);
        if (jump)
        {
            var route = (ToDoNodeViewModel)g.Add(NodeKind.ToDo);
            route.TargetNodeId = call.Id;
            route.TargetNodeNumber = call.NodeNumber;
            route.TargetNodeTitle = call.Title;
            route.ReturnAfterTarget = true;
            g.Link(g.Start, route);
        }
        else g.Link(g.Start, call);

        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel("main");
        script.EventGraphs.Add(main);
        var result = new GraphCompileService().Compile([script, library]);
        Assert.IsTrue(result.Success, string.Join("; ", result.Issues.Select(i => i.Message)));
        Assert.IsTrue(result.ReadModel!.ConfiguredPlan(script.Id).Success);
        Assert.AreEqual(1, result.UpdatedCallNodes);
        Assert.AreEqual(0, new GraphCompileService().Compile([script, library]).UpdatedCallNodes);
        var current = main.Graph.Nodes.Single(n => n.Id == call.Id);
        Assert.AreEqual(" 0.125 ", current.InputParameters.Single().DefaultValue);
        if (jump) Assert.AreEqual(fn.Name, main.Graph.Nodes.Single(n => n.NodeTypeKey == "todo").TargetNodeTitle);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SignatureRefreshDoesNotReviveAnExternallyChangedHistory(bool unrelated)
    {
        var item = GraphStructureNormalizer.CreateMainEventGraph("caller");
        var editor = new GraphEditorService();
        editor.LoadFromModel(item.Graph);
        var commands = new GraphCommandService(editor, () => item.Kind, () => { }, _ => { });
        commands.SwitchGraph(item);
        var call = new FunctionCallNodeViewModel("call", "fn", "name");
        call.ConfigurePins([], []);
        commands.Execute("新增调用", () => editor.AddNode(call));
        item.Graph = editor.ExportGraphModel(item.Name);
        commands.SwitchGraph(GraphStructureNormalizer.CreateMainEventGraph("other"));
        if (unrelated) item.Graph.Nodes.First().X += 100;
        var aligned = GraphModelCopyMapper.Copy(item.Graph);
        aligned.Nodes.Single(n => n.Id == "call").InputParameters.Add(Arg());
        commands.RebaseCallMetadata(item, aligned);
        item.Graph = aligned;
        commands.SwitchGraph(item);
        Assert.AreEqual(!unrelated, commands.CanUndo);
    }
}
