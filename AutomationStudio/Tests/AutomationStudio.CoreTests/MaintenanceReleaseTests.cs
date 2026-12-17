using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class MaintenanceReleaseTests
{
    [TestMethod]
    [DataRow(500)]
    [DataRow(2000)]
    [DataRow(5000)]
    [DataRow(10000)]
    [DataRow(-1)]
    public void RetentionSurvivesSettingsRoundTripAndShrinkingDoesNotRestartNumbers(int size)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { TraceLimit = size }.Clone()))!;
        settings.Normalize();
        int expected = size == -1 ? 2000 : size;
        Assert.AreEqual(expected, settings.TraceLimit);
        var journal = new ExecutionJournal { Limit = settings.TraceLimit };
        var run = journal.Begin("g");
        var node = GraphRuntimeNode.ForStart("start", "开始");
        var plan = new GraphExecutionPlan([node], []);
        for (int i = 0; i < expected + 17; i++)
        {
            var row = run.Enter(plan, node);
            run.Exit(row, NodeExecutionResult.Ok(i.ToString()), TimeSpan.Zero);
        }
        Assert.AreEqual(17L, journal.Dropped);
        var pinned = journal.Snapshot();
        Assert.HasCount(expected, pinned);
        Assert.AreEqual(18L, pinned[0].RunStep);
        journal.Limit = 500;
        Assert.HasCount(500, journal.Snapshot());
        Assert.AreEqual(expected + 17L - 500, journal.Dropped);
        Assert.AreEqual(expected + 18L, run.Enter(plan, node).Value.RunStep);
        journal.Clear();
        Assert.AreEqual(0L, journal.Dropped);
        Assert.AreEqual(expected + 17L, pinned[^1].RunStep);
        Assert.AreEqual(1L, journal.Begin("g").Enter(plan, node).Value.RunStep);
    }

    [TestMethod]
    public void CsvEscapesFormulaQuotesAndLineBreaksAndJsonRoundTripsStableIds()
    {
        string folder = Directory.CreateTempSubdirectory("nodes-trace-").FullName;
        try
        {
            var step = new ExecutionStep(5, "main", "graph", "node", "N003", "\t=1+1", StepState.Warning,
                "中文,\"双引号\"\r\n第二行", "out", TimeSpan.FromTicks(25100)) { RunStep = 57 };
            var entry = TraceEntry.From(step, " @DANGER", "警告");
            var csv = Path.Combine(folder, "表格.csv");
            var json = Path.Combine(folder, "跟踪.json");
            TraceExport.Write(csv, true, [entry]);
            TraceExport.Write(json, false, [entry]);
            var text = File.ReadAllText(csv);
            StringAssert.Contains(text, "5,57,\"' @DANGER\"");
            StringAssert.Contains(text, "\"'\t=1+1\"");
            StringAssert.Contains(text, "\"中文,\"\"双引号\"\"\r\n第二行\"");
            StringAssert.Contains(text, ",2.51,");
            Assert.AreEqual(entry, JsonSerializer.Deserialize<TraceEntry[]>(File.ReadAllText(json))!.Single());
            TraceExport.Write(json, false, []);
            Assert.IsEmpty(JsonSerializer.Deserialize<TraceEntry[]>(File.ReadAllText(json))!);
            Assert.HasCount(2, Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod]
    public void OldEnumsKeepTheirNumbersAndNewKindsRoundTripInBothDirections()
    {
        Assert.AreEqual(GraphParameterType.Float, JsonSerializer.Deserialize<GraphParameterType>("2"));
        Assert.AreEqual(GraphParameterType.ImageAsset, JsonSerializer.Deserialize<GraphParameterType>("5"));
        Assert.AreEqual(PinKind.String, GraphParameterDefinition.PinFor(GraphParameterType.Float));
        Assert.AreEqual(PinKind.String, GraphParameterDefinition.PinFor(GraphParameterType.ImageAsset));
        foreach (var kind in new[] { PinKind.Rect, PinKind.Image, PinKind.DateTime, PinKind.Window, PinKind.Color })
        {
            var parameter = GraphParameterDefinition.ForPin(kind);
            Assert.AreEqual(kind, GraphParameterDefinition.PinFor(parameter));
        }
        foreach (var kind in new[] { PinKind.RectArray, PinKind.WindowArray, PinKind.ImageArray, PinKind.DateTimeArray })
        {
            var value = ArrayValue.Parse(kind, ArrayKinds.Sample(kind));
            var again = ArrayValue.Parse(kind, value.ToString());
            Assert.AreEqual(value.Count, again.Count);
            for (int i = 0; i < value.Count; ++i) Assert.AreEqual(value[i], again[i]);
        }
    }

    [TestMethod]
    public void RemapsEveryTypedImagePathWithoutRewritingMatchingText()
    {
        var graph = new GraphFileModel { Variables = [new("图片", Type: PinKind.ImageArray, Literal: "[\"a.png\",\"b.png\"]")] };
        var input = TestGraphFactory.Node("entry", "function_entry");
        input.Parameters.Add(new() { Name = "图片", Type = GraphParameterType.Image, DefaultValue = "c.png" });
        input.Parameters.Add(new() { Name = "数组", Type = GraphParameterType.ImageArray, DefaultValue = "[\"d.png\",\"e.png\"]" });
        input.Parameters.Add(new() { Name = "标题", Type = GraphParameterType.String, DefaultValue = "a.png" });
        var array = TestGraphFactory.Node("paths", "array_literal");
        array.ArrayKind = PinKind.ImageArray;
        array.ValueInputs = new() { ["items"] = "[\"f.png\",\"g.png\"]" };
        var each = TestGraphFactory.Node("loop", "for_each_loop");
        each.ArrayKind = PinKind.ImageArray;
        each.ValueInputs = new() { ["items"] = "[\"h.png\"]" };
        graph.Nodes.AddRange([input, array, each]);
        var images = GraphResources.Images(graph).ToArray();
        Assert.HasCount(8, images);
        foreach (var resource in images) resource.Replace("packed/" + resource.Path);
        CollectionAssert.AreEqual("abcdefgh".Select(c => $"packed/{c}.png").ToArray(), GraphResources.Images(graph).Select(i => i.Path).ToArray());
        Assert.AreEqual("a.png", input.Parameters[2].DefaultValue);
    }

    [TestMethod]
    public void InvalidModeNeverRunsAnUnboundedLoopAndPreflightIsScopedToOneModel()
    {
        var broken = new ScriptRunSettings { LoopMode = (ScriptLoopMode)120, LoopCount = 1234 };
        Assert.IsNotNull(ScriptRunEdit.From(broken).Validate(broken, out _));
        broken.Normalize();
        Assert.AreEqual(ScriptLoopMode.Count, broken.LoopMode);
        Assert.AreEqual(1, broken.LoopCount);
        var script = TestGraphFactory.Script();
        script.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("main"));
        var snapshot = GraphWorkspaceReadModel.Create([script]);
        var plan = snapshot.ConfiguredPlan(script.Id);
        Assert.IsTrue(plan.Success);
        Assert.AreSame(plan, snapshot.ConfiguredPlan(script.Id));
        script.EventGraphs[0].Graph.Nodes.Add(TestGraphFactory.Node("invalid", "unknown_type"));
        Assert.IsFalse(GraphWorkspaceReadModel.Create([script]).ConfiguredPlan(script.Id).Success);
        Assert.IsTrue(snapshot.ConfiguredPlan(script.Id).Success);
    }
}
