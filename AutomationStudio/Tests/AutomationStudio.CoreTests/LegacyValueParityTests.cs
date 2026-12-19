using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class LegacyValueParityTests
{
    [TestMethod]
    [DataRow("0", "5E-324", -1)]
    [DataRow("5E-324", "0", 1)]
    [DataRow("123456789012345678", "123456789012345679", -1)]
    [DataRow("-123456789012345678", "-123456789012345679", 1)]
    [DataRow("9007199254740993.0", "9007199254740992", 1)]
    [DataRow("1.23456789012345678e17", "123456789012345678", 0)]
    [DataRow("0001,250", "+.125e1", 0)]
    [DataRow("1,000000000000000001", "1.000000000000000002", -1)]
    [DataRow("-0,00", "0", 0)]
    public void EveryNumericPredicateUsesTheSameOrdering(string a, string b, int order)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var g = new BlueprintGraph();
            var compare = (CommonNodeViewModel)g.Add(Compare);
            g.Link(g.Tool(TextLiteral, a), compare, "value", "left");
            compare.Text2 = b;
            var branch = g.Add(If);
            g.Link(g.Start, branch);
            g.Link(compare, branch, "result", "condition");
            g.Print(branch, "yes", "exec_true");
            g.Print(branch, "no", "exec_false");
            foreach (var (op, expected) in new[]
                { ("==", order == 0), ("!=", order != 0), ("<", order < 0),
                  (">", order > 0), ("<=", order <= 0), (">=", order >= 0) })
            {
                compare.Text3 = op;
                var plan = g.Reload();
                Assert.AreEqual(expected, GraphRuntimeExecutor.PreviewTool(plan, compare.Id, default)["result"], op);
                g.Run(expected ? "yes" : "no", plan);
            }
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void ConcatenationHonorsTheTextBudgetBeforeMaterializingTheOutput(bool wired, bool overflow)
    {
        var g = new BlueprintGraph();
        var concat = (CommonNodeViewModel)g.Add(StringConcat);
        if (wired)
        {
            NodeBaseViewModel previous = g.Tool(TextLiteral, "x");
            for (int length = 1; length < TextPattern.MaxResult / 2; length *= 2)
            {
                var next = g.Add(StringConcat);
                g.Link(previous, next, "value", "left");
                g.Link(previous, next, "value", "right");
                previous = next;
            }
            g.Link(previous, concat, "value", "left");
            g.Link(previous, concat, "value", "right");
        }
        else
        {
            concat.SetVariadicInputDefault("left", new string('x', TextPattern.MaxResult / 2));
            concat.SetVariadicInputDefault("right", new string('x', TextPattern.MaxResult / 2));
        }
        if (overflow)
        {
            Assert.IsTrue(concat.AddVariadicInput());
            concat.SetVariadicInputDefault(CommonNodeViewModel.VariadicInputName(3), "多");
        }
        var sink = (VariableNodeViewModel)g.Add(SetVariable);
        sink.Binding = new("输出", Type: PinKind.String, Literal: "");
        VariableDefinitions.Save(g.Canvas, null, sink.Binding);
        g.Link(g.Start, sink);
        g.Link(concat, sink, "value", "input");
        var plan = g.Reload();
        object Preview() => GraphRuntimeExecutor.PreviewTool(plan, concat.Id, default)["value"];
        if (overflow)
            Assert.ThrowsExactly<PureNodeEvaluationException>(() => Preview());
        else
            Assert.AreEqual(TextPattern.MaxResult, ((string)Preview()).Length);
        var result = new GraphRuntimeExecutor().Execute(plan, ".");
        Assert.AreEqual(!overflow, result.Success);
        if (overflow) StringAssert.Contains(result.Message, TextPattern.MaxResult.ToString());
    }
}
