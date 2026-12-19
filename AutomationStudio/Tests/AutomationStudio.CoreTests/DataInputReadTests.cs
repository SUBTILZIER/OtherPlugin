using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class DataInputReadTests
{
    private static GraphExecutionPlan Check(BlueprintGraph g, NodeBaseViewModel consumer, bool valid)
    {
        var plan = g.Reload(false);
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        var workspace = GraphWorkspaceReadModel.Create([asset]);
        var build = ScriptBuild.Prepare(workspace, asset.Id);
        var preflight = workspace.ConfiguredPlan(asset.Id);
        foreach (var issues in new[] { new GraphValidator().Validate(plan).Issues, build.Issues, preflight.Issues })
        {
            var errors = issues.Where(i => i.Severity == GraphValidationSeverity.Error).ToArray();
            Assert.AreEqual(valid, errors.Length == 0, string.Join("; ", errors.Select(i => i.Message)));
            if (!valid) Assert.IsTrue(errors.Any(i => i.NodeId == consumer.Id));
        }
        Assert.AreEqual(valid, build.Success);
        Assert.AreEqual(valid, preflight.Success);
        var published = new PublishedWorkspace();
        published.Publish([asset]);
        Assert.AreEqual(valid ? 1 : 0, ScriptHotkeyPlan.Build(published.Bindings([asset])).Bindings.Count);
        return plan;
    }

    private static void CanStart(GraphExecutionPlan plan, NodeBaseViewModel node, bool expected)
    {
        string? issue = ManualDebugSession.ValidateEntry(plan, new(GraphId: plan.GraphId, NodeId: node.Id));
        Assert.AreEqual(expected, issue == null, issue);
    }

    [TestMethod]
    [DataRow(WaitWindow, WaitInputs.Timeout)]
    [DataRow(WaitWindow, WaitInputs.Interval)]
    [DataRow(WaitImage, WaitInputs.Timeout)]
    [DataRow(WaitImage, WaitInputs.Interval)]
    [DataRow(WaitImage, WaitInputs.Threshold)]
    [DataRow(WaitImage, WaitInputs.Region)]
    [DataRow(WaitImageDisappear, WaitInputs.Timeout)]
    [DataRow(WaitImageDisappear, WaitInputs.Interval)]
    [DataRow(WaitImageDisappear, WaitInputs.Threshold)]
    [DataRow(WaitImageDisappear, WaitInputs.Region)]
    [DataRow(FindImage, WaitInputs.Threshold)]
    [DataRow(FindImage, WaitInputs.Region)]
    public void WaitAndImageControlsRequireAnEarlierSource(NodeKind kind, string pin)
    {
        var g = new BlueprintGraph();
        var source = (DelayNodeViewModel)g.Add(Delay);
        source.DelayMs = 75;
        var before = g.Print(g.Start, "before");
        var consumer = g.Add(kind);
        string path = typeof(DataInputReadTests).Assembly.Location;
        if (consumer is CommonNodeViewModel common) common.Text = path;
        else ((FindImageNodeViewModel)consumer).ImagePath = path;
        g.Link(before, consumer);
        if (pin == WaitInputs.Region)
        {
            var rect = g.Tool(MakeRect);
            g.Link(source, rect, "duration_ms", "x");
            g.Link(rect, consumer, "value", pin);
        }
        else g.Link(source, consumer, "duration_ms", pin);
        Check(g, consumer, false);
        g.Canvas.ClearConnectionsForPin(before.FindPin("exec_out")!);
        g.Link(before, source);
        g.Link(source, consumer);
        Check(g, consumer, true);
    }

    [TestMethod]
    public void RetainedPlaceholderOnlyBecomesADependencyWhenUsed()
    {
        var g = new BlueprintGraph();
        var fmt = g.Tool(FormatText);
        g.Link(g.Add(Delay), fmt, "duration_ms", "arg_x");
        var contains = g.Tool(TextContains, "", "ok");
        g.Link(fmt, contains, "value", "text");
        var branch = g.Add(If);
        g.Link(g.Start, branch);
        g.Link(contains, branch, "value", "condition");
        g.Print(branch, "yes", "exec_true");
        fmt.ChangePattern("ok{{x}}");
        var plan = Check(g, branch, true);
        CanStart(plan, branch, true);
        Assert.AreEqual(true, g.Sample(contains)["value"]);
        g.Run("yes", plan);
        fmt.ChangePattern("ok{x:D3}");
        CanStart(Check(g, branch, false), branch, false);
    }

    [TestMethod]
    public void RetainedPlaceholderMayReferToALaterExitUntilReactivated()
    {
        var g = new BlueprintGraph();
        var fmt = g.Tool(FormatText);
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 1;
        g.Link(g.Start, loop);
        g.Link(loop, fmt, IterationCatalog.ConditionExit, "arg_x");
        var print = g.Print(loop, "", "exec_loop_body");
        g.Link(fmt, print, "value", "message");
        fmt.ChangePattern("ok");
        g.Run("ok", Check(g, print, true));
        fmt.ChangePattern("ok{x}");
        Check(g, print, false);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void OnlySeededShufflesReadTheSeed(bool active, bool wired)
    {
        var g = new BlueprintGraph();
        var shuffle = g.Tool(ArrayShuffle, "[\"X\"]", (wired ? !active : active).ToString());
        if (wired) g.Link(g.Tool(BooleanLiteral, active.ToString()), shuffle, "value", "seeded");
        g.Link(g.Add(Delay), shuffle, "duration_ms", "seed");
        var loop = g.Add(ForEachLoop);
        g.Link(g.Start, loop);
        g.Link(shuffle, loop, "value", "items");
        g.Link(loop, g.Print(loop, "", "exec_loop_body"), "item", "message");
        var plan = Check(g, loop, !active);
        CanStart(plan, loop, !active);
        if (!active) g.Run("X", plan);
    }

    [TestMethod]
    [DataRow(ArraySet, 0, true, false)]
    [DataRow(ArraySet, 1, false, false)]
    [DataRow(ArrayInsert, 1, true, false)]
    [DataRow(ArrayInsert, 2, false, false)]
    [DataRow(ArraySet, 0, true, true)]
    [DataRow(ArraySet, -1, false, true)]
    [DataRow(ArrayInsert, 1, true, true)]
    [DataRow(ArrayInsert, 2, false, true)]
    public void ArrayEditsReadNewValuesOnlyForValidIndices(NodeKind kind, int index, bool active, bool wired)
    {
        var g = new BlueprintGraph();
        var edit = g.Tool(kind, "[\"X\"]", index.ToString());
        if (wired)
        {
            g.Link(g.Tool(ArrayLiteral, "[\"X\"]"), edit, "value", "items");
            g.Link(g.Number(IntegerAdd, index - 1, 1), edit, "value", "index");
        }
        var text = g.Tool(IntegerToText);
        g.Link(g.Add(Delay), text, "duration_ms", "input");
        g.Link(text, edit, "value", "item");
        var loop = g.Add(ForEachLoop);
        g.Link(g.Start, loop);
        g.Link(edit, loop, "value", "items");
        g.Link(loop, g.Print(loop, "", "exec_loop_body"), "item", "message");
        var plan = Check(g, loop, !active);
        CanStart(plan, loop, !active);
        if (!active) g.Run("X", plan);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ManualStartSkipsOnlyTheUnselectedArm(bool active)
    {
        var g = new BlueprintGraph();
        var choice = g.Number(SelectInteger, active ? 1 : 0, 0, 55);
        g.Link(g.Add(Delay), choice, "duration_ms", "a");
        var output = g.Print(g.Start, "");
        g.Link(choice, output, "value", "message");
        var plan = Check(g, output, !active);
        CanStart(plan, output, !active);
        if (!active) g.Run("55", plan);
    }

    [TestMethod]
    public void StartingOnALoopAllowsItsOwnPreTestButNotItsBound()
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 2;
        g.Link(g.Start, loop);
        var condition = g.Number(IntegerEqual, 0, 1);
        g.Link(loop, condition, "index", "a");
        g.Link(condition, loop, "value", "end_condition");
        g.Print(loop, "X", "exec_loop_body");
        var plan = Check(g, loop, true);
        CanStart(plan, loop, true);
        g.Run("X", plan);
        var size = g.Number(IntegerAdd, 0, 1);
        g.Link(loop, size, "index", "a");
        g.Link(size, loop, "value", "loop_count");
        CanStart(g.Reload(false), loop, false);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NoLoopTestBeforeTheFirstPass(bool empty)
    {
        var g = new BlueprintGraph();
        var loop = (IterationNodeViewModel)g.Add(ForRange);
        loop.SetBound("first_index", empty ? 8 : 0);
        g.Link(g.Start, loop);
        var test = g.Number(IntegerEqual);
        g.Link(g.Add(Delay), test, "duration_ms", "a");
        g.Link(test, loop, "value", "end_condition");
        CanStart(Check(g, loop, empty), loop, empty);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void InsertionAfterTheLastElementAndReroutedMakeArray(bool append)
    {
        var g = new BlueprintGraph();
        var array = g.Tool(MakeArray, "X", "Y");
        var route = g.Factory.CreateRerouteNode(PinKind.StringArray, 0, 0);
        g.Canvas.AddNode(route);
        var edit = g.Tool(ArrayInsert, "[]", append ? "2" : "3");
        g.Link(array, route, "value", "in");
        g.Link(route, edit, "out", "items");
        var text = g.Tool(IntegerToText);
        g.Link(g.Add(Delay), text, "duration_ms", "input");
        g.Link(text, edit, "value", "item");
        var loop = g.Add(ForEachLoop);
        g.Link(g.Start, loop);
        g.Link(edit, loop, "value", "items");
        g.Link(loop, g.Print(loop, "", "exec_loop_body"), "item", "message");
        var plan = Check(g, loop, !append);
        CanStart(plan, loop, !append);
        if (!append) g.Run("X|Y", plan);
    }

    [TestMethod]
    public void AVariableIsNotAConstantEvenIfItsInitialValueIsKnown()
    {
        var g = new BlueprintGraph();
        var pick = new VariableBinding("取第一路", Type: PinKind.Boolean, Literal: "False");
        VariableDefinitions.Save(g.Canvas, null, pick);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        read.Binding = pick;
        var choice = g.Number(SelectInteger, 1, 0, 1);
        g.Link(read, choice, "value", "condition");
        g.Link(g.Add(Delay), choice, "duration_ms", "a");
        var loop = g.Add(ForLoop);
        g.Link(g.Start, loop);
        g.Link(choice, loop, "value", "loop_count");
        g.Print(loop, "X", "exec_loop_body");
        var plan = Check(g, loop, true);
        CanStart(plan, loop, false); // Conservative when the chosen input may need a skipped action.
        g.Run("X", plan);
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [DataRow(true, false)]
    public void OptionalValuesBecomeRequiredInsideAnExpression(bool compute, bool print)
    {
        var g = new BlueprintGraph();
        var source = g.Add(Delay);
        var route = g.Factory.CreateRerouteNode(PinKind.Integer, 0, 0);
        g.Canvas.AddNode(route);
        if (compute)
        {
            var sum = g.Number(IntegerAdd);
            g.Link(source, sum, "duration_ms", "a");
            g.Link(sum, route, "value", "in");
        }
        else g.Link(source, route, "duration_ms", "in");
        var output = g.Add(print ? PrintLog : SetVariable);
        if (output is VariableNodeViewModel variable)
        {
            variable.Binding = new("合计", Type: PinKind.Integer, Literal: "0");
            VariableDefinitions.Save(g.Canvas, null, variable.Binding);
        }
        g.Link(g.Start, output);
        g.Link(route, output, "out", print ? "message" : "input");
        Check(g, output, !compute);
    }
}
