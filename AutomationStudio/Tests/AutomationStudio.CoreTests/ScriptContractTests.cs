using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ScriptContractTests
{
    private static ContentAssetViewModel Script(BlueprintGraph graph)
    {
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = graph.Canvas.ExportGraphModel("main");
        asset.EventGraphs.Add(main);
        return asset;
    }

    private static void Verify(ContentAssetViewModel asset, string? expected, string? nodeId, bool warning = false)
    {
        var workspace = GraphWorkspaceReadModel.Create([asset]);
        var graphId = asset.EventGraphs.Single().Id;
        var build = ScriptBuild.Prepare(workspace, asset.Id);
        var check = workspace.ConfiguredPlan(asset.Id);
        var single = new GraphValidationService().ValidateGraph(workspace.Snapshot, asset.Id, graphId, workspace.DependencyIndex);
        foreach (var issues in new[] { build.Issues, check.Issues, single })
        {
            var fatal = issues.Any(i => i.Severity == GraphValidationSeverity.Error);
            Assert.AreEqual(expected != null && !warning, fatal, string.Join("; ", issues.Select(i => i.Message)));
            if (expected == null) continue;
            var match = issues.Single(i => i.Message.Contains(expected));
            Assert.AreEqual(nodeId, match.NodeId);
            Assert.AreEqual(asset.Id, match.AssetId);
            Assert.IsFalse(string.IsNullOrEmpty(match.GraphId));
            Assert.AreEqual(warning ? GraphValidationSeverity.Warning : GraphValidationSeverity.Error, match.Severity);
        }
        Assert.AreEqual(expected == null || warning, build.Success);
        Assert.AreEqual(build.Success, check.Success);
        if (!check.Success) return;
        using var stop = new CancellationTokenSource(3000);
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, null!, null!, null!, null!, null!),
            NodeRegistry.CreateDefault());
        var run = runtime.Execute(check.MainPlan!, ".", check.AssetLibrary!, stop.Token);
        Assert.IsTrue(run.Success, run.Message);
    }

    [TestMethod]
    [DataRow("recursive")]
    [DataRow("disabled")]
    [DataRow("disconnected")]
    [DataRow("cold")]
    [DataRow("variable")]
    [DataRow("other")]
    public void CheckTheActualEventEntryNotAllNodesInTheGraph(string mode)
    {
        var g = new BlueprintGraph();
        var first = new CustomEventNodeViewModel("one") { Title = "入口一" };
        var other = new CustomEventNodeViewModel("two") { Title = "入口二" };
        g.Canvas.AddNode(first);
        g.Canvas.AddNode(other);
        NodeBaseViewModel Call(CustomEventNodeViewModel evt)
        {
            var call = g.Factory.CreateCustomEventCallNode(evt.CustomEventId, evt.Title, [], 0, 0);
            g.Canvas.AddNode(call);
            return call;
        }
        g.Link(g.Print(g.Start, "before"), Call(first));
        var inner = Call(mode == "other" ? other : first);
        if (mode == "disabled") inner.Disabled = true;
        if (mode is "cold" or "variable")
        {
            var gate = (IfNodeViewModel)g.Add(If);
            gate.ConditionValue = false;
            g.Link(first, gate);
            g.Link(gate, inner, "exec_true");
            if (mode == "variable")
            {
                var variable = new VariableBinding("trigger", Type: PinKind.Boolean, Literal: "False");
                VariableDefinitions.Save(g.Canvas, null, variable);
                var read = (VariableNodeViewModel)g.Add(GetVariable);
                read.Binding = variable;
                g.Link(read, gate, "value", "condition");
            }
        }
        else if (mode != "disconnected") g.Link(first, inner);
        Verify(Script(g), mode is "recursive" or "variable" ? "递归调用" : null, inner.Id, mode == "variable");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ADecisionWithNoNonRecursiveRouteIsNotAnExit(bool beforeCall)
    {
        var g = new BlueprintGraph();
        var entry = new CustomEventNodeViewModel("event") { Title = "worker" };
        g.Canvas.AddNode(entry);
        NodeBaseViewModel Call()
        {
            var call = g.Factory.CreateCustomEventCallNode(entry.CustomEventId, entry.Title, [], 0, 0);
            g.Canvas.AddNode(call);
            return call;
        }
        var first = Call();
        var recursive = Call();
        var test = g.Add(If);
        var variable = new VariableBinding("flag", Type: PinKind.Boolean, Literal: "False");
        VariableDefinitions.Save(g.Canvas, null, variable);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        read.Binding = variable;
        g.Link(read, test, "value", "condition");
        var before = g.Print(g.Start, "before");
        g.Link(before, beforeCall ? test : first);
        g.Link(entry, beforeCall ? recursive : test);
        g.Link(test, beforeCall ? first : recursive, "exec_true");
        g.Link(test, beforeCall ? first : recursive, "exec_false");
        Verify(Script(g), "递归调用", recursive.Id);
    }

    [TestMethod]
    [DataRow(1, true)]
    [DataRow(2, true)]
    [DataRow(5, true)]
    [DataRow(4, false)]
    [DataRow(108, false)]
    public void RepeatedFunctionsOnTheSameStackAreRejectedBeforeRunningAnything(int depth, bool cyclic)
    {
        var g = new BlueprintGraph();
        var functions = Enumerable.Range(0, depth).Select(i => GraphStructureNormalizer.CreateFunctionGraph("f" + i)).ToArray();
        var first = g.Factory.CreateFunctionCallNode(functions[0].Id, functions[0].Name, [], [], 0, 0);
        g.Canvas.AddNode(first);
        g.Link(g.Print(g.Start, "before"), first);
        var asset = Script(g);
        string? last = null;
        for (int i = 0; i < depth; i++)
        {
            var f = functions[i];
            if (cyclic || i + 1 < depth)
            {
                var next = functions[(i + 1) % depth];
                var fn = new GraphEditorService();
                fn.NewFunctionGraph();
                fn.RemoveConnections(fn.Connections.ToArray());
                var entry = fn.Nodes.OfType<FunctionEntryNodeViewModel>().Single();
                var exit = fn.Nodes.OfType<FunctionReturnNodeViewModel>().Single();
                var call = g.Factory.CreateFunctionCallNode(next.Id, next.Name, [], [], 0, 0);
                fn.AddNode(call);
                fn.CreateConnection(entry.FindPin("exec_out")!, call.FindPin("exec_in")!);
                fn.CreateConnection(call.FindPin("exec_out")!, exit.FindPin("exec_in")!);
                f.Graph = fn.ExportGraphModel(f.Name, GraphAssetKind.Function);
                last = call.Id;
            }
            asset.Functions.Add(f);
        }
        Verify(asset, cyclic ? "递归调用" : null, last);
    }

    [TestMethod]
    [DataRow(VariableScope.Script, PinKind.Integer, false)]
    [DataRow(VariableScope.Script, PinKind.String, true)]
    [DataRow(VariableScope.Local, PinKind.String, false)]
    public void InitializingScriptSlotsIsATypeCheckEvenWithoutGetOrSet(VariableScope scope, PinKind type, bool invalid)
    {
        var g = new BlueprintGraph();
        VariableDefinitions.Save(g.Canvas, null, new("count", VariableScope.Script, PinKind.Integer, "1"));
        var fn = GraphStructureNormalizer.CreateFunctionGraph("f");
        (fn.Graph.Variables ??= []).Add(new("Count", scope, type, "3"));
        var call = g.Factory.CreateFunctionCallNode(fn.Id, fn.Name, [], [], 0, 0);
        g.Canvas.AddNode(call);
        g.Link(g.Print(g.Start, "before"), call);
        var asset = Script(g);
        asset.Functions.Add(fn);
        Verify(asset, invalid ? "跨图表类型不一致" : null, null);
    }
}
