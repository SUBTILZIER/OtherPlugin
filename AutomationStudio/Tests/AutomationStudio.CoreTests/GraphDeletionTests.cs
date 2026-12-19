using System.IO;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class GraphDeletionTests
{
    [TestMethod]
    public void FindsActualCallerGraphEvenWhenDisabledOrNotTheMainGraph()
    {
        var library = TestGraphFactory.FunctionLibrary();
        var target = GraphStructureNormalizer.CreateFunctionGraph("共享");
        var local = GraphStructureNormalizer.CreateFunctionGraph("本地调用");
        var script = TestGraphFactory.Script();
        var caller = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        var ignored = TestGraphFactory.Node("other", "function_call", "共享");
        ignored.FunctionId = "different";
        caller.Graph.Nodes.Add(ignored);
        foreach (var item in new[] { local, caller, target })
        {
            var call = TestGraphFactory.Node("call", "function_call", "更名过的调用");
            call.FunctionId = target.Id;
            call.Disabled = true;
            item.Graph.Nodes.Add(call);
        }
        script.EventGraphs.Add(caller);
        library.Functions.Add(target); library.Functions.Add(local);
        var all = GraphReferences.Find([script, library], library, target);
        Assert.HasCount(2, all);
        var external = GraphReferences.Find([script, library], library, target, externalOnly: true).Single();
        Assert.AreEqual(script.Id, external.AssetId);
        Assert.AreEqual(caller.Id, external.GraphId);
        Assert.AreEqual("call", external.NodeId);
    }

    [TestMethod]
    public void CustomEventReferencesUseOwnerAndRespectDeletingTheCallerTogether()
    {
        var script = TestGraphFactory.Script("A");
        var other = TestGraphFactory.Script("B");
        var entry = TestGraphFactory.Node("entry", "custom_event"); entry.CustomEventId = "event";
        var call = TestGraphFactory.Node("call", "custom_event_call"); call.CustomEventId = "event";
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        var aux = TestGraphFactory.Graph("aux", GraphAssetKind.EventGraph, GraphEntryRole.AuxiliaryEvent, entry);
        script.EventGraphs.Add(main); script.EventGraphs.Add(aux);
        other.EventGraphs.Add(TestGraphFactory.Graph("B", GraphAssetKind.EventGraph, GraphEntryRole.MainEvent, call));
        Assert.IsEmpty(GraphReferences.Find([script, other], script, aux));
        main.Graph.Nodes.Add(call);
        Assert.AreEqual(main.Id, GraphReferences.Find([script, other], script, aux).Single().GraphId);
        main.Graph.Nodes.Remove(call);
        aux.Graph.Nodes.Add(call);
        Assert.IsEmpty(GraphReferences.Find([script, other], script, aux));
        var selection = new HashSet<string> { entry.Id };
        Assert.HasCount(1, GraphReferences.Find([script, other], script, aux, removingNodes: selection));
        selection.Add(call.Id);
        Assert.IsEmpty(GraphReferences.Find([script, other], script, aux, removingNodes: selection));
    }

    [TestMethod]
    public void RecycleReceiptSurvivesRestartAndNeverOverwritesExistingGraphs()
    {
        var folder = Directory.CreateTempSubdirectory("NodeMeow-graph-receipt-");
        try
        {
            string path = Path.Combine(folder.FullName, "library.json");
            var owner = TestGraphFactory.FunctionLibrary();
            var fn = GraphStructureNormalizer.CreateFunctionGraph("复用");
            fn.IsPublicToLibrary = true;
            var id = new AssetRecovery(path).StoreGraph(RemovedGraph.Capture(owner, fn, 0), owner.Name);
            fn.Graph.Nodes.Clear();
            var bin = new AssetRecovery(path);
            var batch = bin.Read(id);
            Assert.ThrowsExactly<InvalidDataException>(() => AssetRecovery.Materialize(batch, [owner]));
            var snapshot = batch.Graph!;
            Assert.ThrowsExactly<InvalidOperationException>(() => snapshot.Restore(TestGraphFactory.FunctionLibrary(), [owner]));
            owner.Functions.Add(GraphStructureNormalizer.CreateFunctionGraph("复用"));
            var restored = snapshot.Restore(owner, [owner]);
            Assert.AreEqual(fn.Id, restored.Id);
            Assert.IsTrue(restored.IsPublicToLibrary);
            Assert.AreEqual("复用（恢复 1）", restored.Name);
            Assert.HasCount(2, restored.Graph.Nodes);
            owner.Functions.Add(restored);
            Assert.ThrowsExactly<InvalidOperationException>(() => snapshot.Restore(owner, [owner]));
            bin.MarkGraphRestored(id, snapshot);
            Assert.IsEmpty(bin.Ids().ToList());
            Assert.AreEqual(id, new AssetRecovery(path).Ids().Single());
            bin.CompleteSave([owner]);
            Assert.IsEmpty(new AssetRecovery(path).Ids().ToList());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void EventRecoveryNeverReplacesMainOrDuplicatesEventIds()
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        script.EventGraphs.Add(main);
        Assert.ThrowsExactly<InvalidOperationException>(() => RemovedGraph.Capture(script, main, 0));
        var entry = TestGraphFactory.Node("n", "custom_event"); entry.CustomEventId = "event-1";
        var aux = TestGraphFactory.Graph("aux", GraphAssetKind.EventGraph, GraphEntryRole.AuxiliaryEvent, entry);
        var snapshot = RemovedGraph.Capture(script, aux, 1);
        var result = snapshot.Restore(script, [script]);
        Assert.AreEqual(GraphEntryRole.AuxiliaryEvent, result.EntryRole);
        Assert.AreEqual(GraphEntryRole.MainEvent, main.EntryRole);
        main.Graph.Nodes.Add(entry);
        Assert.ThrowsExactly<InvalidOperationException>(() => snapshot.Restore(script, [script]));
    }
}
