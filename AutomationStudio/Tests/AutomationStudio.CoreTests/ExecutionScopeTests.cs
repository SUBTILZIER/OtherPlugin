using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ExecutionScopeTests
{
    private static ContentAssetViewModel Script(string name)
    {
        var s = TestGraphFactory.Script(name);
        s.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主图"));
        return s;
    }

    private static NodeFileModel Call(GraphListItemViewModel graph, GraphListItemViewModel target)
    {
        var call = TestGraphFactory.Node("call", "function_call", target.Name);
        call.FunctionId = target.Id;
        graph.Graph.Nodes.Add(call);
        var first = graph.Graph.Nodes[0];
        var existing = graph.Graph.Connections.FirstOrDefault(w => w.SourceNodeId == first.Id);
        if (existing != null) existing.SourceNodeId = call.Id;
        graph.Graph.Connections.Add(new ConnectionFileModel
        {
            SourceNodeId = first.Id, SourcePinName = "exec_out", TargetNodeId = call.Id, TargetPinName = "exec_in"
        });
        return call;
    }

    [STATestMethod]
    public void UnrelatedInvalidScriptAndUnusedLibraryFunctionNeverBlockTrial()
    {
        var good = Script("A");
        var bad = Script("B");
        var lib = TestGraphFactory.FunctionLibrary();
        var entry = GraphStructureNormalizer.CreateFunctionGraph("public");
        entry.IsPublicToLibrary = true;
        var helper = GraphStructureNormalizer.CreateFunctionGraph("private");
        var unused = GraphStructureNormalizer.CreateFunctionGraph("incomplete");
        lib.Functions.Add(entry); lib.Functions.Add(helper); lib.Functions.Add(unused);
        Call(good.EventGraphs[0], entry);
        Call(entry, helper);
        unused.Graph.Nodes.Add(TestGraphFactory.Node("unknown", "not_a_node"));
        bad.EventGraphs[0].Graph.Nodes.Add(TestGraphFactory.Node("broken", "not_a_node"));
        var result = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([good, bad, lib]), good.Id);
        Assert.IsTrue(result.Success, string.Join(";", result.Issues.Select(i => i.Message)));
        var prepared = new GraphExecutionPreflightService().Prepare(result.ReadModel!, good.Id);
        Assert.IsTrue(prepared.Success);
        Assert.HasCount(3, prepared.Reachability.GraphIds);
        Assert.IsNull(result.ReadModel!.DependencyIndex.FindAsset(bad.Id));
        Assert.IsNull(result.ReadModel.DependencyIndex.FindGraph(unused.Id));
        Assert.IsTrue(bad.EventGraphs[0].IsCompileDirty);
        Assert.IsFalse(new GraphCompileService().Compile([good, bad, lib]).Success);
        helper.Graph.Nodes.Add(TestGraphFactory.Node("unknown", "not_a_node"));
        Assert.IsFalse(ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([good, bad, lib]), good.Id).Success);
    }

    [STATestMethod]
    public void BrokenReferenceLocatesTheActualCaller()
    {
        var script = Script("调用方");
        var node = Call(script.EventGraphs[0], GraphStructureNormalizer.CreateFunctionGraph("已删除"));
        var result = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(node.Id, result.Issues.Single().NodeId);
        Assert.AreEqual(script.EventGraphs[0].Id, result.Issues.Single().GraphId);
    }

    [STATestMethod]
    public void StaleParameterWireBlocksTrialWithoutChangingWorkingGraph()
    {
        var script = Script("调用");
        var graph = script.EventGraphs[0];
        var f = GraphStructureNormalizer.CreateFunctionGraph("已改签名");
        script.Functions.Add(f);
        var call = Call(graph, f);
        call.InputParameters.Add(new GraphParameterFileModel { Id = "removed", Name = "旧参数", Type = GraphParameterType.String });
        graph.Graph.Nodes.Add(TestGraphFactory.Node("text", "text_literal"));
        graph.Graph.Connections.Add(new ConnectionFileModel { SourceNodeId = "text", SourcePinName = "value",
            TargetNodeId = call.Id, TargetPinName = "removed" });
        var before = JsonSerializer.Serialize(graph.Graph);
        var result = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Issues.First().Message, "连线");
        Assert.AreEqual(before, JsonSerializer.Serialize(graph.Graph));
    }

    [STATestMethod]
    public void ManualRunReadsSavedGraphsRegardlessOfHotkeySwitchButNeverDraftOrPractice()
    {
        var data = new PublishedWorkspace();
        var script = Script("手动");
        script.IsScriptEnabled = false;
        Assert.IsNull(data.Saved(script));
        data.Publish([script]);
        var saved = data.Saved(script)!;
        Assert.IsNotNull(saved);
        Assert.IsNull(data.Enabled(script));
        Assert.IsTrue(data.Prepare(saved)!.Success);
        Assert.IsNull(data.Prepare(script));
        Assert.IsNull(data.Saved(TestGraphFactory.FunctionLibrary()));
        script.RunSettings.LoopCount = 9;
        script.IsScriptEnabled = true;
        Assert.AreEqual(1, data.Saved(script)!.RunSettings.LoopCount);
        Assert.IsNull(data.Enabled(script));
        data.Publish([script]);
        Assert.IsNull(data.Prepare(saved));
        script.IsScriptEnabled = false;
        Assert.IsNull(data.Enabled(script));
        Assert.AreEqual(9, data.Saved(script)!.RunSettings.LoopCount);
        Assert.IsTrue(data.Prepare(data.Saved(script)!)!.Success);
        data.Publish([]);
        Assert.IsNull(data.Saved(script));
    }

    [STATestMethod]
    public void SavedHotkeyAndBodyAreImmutableUntilPublishAndCanBePausedImmediately()
    {
        var data = new PublishedWorkspace();
        var script = Script("操作");
        script.RunSettings.StartHotkey.Key = "F8";
        script.IsScriptEnabled = true;
        Assert.IsNull(data.Enabled(script));
        data.Publish([script]);
        var saved = data.Enabled(script)!;
        script.RunSettings.StartHotkey.Key = "F7";
        script.EventGraphs[0].Graph.Nodes.Add(TestGraphFactory.Node("unfinished", "unknown"));
        Assert.AreEqual("F8", saved.RunSettings.StartHotkey.Key);
        Assert.IsTrue(data.Prepare(saved)!.Success);
        Assert.IsFalse(ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id).Success);
        script.IsScriptEnabled = false;
        Assert.IsEmpty(data.Bindings([script]).ToArray());
        Assert.IsEmpty(data.Bindings([]).ToArray());
        data.Publish([script]);
        script.IsScriptEnabled = true;
        Assert.IsNull(data.Enabled(script));
        Assert.IsNull(data.Prepare(saved));
    }

    [STATestMethod]
    public void DisabledCallIsSkippedAndDoesNotNeedTheUnavailableFunctionUntilReenabled()
    {
        var script = Script("A");
        var target = GraphStructureNormalizer.CreateFunctionGraph("已移除");
        var call = Call(script.EventGraphs.Single(), target);
        call.Disabled = true;
        var workspace = GraphWorkspaceReadModel.Create([script]);
        Assert.IsTrue(workspace.DependencyIndex.CallEdges.Single().Disabled);
        var result = ScriptBuild.Prepare(workspace, script.Id);
        Assert.IsTrue(result.Success, string.Join(";", result.Issues.Select(i => i.Message)));
        var plan = result.ReadModel!.ConfiguredPlan(script.Id);
        Assert.IsTrue(plan.Success, string.Join(";", plan.Issues.Select(i => i.Message)));
        var journal = new ExecutionJournal();
        Assert.IsTrue(new GraphRuntimeExecutor { Journal = journal }.Execute(plan.MainPlan!, ".", plan.AssetLibrary!).Success);
        Assert.AreEqual(StepState.Skipped, journal.Snapshot().Single(s => s.NodeId == call.Id).State);
        call.Disabled = false;
        Assert.IsFalse(ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id).Success);
    }

    [TestMethod]
    public void UnappliedRunTextIsRetainedInDraftOnly()
    {
        using var folder = new TempFolder();
        var store = new WorkspaceRecoveryStore(Path.Combine(folder.Path, "library.json"));
        store.SetBaseline();
        var form = ScriptRunEdit.From(new ScriptRunSettings()) with { Count = "未填完" };
        store.Write(new GraphLibraryState(), new() { ["a"] = form });
        var restored = store.Read()!;
        Assert.AreEqual(form, restored.PendingRunEdits!["a"]);
        Assert.IsFalse(File.Exists(Path.Combine(folder.Path, "library.json")));
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("node-scope-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
