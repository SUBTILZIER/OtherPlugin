using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class GraphHistoryGuardTests
{
    private static readonly VariableBinding Count = new("Count", VariableScope.Script, PinKind.Integer, "17");

    private static GraphFileModel Definition(VariableBinding value) => new() { Variables = [value] };
    private static NodeFileModel Reader(VariableBinding value) =>
        new() { Id = "node", NodeTypeKey = "variable_read", Variable = value };

    [TestMethod]
    public void RejectedUndoAndRedoKeepTheRightStackAndCanBeRetried()
    {
        var graph = new GraphEditorService();
        graph.NewMainEventGraph();
        var old = Count with { Type = PinKind.Boolean, Literal = "True" };
        var peer = TestGraphFactory.ValidFunction("reader");
        var commands = new GraphCommandService(graph, () => graph.CurrentAssetKind, () => { }, _ => { });
        commands.AllowGraphRestore = (a, b, _) => GraphReferenceGuard.CheckVariables(a, b, [peer]) is null;
        VariableDefinitions.Save(graph, null, old);
        commands.Execute("change", () => VariableDefinitions.Save(graph, old, Count));
        var reader = Reader(Count with { Name = "count" });
        reader.Disabled = true;
        peer.Graph.Nodes.Add(reader);
        Assert.IsFalse(commands.Undo());
        Assert.AreEqual("change", commands.UndoName);
        Assert.IsFalse(commands.CanRedo);
        Assert.AreEqual(Count, graph.Variables.Single());
        peer.Graph.Nodes.Remove(reader);
        Assert.IsTrue(commands.Undo());
        reader.Variable = old;
        peer.Graph.Nodes.Add(reader);
        Assert.IsFalse(commands.Redo());
        Assert.AreEqual("change", commands.RedoName);
        Assert.IsFalse(commands.CanUndo);
        Assert.AreEqual(old, graph.Variables.Single());
        peer.Graph.Nodes.Remove(reader);
        Assert.IsTrue(commands.Redo());
        Assert.AreEqual(Count, graph.Variables.Single());
    }

    [TestMethod]
    public void NameScopeAndDeleteAreProtectedButValueAndLocalEditsAreAllowed()
    {
        var peer = TestGraphFactory.ValidFunction("writer");
        var set = Reader(Count);
        set.NodeTypeKey = "variable_write";
        peer.Graph.Nodes.Add(set);
        var before = Definition(Count);
        string? Check(GraphFileModel target) => GraphReferenceGuard.CheckVariables(before, target, [peer]);
        Assert.IsNotNull(Check(new()));
        Assert.IsNotNull(Check(Definition(Count with { Name = "new" })));
        Assert.IsNotNull(Check(Definition(Count with { Scope = VariableScope.Local })));
        Assert.IsNull(Check(Definition(Count with { Literal = "45" })));
        set.Variable = Count with { Scope = VariableScope.Local };
        Assert.IsNull(Check(new()));
    }

    [TestMethod]
    public void ReintroducedReferenceMustMatchLiveDefinitionIncludingArrayKind()
    {
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph.Variables = [Count with { Type = PinKind.IntegerArray, Literal = "[1]" }];
        var added = new GraphFileModel { Nodes = [Reader(Count)] };
        Assert.IsNotNull(GraphReferenceGuard.CheckVariables(new(), added, [main]));
        Assert.IsNull(GraphReferenceGuard.CheckVariables(added, added, [main]));
        added.Nodes[0].Variable = Count with { Scope = VariableScope.Local };
        Assert.IsNull(GraphReferenceGuard.CheckVariables(new(), added, [main]));
    }

    [TestMethod]
    public void PasteRejectsIncompatibleSameScopeButAllowsPortableLegacyValues()
    {
        var target = Definition(Count);
        target.Nodes.Add(Reader(Count with { Type = PinKind.String }));
        Assert.IsNotNull(GraphReferenceGuard.CheckVariables(Definition(Count), target, []));
        target.Variables = null;
        Assert.IsNull(GraphReferenceGuard.CheckVariables(new(), target, []));
    }

    [TestMethod]
    public void CopyOfEventAndItsCallGetsNewScriptWideIdentityEvenWhenNodeIdsRepeat()
    {
        var evt = new CustomEventNodeViewModel("a", "target") { IsSelected = true };
        evt.AddParameter();
        var call = new CustomEventCallNodeViewModel("b", evt.CustomEventId, "事件") { IsSelected = true };
        call.ConfigurePins(evt.Parameters);
        var clipboard = new NodeClipboardService();
        clipboard.CopySelectedNodes([evt, call], []);
        string Paste()
        {
            int seq = 0;
            var copy = clipboard.PasteNodesAt(default, () => $"node_{++seq}", out _);
            var pasted = copy.OfType<CustomEventNodeViewModel>().Single();
            var caller = copy.OfType<CustomEventCallNodeViewModel>().Single();
            Assert.AreEqual(pasted.CustomEventId, caller.CustomEventId);
            Assert.AreEqual(pasted.Parameters.Single().Id, caller.InputParameters.Single().Id);
            Assert.AreNotEqual(evt.CustomEventId, pasted.CustomEventId);
            return pasted.CustomEventId;
        }
        Assert.AreNotEqual(Paste(), Paste());
    }

    [TestMethod]
    public void IncomingCallsRequireAnAvailableTargetAndEventsStayOutOfFunctions()
    {
        var evt = new NodeFileModel { Id = "evt", NodeTypeKey = "custom_event", CustomEventId = "event" };
        var call = new NodeFileModel { Id = "call", NodeTypeKey = "custom_event_call", CustomEventId = "event" };
        var target = new GraphFileModel { Nodes = [call] };
        Assert.IsNotNull(GraphReferenceGuard.Check(new(), target, [], _ => false));
        target.Nodes.Add(evt);
        Assert.IsNull(GraphReferenceGuard.Check(new(), target, [], _ => false));
        target.AssetKind = GraphAssetKind.Function;
        Assert.IsNotNull(GraphReferenceGuard.Check(new(), target, [], _ => false));
        target.Nodes = [new() { Id = "c", NodeTypeKey = "function_call", FunctionId = "function" }];
        Assert.IsNotNull(GraphReferenceGuard.Check(new(), target, [], _ => false));
        Assert.IsNull(GraphReferenceGuard.Check(new(), target, [], id => id == "function"));
    }

    [TestMethod]
    public void FunctionNameSurvivesSingleNodeAndStructuralHistoryAcrossGraphSwitch()
    {
        var graph = new GraphEditorService();
        var item = TestGraphFactory.ValidFunction("旧名");
        FunctionEntryTitle.Apply(item.Graph, item.Name);
        graph.LoadFromModel(item.Graph);
        var commands = new GraphCommandService(graph, () => GraphAssetKind.Function, () => { }, _ => { });
        commands.SwitchGraph(item);
        var entry = graph.Nodes.OfType<FunctionEntryNodeViewModel>().Single();
        commands.Execute("input", () => entry.AddParameter());
        var before = NodeSerializer.ToFileModel(entry);
        entry.RenameParameter(entry.Parameters.Single(), "改名");
        commands.RecordNodeEdit(before, entry, null);
        item.Name = "新名";
        FunctionEntryTitle.Apply(graph.Nodes, item.Name);
        item.Graph = graph.ExportGraphModel(item.Name, item.Kind);
        commands.SwitchGraph(TestGraphFactory.ValidFunction("other"));
        commands.SwitchGraph(item);
        foreach (var operation in new Func<bool>[] { commands.Undo, commands.Undo, commands.Redo, commands.Redo })
        {
            Assert.IsTrue(operation());
            Assert.AreEqual("新名开始", graph.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Title);
        }
        Assert.AreEqual("改名", graph.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Parameters.Single().Name);
    }

    [TestMethod]
    public void RecoveryNameCollisionAlsoRenamesEntryAndJumpCaption()
    {
        var owner = TestGraphFactory.Script();
        var old = TestGraphFactory.ValidFunction("处理");
        old.Graph.Nodes.Add(new NodeFileModel { Id = "jump", NodeTypeKey = "todo", TargetNodeId = "entry" });
        var removal = RemovedGraph.Capture(owner, old, 0);
        owner.Functions.Add(TestGraphFactory.ValidFunction("处理"));
        var restored = removal.Restore(owner, [owner]);
        Assert.AreNotEqual(old.Name, restored.Name);
        Assert.AreEqual(restored.Name + "开始", restored.Graph.Nodes.Single(n => n.Id == "entry").Title);
        Assert.AreEqual(restored.Name + "开始", restored.Graph.Nodes.Single(n => n.Id == "jump").TargetNodeTitle);
    }

    [TestMethod]
    public void WiredInputsAndOutputsFollowPinIdNotLabelOrOrder()
    {
        foreach (string kind in new[] { "function_entry", "function_return", "custom_event" })
        {
            bool evt = kind == "custom_event";
            var def = TestGraphFactory.Node("definition", kind);
            if (evt) def.CustomEventId = "event";
            def.Parameters.Add(new GraphParameterFileModel { Id = "pin", Name = "amount", Type = GraphParameterType.Integer });
            var before = new GraphFileModel { Nodes = [def] };
            var after = GraphModelCopyMapper.Copy(before);
            var pin = after.Nodes[0].Parameters[0];
            pin.Name = "renamed";
            Assert.IsFalse(GraphReferenceGuard.RemovedPins(before, after).Any());
            pin.Type = GraphParameterType.Boolean;
            var broken = GraphReferenceGuard.RemovedPins(before, after).Single();
            var caller = new GraphFileModel { Nodes = [new NodeFileModel {
                Id = "call", NodeTypeKey = evt ? "custom_event_call" : "function_call",
                FunctionId = "function", CustomEventId = "event" }] };
            caller.Connections.Add(kind == "function_return"
                ? new ConnectionFileModel { SourceNodeId = "call", SourcePinName = "pin" }
                : new ConnectionFileModel { TargetNodeId = "call", TargetPinName = "pin" });
            Assert.IsTrue(GraphReferenceGuard.IsWired(caller, "function", broken));
            after.Nodes[0].Parameters.Clear();
            Assert.AreEqual(broken, GraphReferenceGuard.RemovedPins(before, after).Single());
            caller.Connections.Clear();
            Assert.IsFalse(GraphReferenceGuard.IsWired(caller, "function", broken));
        }
    }
}
