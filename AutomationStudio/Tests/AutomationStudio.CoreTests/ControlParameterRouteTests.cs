using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ControlParameterRouteTests
{
    private static void Check(BlueprintGraph g, NodeBaseViewModel consumer, bool valid)
    {
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        var workspace = GraphWorkspaceReadModel.Create([asset]);
        var build = ScriptBuild.Prepare(workspace, asset.Id);
        var preflight = workspace.ConfiguredPlan(asset.Id);
        foreach (var results in new[] { new GraphValidator().Validate(g.Reload(false)).Issues, build.Issues, preflight.Issues })
        {
            var errors = results.Where(i => i.Severity == GraphValidationSeverity.Error).ToArray();
            Assert.AreEqual(valid, errors.Length == 0, string.Join("; ", errors.Select(i => i.Message)));
            if (!valid) Assert.IsTrue(errors.Any(i => i.NodeId == consumer.Id));
        }
        Assert.AreEqual(valid, build.Success);
        Assert.AreEqual(valid, preflight.Success);
        var published = new PublishedWorkspace();
        published.Publish([asset]);
        Assert.AreEqual(valid ? 1 : 0, ScriptHotkeyPlan.Build(published.Bindings([asset])).Bindings.Count);
    }

    [TestMethod]
    [DataRow(Delay, "delay_ms")]
    [DataRow(SwitchInteger, "selection")]
    [DataRow(SwitchString, "selection")]
    [DataRow(WhileLoop, "max_iterations")]
    [DataRow(ForLoop, "loop_count")]
    [DataRow(ForRange, "last_index")]
    [DataRow(ForRange, "first_index")]
    [DataRow(ForRange, "step")]
    [DataRow(ForEachLoop, "items")]
    [DataRow(WaitUntil, "timeout_ms")]
    [DataRow(WaitUntil, "interval_ms")]
    [DataRow(DoN, "limit")]
    public void MissingWiredControlsAreCaughtBeforeTheFirstAction(NodeKind kind, string pin)
    {
        var g = new BlueprintGraph();
        var input = (DelayNodeViewModel)g.Add(Delay);
        input.DelayMs = 12;
        var before = (KeyboardNodeViewModel)g.Add(Keyboard);
        before.Key = "Q";
        var target = g.Add(kind);
        g.Link(g.Start, before);
        g.Link(before, target);
        if (kind == ForEachLoop)
        {
            var split = g.Tool(TextSplit);
            g.Link(input, split, "duration_ms", "text");
            g.Link(split, target, "value", pin);
        }
        else g.Link(input, target, "duration_ms", pin);
        Check(g, target, false);
        g.Canvas.RemoveConnections(g.Canvas.Connections.Where(w => w.SourcePin == before.FindPin("exec_out")).ToArray());
        g.Link(before, input);
        g.Link(input, target);
        Check(g, target, true);
    }

    [TestMethod]
    [DataRow("zero", false)]
    [DataRow("wiredZero", false)]
    [DataRow("one", true)]
    [DataRow("wiredOne", true)]
    [DataRow("openFirst", true)]
    [DataRow("openLast", false)]
    [DataRow("closeFirst", false)]
    [DataRow("closeLast", false)]
    public void OnlyAnEffectiveGateEntryProducesValues(string mode, bool valid)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        seq.AddDynamicPin();
        var producer = (KeyboardNodeViewModel)g.Add(Keyboard);
        producer.Key = "Q";
        var consumer = g.Add(If);
        g.Link(g.Start, seq);
        bool opening = mode.StartsWith("open", StringComparison.Ordinal);
        bool command = opening || mode.StartsWith("close", StringComparison.Ordinal);
        bool first = mode.EndsWith("First", StringComparison.Ordinal);
        var gate = command ? g.Flow(Gate, ("closed", opening.ToString())) :
            g.Flow(DoN, ("limit", mode == "zero" ? "0" : "1"));
        if (mode.StartsWith("wired", StringComparison.Ordinal))
            g.Link(g.Number(IntegerConstant, valid ? 1 : 0), gate, "value", "limit");
        g.Link(seq, gate, FlowSpec.Path(first ? 1 : 0));
        if (command) g.Link(seq, gate, FlowSpec.Path(first ? 0 : 1), opening ? "exec_open" : "exec_close");
        g.Link(gate, producer);
        g.Link(seq, consumer, FlowSpec.Path(2));
        g.Link(producer, consumer, "result", "condition");
        Check(g, consumer, valid);
    }

    [TestMethod]
    public void AResetDoesNotReadAnUnwiredProducersLimit()
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN);
        g.Link(g.Start, gate, "exec_out", "exec_reset");
        g.Link(g.Add(Delay), gate, "duration_ms", "limit");
        Check(g, gate, true);
    }
}
