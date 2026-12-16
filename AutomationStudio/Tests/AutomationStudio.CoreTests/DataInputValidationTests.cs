using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class DataInputValidationTests
{
    [TestMethod]
    [DataRow(-3, -1, GraphValidationSeverity.Error)]
    [DataRow(-2, 3, GraphValidationSeverity.Warning)]
    [DataRow(0, 1500, GraphValidationSeverity.Info)]
    public void StaticDelayCheckDifferentiatesPossibleAndDefiniteErrors(int low, int high, GraphValidationSeverity expected)
    {
        var graph = StarterGraph.CreateDataFlow("main");
        var rng = graph.Nodes.Single(n => n.NodeTypeKey == "random_integer_in_range");
        rng.NumericInputs!["min"] = low; rng.NumericInputs["max"] = high;
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = graph;
        script.EventGraphs.Add(main);
        var compilation = new GraphCompileService().CompileAsset([script], script);
        Assert.AreEqual(expected != GraphValidationSeverity.Error, compilation.Success);
        var time = graph.Nodes.Single(n => n.NodeTypeKey == "delay");
        if (expected == GraphValidationSeverity.Info) Assert.IsEmpty(compilation.Issues);
        else Assert.IsTrue(compilation.Issues.Any(i => i.NodeId == time.Id && i.Severity == expected && i.Message.Contains("等待时长")));
    }

    [TestMethod]
    public void ConstantThroughRerouteRevealsAZeroDivisorWithoutRunning()
    {
        var zero = new NumberNodeViewModel("zero", NumericCatalog.Find(NodeKind.FloatConstant)!);
        var div = new NumberNodeViewModel("div", NumericCatalog.Find(NodeKind.MathDivide)!);
        var route = new RerouteNodeViewModel("route", PinKind.Float);
        var plan = new GraphExecutionPlan([NodeSerializer.ToRuntimeNode(zero), NodeSerializer.ToRuntimeNode(div),
            NodeSerializer.ToRuntimeNode(route)], [
            new("zero", "value", PinKind.Float, "route", "in", PinKind.Float),
            new("route", "out", PinKind.Float, "div", "b", PinKind.Float)
        ]);
        var issues = new List<GraphValidationIssue>();
        GraphValidator.ValidateDataFlow(plan, issues);
        Assert.IsTrue(issues.Any(i => i.NodeId == "div" && i.Message.Contains("除数") && i.Severity == GraphValidationSeverity.Error));
    }

    [TestMethod]
    public void SamePreviewBatchSupportsOrderedAndFrequencyChartsAtExtremeValues()
    {
        var sample = new NumberSamples([false, true, false, false]);
        Assert.HasCount(4, sample.Sequence);
        Assert.HasCount(2, sample.Frequency);
        Assert.AreEqual(1d, sample.Frequency[0].Fraction);
        StringAssert.Contains(sample.Frequency[1].Hint, "1 次");
        var zero = new NumberSamples([0, 0, 0, 0]);
        Assert.HasCount(1, zero.Frequency);
        Assert.IsTrue(zero.Sequence.All(n => n.Fraction == .5));
        var wide = new NumberSamples([double.MinValue, double.MaxValue, .. Enumerable.Range(0, 60).Cast<object>()]);
        Assert.HasCount(10, wide.Frequency);
        Assert.IsTrue(wide.Frequency.Concat(wide.Sequence).All(n => n.Fraction is >= 0 and <= 1));
    }

    [TestMethod]
    [DataRow("123456", "234", "Contains", true)]
    [DataRow("123456", "234", "NotContains", false)]
    [DataRow("AS_Demo", "as_", "StartsWith", true)]
    [DataRow("AS_Demo", "Demo", "endswith", true)]
    [DataRow("2", "1", ">", true)]
    [DataRow("x", "x", ">", false)]
    [DataRow("1.0", "1", "Equal", true)]
    [DataRow("Key", "KEY", "NotEqual", false)]
    [DataRow("1.25", "1.5", "<", true)]
    public void ComparisonModesHandleTextAndNumbersSeparately(string left, string right, string op, bool expected)
    {
        Assert.AreEqual(expected, ValueComparison.Evaluate(left, right, op));
    }

    [TestMethod]
    public void InvariantOutputIsNotInterpretedAsLocalizedThousands()
    {
        CultureInfo old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.IsTrue(ValueComparison.Evaluate("1.50", "2", "LessThan"));
            Assert.IsTrue(ValueComparison.Evaluate("1,5", "1.5", "=="));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [TestMethod]
    public void OperatorDropdownPreservesLegacyTokensUntilChanged()
    {
        var compare = new CommonNodeViewModel("compare", NodeKind.Compare, "compare", "比较") { Text3 = ">=" };
        var provider = new CommonNodeInspectorProvider();
        var inspector = new InspectorViewModel();
        provider.Load(compare, inspector);
        var op = inspector.Find("operator")!;
        Assert.AreEqual("GreaterOrEqual", op.SelectedOption);
        provider.Apply(compare, inspector);
        Assert.AreEqual(">=", compare.Text3);
        op.SelectedOption = "Contains";
        provider.Apply(compare, inspector);
        Assert.AreEqual("Contains", compare.Text3);
    }
}
