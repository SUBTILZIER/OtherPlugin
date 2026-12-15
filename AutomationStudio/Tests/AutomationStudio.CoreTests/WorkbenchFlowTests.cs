using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class WorkbenchFlowTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void StarterCanRunBothBranchesWithoutDrivingAnyDevices(bool condition)
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        main.Graph = StarterGraph.Create(main.Name);
        main.Graph.Nodes.Single(n => n.NodeTypeKey == "delay").DelayMs = 1;
        main.Graph.Nodes.Single(n => n.NodeTypeKey == "if").ConditionValue = condition;
        script.EventGraphs.Add(main);
        Assert.IsTrue(new GraphCompileService().CompileAsset([script], script).Success);
        var preflight = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(preflight.Success);
        Assert.IsFalse(preflight.Reachability.RequiresPython);

        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        var run = executor.Execute(preflight.MainPlan!, Environment.CurrentDirectory, preflight.AssetLibrary!);
        Assert.IsTrue(run.Success);
        var steps = journal.Snapshot();
        Assert.HasCount(4, steps);
        Assert.IsTrue(steps.All(s => s.State == StepState.Completed && s.GraphId == main.Id && s.RunId == steps[0].RunId));
        Assert.AreEqual(condition ? "exec_true" : "exec_false", steps[2].NextPin);
        Assert.AreEqual(main.Graph.Nodes[condition ? 3 : 4].Id, steps[3].NodeId);
    }

    [TestMethod]
    public void JournalIsBoundedAndEvictedRowsCannotBeResurrected()
    {
        var journal = new ExecutionJournal();
        var run = journal.Begin("main");
        var node = GraphRuntimeNode.ForStart("s", "start");
        var plan = new GraphExecutionPlan([node], []) { GraphId = "main" };
        var first = run.Enter(plan, node);
        Parallel.For(0, ExecutionJournal.Capacity * 2, _ =>
        {
            var row = run.Enter(plan, node);
            run.Exit(row, NodeExecutionResult.Ok("ok"), TimeSpan.FromMilliseconds(1));
        });
        run.Exit(first, NodeExecutionResult.Fatal("old"), TimeSpan.Zero);
        var rows = journal.Snapshot();
        Assert.HasCount(ExecutionJournal.Capacity, rows);
        Assert.IsTrue(rows.All(s => s.State == StepState.Completed));
    }

    [TestMethod]
    public void CompileIssuesLocateNodesByStableIdentityNotTheirTitle()
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph.Nodes.Add(TestGraphFactory.Node("a", "find_image", "相同名称"));
        main.Graph.Nodes.Add(TestGraphFactory.Node("b", "find_image", "相同名称"));
        script.EventGraphs.Add(main);
        var result = new GraphCompileService().CompileAsset([script], script);
        Assert.IsTrue(result.Success);
        var warnings = result.Issues.Where(i => i.Severity == GraphValidationSeverity.Warning).ToList();
        Assert.HasCount(2, warnings);
        Assert.IsTrue(warnings.All(i => i.AssetId == script.Id && i.GraphId == main.Id));
        CollectionAssert.AreEquivalent(new[] { "a", "b" }, warnings.Select(i => i.NodeId).ToArray());
    }

    [TestMethod]
    public void InlineValueChecksRangeAndRespectsConnectedValues()
    {
        var branch = new IfNodeViewModel("if");
        branch.FindPin("condition")!.HasConnection = true;
        Assert.IsNull(InlineNodeValue.Read(branch));
        Assert.IsNotNull(InlineNodeValue.Apply(branch, "true"));
        Assert.IsFalse(branch.ConditionValue);
        var find = new FindImageNodeViewModel("find");
        Assert.IsNotNull(InlineNodeValue.Apply(find, "101"));
        Assert.AreEqual(80, find.SimilarityThresholdPercent);
        Assert.IsNull(InlineNodeValue.Apply(find, "95"));
        Assert.AreEqual(95, find.SimilarityThresholdPercent);
        Assert.IsNotNull(InlineNodeValue.Apply(new DelayNodeViewModel("delay"), "-1"));
    }

    [TestMethod]
    public void CompilationComparisonIgnoresNamesButDetectsChangedWiring()
    {
        var model = StarterGraph.Create("before");
        var saved = GraphModelCopyMapper.Copy(model);
        saved.Name = "after";
        Assert.IsTrue(MainWindow.SameGraphContent(model, saved));
        saved.Connections.RemoveAt(0);
        Assert.IsFalse(MainWindow.SameGraphContent(model, saved));
    }
}
