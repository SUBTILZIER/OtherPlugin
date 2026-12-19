using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

public sealed partial class ControlFlowParityTests
{
    private static BlueprintGraph DepthGraph(NodeKind kind, int count, bool nested, bool cold = false)
    {
        var g = new BlueprintGraph();
        var parent = Input(g, PressReleaseMode.Click);
        g.Link(g.Start, parent);
        string pin = FlowSemantics.Out;
        if (cold)
        {
            var branch = (IfNodeViewModel)g.Add(If);
            branch.ConditionValue = false;
            g.Link(parent, branch);
            parent = branch;
            pin = FlowSemantics.Branch(true);
        }
        for (int i = 0; i < count; i++)
        {
            var node = g.Add(kind);
            if (node is ForLoopNodeViewModel loop) loop.LoopCount = 1;
            g.Link(parent, node, pin);
            parent = node;
            pin = kind switch
            {
                Sequence => nested ? FlowSpec.Path(0) : FlowSemantics.Out,
                MultiThread => nested ? MT.ThreadOutputPinName(1) : MT.CompletedPinName,
                _ => nested ? FlowSemantics.Body : FlowSemantics.Completed
            };
        }
        g.Print(parent, "end", pin);
        return g;
    }

    [TestMethod]
    [DataRow(Sequence, 65)]
    [DataRow(ForLoop, 65)]
    [DataRow(MultiThread, 33)]
    public void OverDepthTreesAreRejectedBeforeTheFirstAction(NodeKind kind, int layers)
    {
        var g = DepthGraph(kind, layers, true);
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        script.EventGraphs.Add(main);
        script.IsScriptEnabled = true;
        script.RunSettings.StartHotkey = new() { Key = "F8" };
        var model = GraphWorkspaceReadModel.Create([script]);
        Assert.IsFalse(ScriptBuild.Prepare(model, script.Id).Success);
        var configured = model.ConfiguredPlan(script.Id);
        Assert.IsFalse(configured.Success);
        Assert.IsTrue(configured.Issues.Any(i => i.Severity == GraphValidationSeverity.Error &&
            i.GraphId == main.Id && i.NodeId != null && i.Message.Contains("嵌套")));
        Assert.IsEmpty(ScriptHotkeyPlan.Build([script]).Bindings);

        var probe = new Probe();
        Assert.IsFalse(probe.Executor().Execute(g.Reload(false), ".").Success);
        Assert.IsEmpty(probe.Clicks);
    }

    [TestMethod]
    [DataRow(Sequence, 64)]
    [DataRow(ForLoop, 64)]
    [DataRow(MultiThread, 32)]
    public void DepthCountsOnlyActiveFramesNotSequentialOrColdNodes(NodeKind kind, int limit)
    {
        AssertRegistration(DepthGraph(kind, limit, true), false);
        AssertRegistration(DepthGraph(kind, limit + 1, false), false);
        AssertRegistration(DepthGraph(kind, limit + 1, true, cold: true), false);
    }

    private static void EventCall(BlueprintGraph g, NodeBaseViewModel from, CustomEventNodeViewModel entry)
    {
        var call = g.Factory.CreateCustomEventCallNode(entry.CustomEventId, entry.Title, [], 0, 0);
        g.Canvas.AddNode(call);
        g.Link(from, call);
    }

    [TestMethod]
    [DataRow(CustomEventCall)]
    [DataRow(ToDo)]
    public void BarePlanChecksAcyclicCallAndReturnJumpDepth(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var parent = g.Start;
        for (int i = 0; i < 257; i++)
        {
            if (kind == CustomEventCall)
            {
                var entry = new CustomEventNodeViewModel($"event-{i}") { Title = $"event-{i}" };
                g.Canvas.AddNode(entry);
                EventCall(g, parent, entry);
                parent = entry;
            }
            else
            {
                var target = (PrintLogNodeViewModel)g.Add(PrintLog);
                target.Message = "next";
                g.Link(parent, ReturnJump(g, target));
                parent = target;
            }
        }
        g.Print(parent, "end");
        var library = new RuntimeAssetLibrary(new Dictionary<string, GraphExecutionPlan>(),
            new Dictionary<string, RuntimeCustomEventTarget>());
        var issue = ScriptFlow.CheckUnprepared(g.Canvas.BuildExecutionPlan(), library);
        Assert.AreEqual(GraphValidationSeverity.Error, issue?.Severity);
    }

    [TestMethod]
    [DataRow(1, true)]
    [DataRow(2, true)]
    [DataRow(2, false)]
    public void BarePlanResolvesLocalEventCallsBeforeSendingInput(int count, bool recurse)
    {
        var g = new BlueprintGraph();
        var action = Input(g, PressReleaseMode.Click);
        g.Link(g.Start, action);
        var first = new CustomEventNodeViewModel("event-0") { Title = "event-0" };
        g.Canvas.AddNode(first);
        EventCall(g, action, first);
        var parent = first;
        for (int i = 1; i < count; i++)
        {
            var entry = new CustomEventNodeViewModel($"event-{i}") { Title = $"event-{i}" };
            g.Canvas.AddNode(entry);
            EventCall(g, parent, entry);
            parent = entry;
        }
        if (recurse) EventCall(g, parent, first);
        else g.Print(parent, "end");

        var plan = g.Reload(false);
        Assert.IsFalse(plan.Index.HasJoins);
        var probe = new Probe();
        var result = probe.Executor().Execute(plan, ".");
        Assert.AreEqual(!recurse, result.Success, result.Message);
        if (recurse) Assert.IsTrue(result.Message.Contains("递归调用"), result.Message);
        Assert.AreEqual(recurse ? 0 : 1, probe.Clicks.Count);
    }
}
