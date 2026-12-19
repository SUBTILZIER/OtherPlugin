using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class BlueprintOperatorTests
{
    [TestMethod]
    [DataRow(">", IntegerGreater, FloatGreater)]
    [DataRow("大于", IntegerGreater, FloatGreater)]
    [DataRow("大于等于", IntegerGreaterEqual, FloatGreaterEqual)]
    [DataRow(">=", IntegerGreaterEqual, FloatGreaterEqual)]
    [DataRow("≥", IntegerGreaterEqual, FloatGreaterEqual)]
    [DataRow("小于", IntegerLess, FloatLess)]
    [DataRow("<", IntegerLess, FloatLess)]
    [DataRow("不大于", IntegerLessEqual, FloatLessEqual)]
    [DataRow("<=", IntegerLessEqual, FloatLessEqual)]
    [DataRow("==", IntegerEqual, FloatEqual)]
    [DataRow("等于", IntegerEqual, FloatEqual)]
    [DataRow("=", IntegerEqual, FloatEqual)]
    [DataRow("!=", IntegerNotEqual, FloatNotEqual)]
    [DataRow("≠", IntegerNotEqual, FloatNotEqual)]
    [DataRow("<>", IntegerNotEqual, FloatNotEqual)]
    public void DragAndEnterPicksTheExactTypeAndOperator(string word, NodeKind integer, NodeKind real)
    {
        var f = new NodeFactory();
        var definitions = NodeRegistry.CreateDefault().Definitions.Where(d => d.CanCreate && NodePaletteController.MatchesFilter(d, word));
        foreach (var (from, pin, kind) in new[] { (Delay, "duration_ms", integer), (RandomFloat, "value", real), (If, "condition", integer) })
        {
            var port = f.CreateNode(from, 0, 0).FindPin(pin)!;
            var first = NodePaletteController.SearchResults(definitions.Where(d => NodePaletteController.ConnectionRank(d, port) >= 0), word, port).First();
            Assert.AreEqual(kind, first.NodeKind, word);
            var made = f.CreateNode(first.NodeKind, 0, 0);
            Assert.IsTrue(made.IsCompactCard && made.Height < 80 && !made.CanDisable);
            Assert.AreEqual(PinKind.Boolean, made.OutputPins.Single().Kind);
            Assert.AreEqual(made.Height / 2, made.GetPinAnchor(made.OutputPins.Single()).Y);
        }
    }

    [TestMethod]
    public void PaletteOffersMathInBothDirectionsWithoutGuessingTheLegacyNode()
    {
        var g = new BlueprintGraph();
        var menu = NodeRegistry.CreateDefault().Definitions.Where(d => d.CanCreate);
        var port = g.Add(Delay).FindPin("duration_ms")!;
        var reverse = g.Add(If).FindPin("condition")!;
        NodeKind[] First(PinViewModel pin) => menu.Where(d => NodePaletteController.ConnectionRank(d, pin) >= 0)
            .OrderBy(d => NodePaletteController.SuggestionRank(d, pin)).Take(12).Select(d => d.NodeKind).ToArray();
        CollectionAssert.IsSubsetOf(new[] { IntegerGreater, IntegerGreaterEqual, IntegerLess, IntegerLessEqual, IntegerEqual, IntegerNotEqual, IntegerToFloat, IntegerAdd }, First(port));
        CollectionAssert.IsSubsetOf(new[] { IntegerGreater, IntegerEqual, BooleanAnd, BooleanOr, BooleanNot }, First(reverse));
        foreach (var (word, expected) in new[] { ("整数>",IntegerGreater), ("浮点数>=",FloatGreaterEqual),
            ("!",BooleanNot), ("bool!=",BooleanNotEqual), ("整数等于",IntegerEqual), ("&&",BooleanAnd) })
            Assert.AreEqual(expected, menu.Single(d => NodePaletteController.MatchesFilter(d, word)).NodeKind);
        CollectionAssert.AreEquivalent(new[] { IntegerDivide, MathDivide, MathSafeDivide },
            menu.Where(d => NodePaletteController.MatchesFilter(d, "/")).Select(d => d.NodeKind).ToArray());
        Assert.AreEqual(2, menu.Count(d => NodePaletteController.MatchesFilter(d, "字符串=")));
        foreach (var (query, kind) in new[] { ("字符串相等",TextEqual),("文本相等",TextEqual),("整数转浮点",IntegerToFloat),
                     ("greater equal",IntegerGreaterEqual), ("switch on int",SwitchInteger),("do once",DoOnce), ("++",Increment), ("等待图片消失",WaitImageDisappear) })
            Assert.IsTrue(NodePaletteController.MatchesFilter(menu.Single(d => d.NodeKind == kind), query), query);
    }

    [TestMethod]
    public void FiveDelaysPrintOnly794AfterSaveCompileAndReload()
    {
        var g = new BlueprintGraph();
        var source = g.Tool(ArrayLiteral);
        source.ChangeArrayType(PinKind.IntegerArray);
        source.SetDefault("items", "[493,794,224,497,384]");
        var loop = (IterationNodeViewModel)g.Add(ForEachLoop);
        loop.ChangeArrayType(PinKind.IntegerArray);
        var delay = g.Add(Delay);
        var gt = g.Number(IntegerGreater, 0, 500);
        var branch = g.Add(If);
        var print = g.Print(branch, "", "exec_true");
        g.Print(loop, "结束循环", "exec_completed");
        g.Link(g.Start, loop);
        g.Link(source, loop, "value", "items");
        g.Link(loop, delay, "exec_loop_body");
        g.Link(loop, delay, "item", "delay_ms");
        g.Link(delay, branch);
        g.Link(delay, gt, "duration_ms", "a");
        g.Link(gt, branch, "value", "condition");
        g.Link(delay, print, "duration_ms", "message");
        var script = TestGraphFactory.Script();
        var graph = GraphStructureNormalizer.CreateMainEventGraph("main");
        graph.Graph = g.Canvas.ExportGraphModel("回归");
        script.EventGraphs.Add(graph);
        Assert.IsTrue(new GraphCompileService().CompileAsset([script], script).Success);
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(prepared.Success);
        var rows = g.Run("794|结束循环", prepared.MainPlan);
        var comparisons = rows.Where(r => r.NodeId == branch.Id).Select(r => r.Values!.MathValues![gt.Id]).ToArray();
        StringAssert.Contains(rows.First(r => r.NodeId == branch.Id).Values!.Describe(), "A / B · 整数");
        StringAssert.Contains(rows.First(r => r.NodeId == branch.Id).Values!.Describe(), "布尔  False");
        CollectionAssert.AreEqual(new[] { "493 > 500 → False", "794 > 500 → True", "224 > 500 → False", "497 > 500 → False", "384 > 500 → False" }, comparisons);
        var code = new FinalCodePreviewGenerator().Generate(g.Reload(), "测试", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        StringAssert.Contains(code.Text, "> 500");
        Assert.AreEqual(1, code.Text.Split("delay_ms(").Length - 1);
    }

    [TestMethod]
    public void NumericComparisonsAreStrictAndRangesHaveTwoIndependentEndpoints()
    {
        foreach (int a in new[] { int.MinValue, 499, 500, 501, int.MaxValue })
        {
            foreach (var (integer, real, expected) in new[] { (IntegerGreater,FloatGreater,a>500), (IntegerGreaterEqual,FloatGreaterEqual,a>=500),
                         (IntegerLess,FloatLess,a<500), (IntegerLessEqual,FloatLessEqual,a<=500), (IntegerEqual,FloatEqual,a==500),
                         (IntegerNotEqual,FloatNotEqual,a!=500) })
            {
                var g = new BlueprintGraph();
                Assert.AreEqual(expected, g.Sample(g.Number(integer, a, 500)));
                Assert.AreEqual(expected, g.Sample(g.Number(real, a, 500)));
            }
        }
        foreach (var (inside, outside) in new[] { (IntegerInRange, IntegerNotInRange), (InRange, FloatNotInRange) })
            foreach (int left in new[] { 0, 1 })
                foreach (int right in new[] { 0, 1 })
                    foreach (int value in new[] { 100, 101, 102 })
                    {
                        var g = new BlueprintGraph();
                        bool expected = (value > 100 || left == 1) && (value < 102 || right == 1);
                        Assert.AreEqual(expected, g.Sample(g.Number(inside, value, 100, 102, left, right)));
                        Assert.AreEqual(!expected, g.Sample(g.Number(outside, value, 100, 102, left, right)));
                    }
    }

    [TestMethod]
    [DataRow("001", "1", false, false)]
    [DataRow("1.0", "1", false, false)]
    [DataRow("ABC", "abc", false, true)]
    [DataRow("ABC", "ABC", true, true)]
    [DataRow("A ", "A", false, false)]
    [DataRow("9007199254740992", "9007199254740993", false, false)]
    public void StringsRemainStrings(string a, string b, bool strict, bool folded)
    {
        var g = new BlueprintGraph();
        Assert.AreEqual(strict, g.Sample(g.Tool(TextEqual, a, b))["value"]);
        Assert.AreEqual(!strict, g.Sample(g.Tool(TextNotEqual, a, b))["value"]);
        Assert.AreEqual(folded, g.Sample(g.Tool(TextEqualIgnoreCase, a, b))["value"]);
        Assert.AreEqual(!folded, g.Sample(g.Tool(TextNotEqualIgnoreCase, a, b))["value"]);
    }

    [TestMethod]
    public void FloatTextIsTypedWithoutChangingRawStringsOrExplicitPrecision()
    {
        var g = new BlueprintGraph();
        Assert.AreEqual("497.0", RuntimeContext.FormatValue(497d));
        Assert.AreEqual("497.0", RuntimeContext.FormatValue(497f));
        Assert.AreEqual("497", RuntimeContext.FormatValue(497));
        Assert.AreEqual("00497", RuntimeContext.FormatValue("00497"));
        Assert.AreEqual("0.0", RuntimeContext.FormatValue(0d));
        Assert.AreEqual("1.0E+30", RuntimeContext.FormatValue(1e30));
        Assert.AreEqual("2,0", NumberText.Float(2d, culture: CultureInfo.GetCultureInfo("fr-FR")));
        Assert.AreEqual("497.0", TextFormatter.Format("x", 497d, ""));
        Assert.AreEqual("497.00", TextFormatter.Format("x", 497d, "F2"));
        Assert.AreEqual("497", TextFormatter.Format("x", 497d, "F0"));
        Assert.AreEqual("[497.0,1.25]", ArrayValue.Parse(PinKind.FloatArray, "[497,1.25]").ToString());
        var literal = g.Number(IntegerConstant, 497);
        var cast = g.Number(IntegerToFloat);
        g.Link(literal, cast, "value", "input");
        var p = g.Print(g.Start, "");
        g.Link(cast, p, "value", "message");
        var parsed = g.Tool(TextToFloat, "497");
        g.Link(parsed, g.Print(p, ""), "value", "message");
        var rows = g.Run("497.0|497.0");
        Assert.AreEqual("497.0", rows[1].Values!.MathValues![cast.Id]);
        StringAssert.Contains(rows[2].Values!.MathValues![parsed.Id], "497.0");
    }

    [TestMethod]
    public void AutoConversionIsAVisibleSingleUndoAndFormatTextRetainsRawPins()
    {
        var g = new BlueprintGraph();
        var source = g.Number(IntegerConstant, 50);
        var d = g.Add(Delay);
        var commands = new GraphCommandService(g.Canvas, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        var output = source.FindPin("value")!;
        commands.Execute("提升", () => NumericSourceBuilder.ConnectWithPromotion(g.Canvas, g.Factory, output, d.FindPin("delay_ms")!));
        Assert.AreEqual(2, g.Canvas.Connections.Count);
        Assert.IsTrue(g.Canvas.Nodes.Single(n => n.NodeKind == IntegerToFloat).IsCastCard);
        Assert.IsTrue(commands.Undo());
        Assert.AreEqual(0, g.Canvas.Connections.Count);
        Assert.IsTrue(commands.Redo());
        Assert.AreEqual(2, g.Canvas.Connections.Count);
        var template = g.Tool(FormatText);
        template.ChangePattern("{ms:D3}");
        var left = g.Canvas.Nodes.Single(n => n.Id == source.Id).FindPin("value")!;
        Assert.IsNull(NumericSourceBuilder.ConnectWithPromotion(g.Canvas, g.Factory, left, template.FindPin("arg_ms")!));
        Assert.AreEqual("050", g.Sample(template)["value"]);
        var p = g.Add(PrintLog);
        var cast = NumericSourceBuilder.ConnectWithPromotion(g.Canvas, g.Factory, left, p.FindPin("message")!);
        Assert.AreEqual(IntegerToText, cast!.NodeKind);
    }

    [TestMethod]
    public void InvalidTextDoesNotAccidentallyPassAZeroTestAndTheInactivePathIsLazy()
    {
        var g = new BlueprintGraph();
        var parse = g.Tool(TextToInt, "invalid");
        var compare = g.Number(IntegerEqual, 0, 0);
        g.Link(parse, compare, "value", "a");
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => g.Sample(compare));
        var select = g.Number(SelectInteger, 1, 0, 73);
        g.Link(parse, select, "valid", "condition");
        g.Link(parse, select, "value", "a");
        Assert.AreEqual(73, g.Sample(select));
        Assert.ThrowsExactly<FormatException>(() => RuntimeVariables.Parse(new("长编号", Type: PinKind.Integer, Literal: "2147483648")));
    }
}
