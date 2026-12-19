using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ContinuousInputTests
{
    private static ContentAssetViewModel Script(BlueprintGraph graph)
    {
        var s = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = graph.Canvas.ExportGraphModel(main.Name);
        s.EventGraphs.Add(main);
        s.IsScriptEnabled = true;
        s.RunSettings.StartHotkey = new() { Key = "F5", PressCount = 1 };
        return s;
    }

    private static KeyboardNodeViewModel Key(BlueprintGraph g)
    {
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "E";
        key.TriggerCount = 0;
        return key;
    }

    [TestMethod]
    [DataRow(Keyboard)]
    [DataRow(KeyChord)]
    [DataRow(MouseClick)]
    [DataRow(ScrollWheel)]
    public void OnlyBoundedOrStoppableScriptsCanRegister(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var node = g.Add(kind);
        if (node is KeyboardNodeViewModel key) key.Key = "E";
        if (node is KeyChordNodeViewModel chord) chord.Chord = "Ctrl + E";
        if (node is MouseClickNodeViewModel click) click.PositionX = 280;
        if (node is InputNodeBase trigger) trigger.TriggerCount = 0;
        if (node is ScrollWheelNodeViewModel wheel) wheel.ScrollDuration = 0;
        g.Link(g.Start, node);
        var script = Script(g);
        var plan = ScriptHotkeyPlan.Build([script]);
        Assert.IsEmpty(plan.Bindings);
        StringAssert.Contains(plan.BlockedReason(script)!, "终止热键");
        var saved = new PublishedWorkspace();
        saved.Publish([script]);
        Assert.IsEmpty(ScriptHotkeyPlan.Build(saved.Bindings([script])).Bindings);
        StringAssert.Contains(saved.Find(script.Id)!.RunSummary, "持续输入");
        script.RunSettings.StopHotkey = new() { Key = "F6", PressCount = 1 };
        Assert.HasCount(2, ScriptHotkeyPlan.Build([script]).Bindings.ToArray());
        StringAssert.Contains(script.RunSummary, "持续输入");
        script.RunSettings.StopHotkey = new();
        script.RunSettings.LoopMode = ScriptLoopMode.Duration;
        script.RunSettings.DurationSeconds = 2;
        Assert.HasCount(1, ScriptHotkeyPlan.Build([script]).Bindings.ToArray());
        script.RunSettings.DurationSeconds = 0;
        Assert.IsEmpty(ScriptHotkeyPlan.Build([script]).Bindings);
    }

    [TestMethod]
    [DataRow("disabled")]
    [DataRow("isolated")]
    [DataRow("not-taken")]
    [DataRow("unwired-event")]
    [DataRow("wheel-release")]
    [DataRow("empty-array")]
    [DataRow("empty-range")]
    public void IgnoreInactiveInputs(string mode)
    {
        var g = new BlueprintGraph();
        var key = Key(g);
        switch (mode)
        {
            case "disabled":
                key.Disabled = true;
                g.Link(g.Start, key);
                break;
            case "not-taken":
                var condition = g.Add(If);
                g.Link(g.Start, condition);
                g.Link(g.Tool(BooleanLiteral, "False"), condition, "value", "condition");
                g.Link(condition, key, "exec_true");
                break;
            case "unwired-event":
                var evt = new CustomEventNodeViewModel("evt");
                g.Canvas.AddNode(evt);
                g.Link(evt, key);
                break;
            case "wheel-release":
                var release = (ScrollWheelNodeViewModel)g.Add(ScrollWheel);
                release.ScrollDuration = 0;
                release.ScrollAction = ScrollWheelAction.Release;
                g.Link(g.Start, release);
                break;
            case "empty-array":
                var each = (IterationNodeViewModel)g.Add(ForEachLoop);
                each.Items = "[]";
                g.Link(g.Start, each);
                g.Link(each, key, "exec_loop_body");
                break;
            case "empty-range":
                var range = (IterationNodeViewModel)g.Add(ForRange);
                range.SetBound("first_index", 3);
                range.SetBound("last_index", 0);
                range.SetBound("step", 1);
                g.Link(g.Start, range);
                g.Link(range, key, "exec_loop_body");
                break;
        }
        var script = Script(g);
        Assert.HasCount(1, ScriptHotkeyPlan.Build([script]).Bindings.ToArray());
    }

    [TestMethod]
    [DataRow("DoN", false)]
    [DataRow("DoN", true)]
    [DataRow("integer", false)]
    [DataRow("integer", true)]
    [DataRow("text", false)]
    [DataRow("text", true)]
    [DataRow("comparison", false)]
    [DataRow("comparison", true)]
    [DataRow("break", false)]
    [DataRow("break", true)]
    public void GuardHonorsProvablePathsInDraftAndSavedVersion(string path, bool continuous)
    {
        var g = new BlueprintGraph();
        var key = Key(g);
        if (path == "DoN")
        {
            var gate = g.Flow(DoN, ("limit", continuous ? "1" : "0"));
            g.Link(g.Start, gate);
            g.Link(gate, key);
        }
        else if (path == "break")
        {
            var loop = (WhileLoopNodeViewModel)g.Add(WhileLoop);
            loop.LoopMode = WhileLoopMode.Infinite;
            key.TriggerCount = continuous ? 0 : 1;
            g.Link(g.Start, loop);
            g.Link(loop, key, "exec_loop_body");
            g.Link(key, g.Add(LoopBreak));
        }
        else if (path == "comparison")
        {
            var route = g.Add(If);
            g.Link(g.Start, route);
            g.Link(g.Number(IntegerGreater, continuous ? 3 : 1, 2), route, "value", "condition");
            g.Link(route, key, "exec_true");
        }
        else
        {
            var branch = path == "integer" ? g.Flow(SwitchInteger, ("selection", continuous ? "1" : "0"))
                : g.Flow(SwitchString, ("case_0", "abc"), ("case_1", "def"), ("ignore_case", "True"),
                    ("selection", continuous ? "DEF" : "ABC"));
            g.Link(g.Start, branch);
            g.Print(branch, "ok", FlowSpec.Path(0));
            g.Link(branch, key, FlowSpec.Path(1));
        }
        var script = Script(g);
        var saved = new PublishedWorkspace();
        saved.Publish([script]);
        Assert.AreEqual(continuous, ScriptHotkeyPlan.Build([script]).BlockedReason(script) != null);
        Assert.AreEqual(continuous, ScriptHotkeyPlan.Build(saved.Bindings([script])).BlockedReason(script) != null);
    }

    [TestMethod]
    [DataRow("event")]
    [DataRow("jump")]
    [DataRow("loop")]
    [DataRow("function")]
    public void ReachableIndirectInputsRequireStop(string path)
    {
        var g = new BlueprintGraph();
        var key = Key(g);
        if (path == "event")
        {
            var evt = new CustomEventNodeViewModel("evt");
            g.Canvas.AddNode(evt);
            g.Link(evt, key);
            var call = g.Factory.CreateCustomEventCallNode(evt.CustomEventId, evt.Title, [], 0, 0);
            g.Canvas.AddNode(call);
            g.Link(g.Start, call);
        }
        if (path == "jump")
        {
            var jump = (ToDoNodeViewModel)g.Add(ToDo);
            g.Link(g.Start, jump);
            g.Link(g.Tool(TextLiteral, key.Title), jump, "value", "target_title");
            g.Link(g.Tool(TextLiteral, key.NodeNumber), jump, "value", "target_number");
        }
        if (path == "loop")
        {
            var loop = (WhileLoopNodeViewModel)g.Add(WhileLoop);
            loop.LoopMode = WhileLoopMode.Infinite;
            key.TriggerCount = 1;
            g.Link(g.Start, loop);
            g.Link(loop, key, "exec_loop_body");
        }
        GraphListItemViewModel? fn = null;
        if (path == "function")
        {
            var f = new GraphEditorService();
            f.NewFunctionGraph();
            f.RemoveConnections(f.Connections.ToArray());
            var action = new KeyboardNodeViewModel("fn-key") { Key = "Q", TriggerCount = 0 };
            f.AddNode(action);
            f.CreateConnection(f.Nodes.OfType<FunctionEntryNodeViewModel>().Single().FindPin("exec_out")!, action.FindPin("exec_in")!);
            f.CreateConnection(action.FindPin("exec_out")!, f.Nodes.OfType<FunctionReturnNodeViewModel>().Single().FindPin("exec_in")!);
            fn = new GraphListItemViewModel { Kind = GraphAssetKind.Function, Name = "输入", Graph = f.ExportGraphModel("输入", GraphAssetKind.Function) };
            var call = g.Factory.CreateFunctionCallNode(fn.Id, fn.Name, [], [], 0, 0);
            g.Canvas.AddNode(call);
            g.Link(g.Start, call);
        }
        var s = Script(g);
        if (fn != null) s.Functions.Add(fn);
        var model = GraphWorkspaceReadModel.Create([s]);
        var preflight = model.ConfiguredPlan(s.Id);
        Assert.IsTrue(preflight.Success, string.Join(";",preflight.Issues.Select(x=>x.Message)));
        Assert.IsEmpty(ScriptHotkeyPlan.Build([s]).Bindings);
    }

    [TestMethod]
    public async Task StaleHotkeyCannotBypassGuardAndManualEntryRemainsAvailable()
    {
        var g = new BlueprintGraph();
        g.Link(g.Start, Key(g));
        var s = Script(g);
        var model = GraphWorkspaceReadModel.Create([s]);
        int runs = 0;
        var messages = new List<string>();
        using var manager = new ScriptRunManager((_, _) => Task.FromResult<GraphWorkspaceReadModel?>(model),
            (_, _, _) => { runs++; return Task.FromResult(GraphExecutionResult.Completed("ok")); }, messages.Add);
        await manager.StartFromHotkeyAsync(s);
        Assert.AreEqual(0, runs);
        Assert.IsTrue(messages.Any(x => x.Contains("终止热键")));
        await manager.StartConfiguredAsync(s);
        Assert.AreEqual(1, runs);
    }

    [TestMethod]
    public void NegativeInputsAreNeverConvertedToInfinite()
    {
        var command = new KeyboardNodeViewModel("key") { Key = "E", TriggerCount = -5 };
        Assert.AreEqual(1, command.TriggerCount);
        var file = NodeSerializer.ToFileModel(new ScrollWheelNodeViewModel("wheel"));
        file.ScrollDuration = -1;
        Assert.IsTrue(((ScrollWheelNodeViewModel)NodeSerializer.FromFileModel(file)!).ScrollDuration > 0);
    }
}
