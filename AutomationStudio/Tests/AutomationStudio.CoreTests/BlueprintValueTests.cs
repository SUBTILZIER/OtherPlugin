using System.Drawing;
using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class BlueprintValueTests
{
    private static object Calculate(NodeKind kind, params double[] args)
    {
        var g = new BlueprintGraph();
        return g.Sample(g.Number(kind, args));
    }
    private static IReadOnlyDictionary<string, object> Evaluate(NodeKind kind, params string[] inputs)
    {
        var g = new BlueprintGraph();
        return g.Sample(g.Tool(kind, inputs));
    }
    private static object Value(NodeKind kind, params string[] inputs) => Evaluate(kind, inputs)["value"];

    [TestMethod]
    public void IntegerMathStaysIntegralAndChecksBoundaries()
    {
        Assert.AreEqual(int.MinValue, Calculate(IntegerMin, int.MinValue, 7));
        Assert.AreEqual(int.MaxValue, Calculate(IntegerMax, int.MaxValue, -1));
        Assert.AreEqual(25, Calculate(IntegerClamp, 31, 1, 25));
        Assert.AreEqual(23, Calculate(IntegerAbs, -23));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Calculate(IntegerAbs, int.MinValue));
        Assert.AreEqual(true, Calculate(IntegerOdd, -7));
        Assert.AreEqual(true, Calculate(IntegerEven, -6));
        Assert.AreEqual(false, Calculate(IntegerPowerOfTwo, 0));
        Assert.AreEqual(true, Calculate(IntegerPowerOfTwo, 1024));
        Assert.AreEqual(true, Calculate(IntegerMultiple, int.MinValue, -1));
        Assert.AreEqual(true, Calculate(IntegerIsZero, 0));
        Assert.AreEqual(true, Calculate(FloatIsZero, -0d));
        Assert.AreEqual(false, Calculate(FloatIsZero, 1e-7));
        Assert.AreEqual(true, Calculate(FloatNearlyZero, -.001, .001));
        Assert.AreEqual(2, Calculate(IntegerAnd, 6, 3));
        Assert.AreEqual(7, Calculate(IntegerOr, 6, 3));
        Assert.AreEqual(5, Calculate(IntegerXor, 6, 3));
        Assert.AreEqual(-2, Calculate(IntegerNot, 1));
        Assert.AreEqual(.5, Calculate(MillisecondsToSeconds, 500));
        Assert.AreEqual(3, Calculate(IntegerWrap, -1, 0, 3));
        Assert.AreEqual(0, Calculate(IntegerWrap, 4, 0, 3));
        Assert.AreEqual(int.MinValue, Calculate(IntegerWrap, int.MinValue, int.MinValue, int.MaxValue));
        Assert.AreEqual(-1, Calculate(IntegerSign, int.MinValue));
        Assert.AreEqual(350d, Calculate(FloatWrap, -10, 0, 360));
        Assert.AreEqual(0d, Calculate(FloatWrap, 360, 0, 360));
        Assert.AreEqual(false, Calculate(StreamChance, 0, 42));
        Assert.AreEqual(true, Calculate(StreamChance, 100, 42));
    }

    [TestMethod]
    public void UeStyleInterpolationAnglesAndInvalidDomains()
    {
        Assert.AreEqual(20d, Calculate(DeltaAngle, 350, 10));
        Assert.AreEqual(-20d, Calculate(DeltaAngle, 10, 350));
        Assert.AreEqual(180d, Calculate(NormalizeAngle, -540));
        Assert.AreEqual(90d, (double)Calculate(MathAsin, 1), 1e-12);
        Assert.AreEqual(90d, (double)Calculate(MathAcos, 0), 1e-12);
        Assert.AreEqual(45d, (double)Calculate(MathAtan, 1), 1e-12);
        Assert.AreEqual(3d, (double)Calculate(FloatLogBase, 8, 2), 1e-12);
        Assert.AreEqual(0.125, Calculate(EaseInOut, 0, 1, .25, 2));
        Assert.AreEqual(12d, Calculate(InterpConstant, 10, 20, .2, 10));
        Assert.AreEqual(10d, Calculate(InterpConstant, 20, 10, .5, 100));
        Assert.AreEqual(25d, Calculate(InterpTo, 0, 100, .25, 1));
        Assert.AreEqual(100d, Calculate(InterpTo, 0, 100, .25, 0));
        Assert.IsNotNull(NumericCatalog.Find(FloatLogBase)!.Check(_ => 1));
        Assert.IsNotNull(NumericCatalog.Find(IntegerMultiple)!.Check(_ => 0));
        Assert.IsNotNull(NumericCatalog.Find(MathAcos)!.Check(_ => 2));
        Assert.IsNotNull(NumericCatalog.Find(EaseInOut)!.Check(_ => 0));
    }

    [TestMethod]
    public void RandomStreamsAreRepeatablePerNodeAndDoNotResampleAtAFanOut()
    {
        var g = new BlueprintGraph();
        var integer = g.Number(StreamInteger, -10, 17, 42);
        var real = g.Number(StreamFloat, .5, .7, 1);
        var boolean = g.Number(StreamBoolean, 100);
        var delta = g.Number(IntegerSubtract);
        g.Link(integer, delta, "value", "a"); g.Link(integer, delta, "value", "b");
        var plan = g.Reload();
        object[] Draw(NodeBaseViewModel n) => GraphRuntimeExecutor.PreviewNumbers(plan, n.Id, 64, default);
        foreach (var node in new[] { integer, real, boolean })
        {
            var first = Draw(node);
            Assert.IsTrue(first.Distinct().Count() > 1);
            CollectionAssert.AreEqual(first, Draw(node));
        }
        Assert.IsTrue(Draw(integer).Cast<int>().All(x => x is >= -10 and <= 17));
        Assert.IsTrue(Draw(real).Cast<double>().All(x => x is >= .5 and < .7));
        Assert.IsTrue(Draw(delta).All(v => Equals(v, 0)));
    }

    [TestMethod]
    public void LogicAndTypedParsingWorkWithEveryValue()
    {
        foreach (bool a in new[] { false, true })
            foreach (bool b in new[] { false, true })
            {
                var args = new[] { a.ToString(), b.ToString() };
                Assert.AreEqual(a == b, Value(BooleanEqual, args));
                Assert.AreEqual(a != b, Value(BooleanNotEqual, args));
                Assert.AreEqual(a ^ b, Value(BooleanXor, args));
                Assert.AreEqual(!(a && b), Value(BooleanNand, args));
                Assert.AreEqual(!(a || b), Value(BooleanNor, args));
                Assert.AreEqual(a ? 1 : 0, Value(BooleanToInteger, args[0]));
                Assert.AreEqual(a, Calculate(IntegerToBoolean, a ? -3 : 0));
                Assert.AreEqual(a.ToString(), Value(BooleanToText, args[0]));
                Assert.AreEqual(a, Value(BooleanLiteral, args[0]));
            }
        foreach (var s in new[] { "True", "false", "1", "0", "真", "假", " TRUE " })
            Assert.AreEqual(true, Evaluate(TextToBoolean, s)["valid"]);
        Assert.AreEqual(false, Evaluate(TextToBoolean, "ok")["valid"]);
        Assert.AreEqual("-100", Value(IntegerToText, "-100"));
        Assert.AreEqual("20.0", Value(FloatToText, "20"));
        Assert.AreEqual("-2.13", Value(FloatToText, "-2.125", "2"));
        Assert.AreEqual("1.23000", Value(FloatToText, "1.23", "5"));
        Assert.AreEqual(true, Value(TextIsBlank, " \r\n　"));
        Assert.AreEqual(false, Value(TextNotContains, "test", "TEST", "True"));
        Assert.AreEqual("a👍🏽猫", Value(TextReverse, "猫👍🏽a"));
        Assert.AreEqual("00猫", Value(TextLeftPad, "猫", "3", "0"));
        Assert.AreEqual("1🙂🙂", Value(TextRightPad, "1", "3", "🙂"));
        var pair = Evaluate(TextSplitPair, "x:1:test", ":", "True");
        Assert.AreEqual("x:1", pair["left"]); Assert.AreEqual("test", pair["right"]);
        var missing = Evaluate(TextSplitPair, "xyz", ":");
        Assert.AreEqual(false, missing["found"]); Assert.AreEqual("xyz", missing["left"]);
    }

    [TestMethod]
    public void SelectNeverEvaluatesInactiveMissingProducer()
    {
        var g = new BlueprintGraph();
        var notRun = g.Add(GetMousePosition);
        var choice = g.Tool(SelectPoint, "False", "5,10", "10,20");
        g.Link(notRun, choice, "position", "a");
        Assert.AreEqual(new Point(10, 20), g.Sample(choice)["value"]);
        g.Link(choice, g.Print(g.Start, ""), "value", "message");
        g.Run("(10, 20)");
        Assert.AreEqual(Color.FromArgb(255, 0, 0), Value(SelectColor, "False", "#001122", "#FF0000"));
        Assert.AreEqual(false, Value(SelectBoolean, "True", "False", "True"));
        Assert.AreEqual(new Rectangle(1, 2, 3, 4), Value(SelectRect, "True", "1,2,3,4"));
        Assert.AreEqual("b", Value(SelectImage, "False", "a", "b"));
        Assert.AreEqual("a", Value(SelectWindowValue, "True", "a", "b"));
    }

    [TestMethod]
    public void CoordinatesAndColorsValidateAndPreserveTypes()
    {
        Assert.AreEqual(new Point(-10, 5), Value(TextToPoint, "(-10, 5)"));
        Assert.AreEqual("(10, -5)", Value(PointToText, "10,-5"));
        Assert.IsFalse(Evaluate(TextToPoint, "1,2,3").ContainsKey("value"));
        Assert.AreEqual(true, Value(PointEqual, "1,1", "1,1"));
        Assert.AreEqual(true, Value(PointNearlyEqual, "0,0", "3,4", "5"));
        Assert.AreEqual(new Point(-2, 3), Value(PointSubtract, "3,4", "5,1"));
        Assert.AreEqual(90d, Value(PointAngle, "0,0", "0,1"));
        Assert.AreEqual(new Point(-1, 1), Value(PointLerp, "-1,0", "0,1", "0.5"));
        Assert.AreEqual(new Rectangle(1, 2, 3, 4), Value(MakeRect, "1", "2", "3", "4"));
        Assert.AreEqual(3, Evaluate(BreakRect, "1,2,3,4")["width"]);
        Assert.AreEqual(new Point(2, 4), Value(RectCenter, "1,2,3,4"));
        Assert.AreEqual("#00ABC0", Value(ColorToText, "#00abc0"));
        Assert.AreEqual(Color.FromArgb(0, 171, 192), Value(TextToColor, "00abc0"));
        Assert.IsFalse(Evaluate(TextToColor, "#12X456").ContainsKey("value"));
        Assert.AreEqual(true, Value(ColorEqual, "#FFAA11", "#ffaa11"));
        Assert.AreEqual(true, Value(ColorNearlyEqual, "#000000", "#0A0A0A", "10"));
        Assert.AreEqual(false, Value(ColorNearlyEqual, "#000000", "#00000B", "10"));
        Assert.AreEqual(5d, Value(ColorDistance, "#030400", "#000000"));
        Assert.AreEqual(Color.FromArgb(128, 128, 128), Value(ColorLerp, "#000000", "#FFFFFF", "0.5"));
    }

    [TestMethod]
    public void ArrayChangesNeverMutateInputsOrConvertStringsToNumbers()
    {
        var g = new BlueprintGraph();
        var input = g.Tool(ArrayLiteral);
        input.ChangeArrayType(PinKind.IntegerArray);
        input.SetDefault("items", "[10,2,10,-5]");
        IReadOnlyDictionary<string, object> Apply(NodeKind op, params (string key, string value)[] args)
        {
            var tool = g.Tool(op);
            g.Link(input, tool, "value", "items");
            Assert.AreEqual(PinKind.IntegerArray, tool.ArrayKind);
            foreach (var (key, value) in args) tool.SetDefault(key, value);
            return g.Sample(tool);
        }
        Assert.AreEqual("[10,2,-5]", Apply(ArrayUnique)["value"].ToString());
        Assert.AreEqual("[10,2,10,-5]", Apply(ArrayAddUnique, ("item", "10"))["value"].ToString());
        Assert.AreEqual(4, Apply(ArrayAddUnique, ("item", "0"))["index"]);
        var remove = Apply(ArrayRemoveItem, ("item", "10"));
        Assert.AreEqual(2, remove["removed"]); Assert.AreEqual("[2,-5]", remove["value"].ToString());
        Assert.AreEqual("[2,10,10,-5]", Apply(ArraySwap)["value"].ToString());
        Assert.AreEqual(false, Apply(ArraySwap, ("index", "99"))["valid"]);
        Assert.AreEqual("[-5,2,10,10]", Apply(ArraySort)["value"].ToString());
        Assert.AreEqual("[10,10,2,-5]", Apply(ArraySort, ("descending", "True"))["value"].ToString());
        Assert.AreEqual(true, Apply(ArrayEqual, ("other", "[10,2,10,-5]"))["value"]);
        Assert.AreEqual(false, Apply(ArrayEqual, ("other", "[2,10,10,-5]"))["value"]);
        Assert.AreEqual("[1,2]", Apply(SelectArray, ("condition", "False"), ("other", "[1,2]"))["value"].ToString());
        var shuffled = (ArrayValue)Apply(ArrayShuffle, ("seeded", "True"))["value"];
        Assert.AreEqual("[-5,2,10,10]", shuffled.Sorted(false).ToString());
        Assert.AreEqual(shuffled.ToString(), Apply(ArrayShuffle, ("seeded", "True"))["value"].ToString());
        Assert.AreEqual("[10,2,10,-5]", g.Sample(input)["value"].ToString());
        Assert.AreEqual("[\"001\",\"1\"]", Value(ArrayUnique, "[\"001\",\"1\",\"001\"]").ToString());
    }

    [TestMethod]
    public void TimeAndGeometryPreservePrecisionAndRejectImpossibleDates()
    {
        Assert.AreEqual(Math.PI, Value(PiConstant));
        Assert.AreEqual(Math.Tau, Value(TauConstant));
        Assert.AreEqual(new Point(5, 7), Value(PointAdd, "2,3", "3,4"));
        Assert.AreEqual(new Point(-2, 3), Value(PointScale, "-1,2", "1.5"));
        Assert.AreEqual(new Point(4, 7), Value(PointRotate, "7,4", "4,4", "90"));
        Assert.AreEqual(11d, Value(PointDot, "1,2", "3,4"));
        Assert.AreEqual(-2d, Value(PointCross, "1,2", "3,4"));
        Assert.AreEqual(25d, Value(PointDistanceSquared, "0,0", "3,4"));
        Assert.AreEqual(false, Value(RectIntersects, "0,0,100,100", "100,50,30,30"));
        Assert.AreEqual(true, Value(RectIntersects, "2147483645,0,10,10", "2147483647,0,1,1"));
        Assert.AreEqual(TimeSpan.Zero, ((DateTimeOffset)Value(UtcNow)).Offset);
        var leap = new DateTimeOffset(2024, 2, 29, 23, 59, 59, 500, TimeSpan.FromHours(8));
        Assert.AreEqual(leap, Value(MakeDate, "2024", "2", "29", "23", "59", "59", "500", "480"));
        Assert.AreEqual(leap, Value(TextToDate, "2024-02-29T23:59:59.500+08:00"));
        Assert.AreEqual(false, Evaluate(TextToDate, "2025-02-29")["valid"]);
        Assert.AreEqual(leap.AddSeconds(.5), Value(DateAddSeconds, leap.ToString("O"), "0.5"));
        Assert.AreEqual(.5, Value(DateDiffSeconds, leap.ToString("O"), "2024-02-29T16:00:00Z"));
        var parts = Evaluate(BreakDate, leap.ToString("O"));
        Assert.AreEqual(480, parts["offset"]); Assert.AreEqual(4, parts["weekday"]); Assert.AreEqual(500, parts["ms"]);
        var g = new BlueprintGraph();
        var impossible = g.Tool(MakeDate, "2025", "2", "29");
        Assert.IsTrue(new GraphValidator().Validate(g.Reload(false)).Issues.Any(i => i.NodeId == impossible.Id && i.Message.Contains("不存在")));
    }

    [TestMethod]
    public void KnownGenericProducersDoNotOfferIncompatibleArrayOperations()
    {
        var g = new BlueprintGraph();
        var split = g.Tool(TextSplit, "10,20", ",");
        var numbers = g.Tool(IntegerArraySum);
        var images = g.Add(FindImage);
        var registry = AutomationStudioWpf.Nodes.NodeRegistry.CreateDefault();
        Assert.IsTrue(registry.TryGetDefinition(IntegerArraySum, out var def));
        foreach (var output in new[] { split.FindPin("value")!, images.FindPin("matches")! })
        {
            Assert.IsFalse(g.Canvas.CanConnect(output, numbers.FindPin("items")!, out _));
            Assert.AreEqual(-1, AutomationStudioWpf.Interaction.NodePaletteController.ConnectionRank(def, output));
        }
        var route = new RerouteNodeViewModel("through", PinKind.Array);
        g.Canvas.AddNode(route);
        g.Link(split, route, "value", "in");
        g.Link(route, numbers, "out", "items");
        var errors = new GraphValidator().Validate(g.Reload(false));
        Assert.IsTrue(errors.Issues.Any(e => e.NodeId == numbers.Id && e.Message.Contains("数组类型不匹配")));
    }

    [TestMethod]
    public void SelectImageDefaultsParticipateInPortableAssets()
    {
        var g = new BlueprintGraph();
        var node = g.Tool(SelectImage, "True", "A.png", "B.png");
        var model = g.Canvas.ExportGraphModel("select");
        var images = GraphResources.Images(model).ToList();
        Assert.HasCount(2, images);
        foreach (var image in images) image.Replace("asset://" + image.Path);
        var inputs = model.Nodes.Single(n => n.Id == node.Id).ValueInputs!;
        Assert.AreEqual("asset://A.png", inputs["a"]);
        Assert.AreEqual("asset://B.png", inputs["b"]);
    }

    [TestMethod]
    public void NumericalAggregatesHandleEmptyTiesOverflowAndPrecision()
    {
        Assert.AreEqual(10, Value(IntegerArraySum, "[4,6]"));
        Assert.AreEqual(0, Value(IntegerArraySum, "[]"));
        Assert.AreEqual(1.5, Value(IntegerArrayAverage, "[1,2]"));
        Assert.AreEqual(0, Evaluate(IntegerArrayMax, "[5,3,5]")["index"]);
        Assert.AreEqual(-1, Evaluate(FloatArrayMin, "[]")["index"]);
        Assert.IsFalse(Evaluate(FloatArrayAverage, "[]").ContainsKey("value"));
        Assert.AreEqual(false, Evaluate(IntegerArrayMin, "[]")["valid"]);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Value(IntegerArraySum, "[2147483647,1]"));
        Assert.AreEqual(1d, Value(FloatArraySum, "[1e18,1,-1e18]"));
        var highest = double.MaxValue.ToString("R", CultureInfo.InvariantCulture);
        Assert.AreEqual(double.MaxValue, Value(FloatArrayAverage, $"[{highest},{highest}]"));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Value(FloatArraySum, $"[{highest},{highest}]"));
    }
}
