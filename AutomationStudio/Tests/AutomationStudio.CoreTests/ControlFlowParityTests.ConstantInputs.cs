using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

public sealed partial class ControlFlowParityTests
{
    [TestMethod]
    [DataRow(IntegerAdd, 1, 1)]
    [DataRow(IntegerSubtract, 3, 1)]
    [DataRow(IntegerMultiply, -2, -1)]
    [DataRow(IntegerDivide, -5, -2)]
    [DataRow(MathModulo, 5, 3)]
    [DataRow(RandomInteger, 2, 2)]
    [DataRow(StreamInteger, 2, 2)]
    [DataRow(RandomSteppedInteger, 2, 3)]
    public async Task ProvenCountThroughRerouteMatchesTheRealGate(NodeKind kind, int a, int b)
    {
        var g = new BlueprintGraph();
        var click = Input(g, PressReleaseMode.Click);
        var gate = g.Flow(DoN, ("limit", "0"));
        var count = g.Number(kind, a, b);
        var mid = g.Factory.CreateRerouteNode(PinKind.Integer, 0, 0);
        g.Canvas.AddNode(mid);
        g.Link(g.Start, click);
        g.Link(click, gate);
        g.Link(gate, click);
        g.Link(count, mid, "value", "in");
        g.Link(mid, gate, "out", "limit");
        AssertRegistration(g, false);
        var result = await Hotkey(g);
        Assert.IsFalse(result.Protected);
        Assert.AreEqual(3, result.Clicks);
    }

    [TestMethod]
    [DataRow("variable")]
    [DataRow("random")]
    [DataRow("step")]
    [DataRow("stream")]
    [DataRow("unknownSeed")]
    [DataRow("select")]
    public void DynamicCountIsNotAControlProof(string source)
    {
        var g = new BlueprintGraph();
        var click = Input(g, PressReleaseMode.Click);
        var gate = g.Flow(DoN, ("limit", "2"));
        g.Link(g.Start, click);
        g.Link(click, gate);
        g.Link(gate, click);
        NodeBaseViewModel count = source switch
        {
            "random" => g.Number(RandomInteger, 1, 2),
            "stream" => g.Number(StreamInteger, 1, 2, 42),
            "step" => g.Number(RandomSteppedInteger, 2, 4, 2),
            "unknownSeed" => g.Number(StreamInteger, 2, 2, 42),
            "select" => g.Number(SelectInteger, 1, 0, 2),
            _ => g.Number(IntegerAdd, 1, 1)
        };
        if (source == "unknownSeed") g.Link(Read(g, "seed", PinKind.Integer, "42"), count, "value", "seed");
        if (source == "variable") g.Link(Read(g, "count", PinKind.Integer, "1"), count, "value", "a");
        if (source == "select") g.Link(Read(g, "branch", PinKind.Boolean, "False"), count, "value", "condition");
        g.Link(count, gate, "value", "limit");
        AssertRegistration(g, true);
    }

    [TestMethod]
    [DataRow(IntegerMultiply, int.MaxValue, 2)]
    [DataRow(IntegerDivide, int.MinValue, -1)]
    [DataRow(IntegerDivide, 3, 0)]
    [DataRow(IntegerAdd, int.MaxValue, 1)]
    [DataRow(IntegerSubtract, int.MinValue, 1)]
    [DataRow(RandomInteger, 3, 1)]
    public void ArithmeticErrorsNeverTurnIntoGateCounts(NodeKind kind, int a, int b)
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN, ("limit", "0"));
        g.Link(g.Number(kind, a, b), gate, "value", "limit");
        var plan = g.Canvas.BuildExecutionPlan();
        Assert.IsNull(ScriptFlow.KnownGateLimit(plan, plan.Index.GetNode(gate.Id)!));
    }

    [TestMethod]
    [DataRow("fraction")]
    [DataRow("nonfinite")]
    [DataRow("disabled")]
    [DataRow("missing")]
    [DataRow("cycle")]
    [DataRow("output")]
    public void MalformedOrUnavailableNumericInputCannotCertifyARepeat(string mode)
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN);
        var add = g.Number(IntegerAdd, 1, 1);
        g.Link(add, gate, "value", "limit");
        var saved = g.Canvas.BuildExecutionPlan();
        var source = saved.Index.GetNode(add.Id)!;
        var input = saved.Index.GetNode(gate.Id)!;
        var wire = saved.Connections.Single();
        var nodes = new List<GraphRuntimeNode> { input };
        var edges = new List<GraphRuntimeConnection>();
        if (mode is "fraction" or "nonfinite")
            source = source with { NumericInputs = new Dictionary<string, double>
                { ["a"] = mode == "fraction" ? 1.5 : double.NaN, ["b"] = 1 } };
        if (mode == "disabled") source = source with { Disabled = true };
        if (mode == "output") wire = wire with { SourcePinName = "unknown" };
        if (mode == "cycle") edges.Add(wire with { TargetNodeId = add.Id, TargetPinName = "a" });
        if (mode != "missing") nodes.Add(source);
        edges.Add(wire);
        Assert.IsNull(ScriptFlow.KnownGateLimit(new(nodes, edges), input));
    }

    [TestMethod]
    public void AComputedNegativeLimitIsDiagnosedBeforeDispatch()
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN);
        g.Link(g.Start, gate);
        g.Link(g.Number(IntegerSubtract, 1, 2), gate, "value", "limit");
        var plan = g.Reload(false);
        Assert.IsNull(ScriptFlow.KnownGateLimit(plan, plan.Index.GetNode(gate.Id)!));
        Assert.IsTrue(new GraphValidator().Validate(plan).Issues.Any(issue =>
            issue.NodeId == gate.Id && issue.Severity == GraphValidationSeverity.Error &&
            issue.Message.Contains("放行次数")));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task UnchosenVariableDoesNotInvalidateTheSelectedConstant(int chooseA)
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN);
        var key = Input(g, PressReleaseMode.Click);
        var choice = g.Number(SelectInteger, chooseA, 2, 2);
        g.Link(Read(g, "unused", PinKind.Integer, "3"), choice, "value", chooseA == 1 ? "b" : "a");
        g.Link(choice, gate, "value", "limit");
        g.Link(g.Start, key);
        g.Link(key, gate);
        g.Link(gate, key);
        AssertRegistration(g, false);
        Assert.AreEqual(3, (await Hotkey(g)).Clicks);
    }

    [TestMethod]
    [DataRow(RandomSteppedInteger, 0.0)]
    [DataRow(StreamInteger, 2.5)]
    public void AFixedIntervalStillNeedsValidStepAndSeed(NodeKind kind, double invalid)
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN);
        var draw = g.Number(kind, 2, 2, 3);
        g.Link(draw, gate, "value", "limit");
        var plan = g.Canvas.BuildExecutionPlan();
        var input = plan.Index.GetNode(gate.Id)!;
        var source = plan.Index.GetNode(draw.Id)! with
        {
            NumericInputs = new Dictionary<string, double>
            {
                ["min"] = 2, ["max"] = 2, [kind == StreamInteger ? "seed" : "step"] = invalid
            }
        };
        Assert.IsNull(ScriptFlow.KnownGateLimit(new([source, input], plan.Connections), input));
    }

    [TestMethod]
    [DataRow(1.5,2)]
    [DataRow(2.49,2)]
    [DataRow(2.5,3)]
    public async Task NestedConversionUsesRuntimeRounding(double n, int expected)
    {
        var g = new BlueprintGraph();
        var gate = g.Flow(DoN);
        var key = Input(g, PressReleaseMode.Click);
        var plus = g.Number(MathAdd, n, 0);
        var round = g.Number(MathRound);
        g.Link(plus, round, "value", "input");
        g.Link(round, gate, "value", "limit");
        g.Link(g.Start, key);
        g.Link(key, gate);
        g.Link(gate, key);
        AssertRegistration(g, false);
        Assert.AreEqual(expected + 1, (await Hotkey(g)).Clicks);
    }
}
