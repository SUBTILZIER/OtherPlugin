using System.Drawing;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ValueToolTests
{
    private static ValueToolNodeViewModel Tool(NodeKind kind, params string[] args)
    {
        var spec = ValueToolCatalog.Find(kind)!;
        var n = new ValueToolNodeViewModel(Guid.NewGuid().ToString("N"), spec);
        for (int i = 0; i < args.Length; i++) n.SetDefault(spec.Arguments[i].Name, args[i]);
        return n;
    }
    private static IReadOnlyDictionary<string, object> Read(NodeBaseViewModel n, GraphEditorService? g = null)
    {
        var plan = g?.BuildExecutionPlan() ?? new GraphExecutionPlan([NodeSerializer.ToRuntimeNode(n)], []);
        return GraphRuntimeExecutor.PreviewTool(plan, n.Id, default);
    }
    private static object Value(NodeKind kind, params string[] args) => Read(Tool(kind, args))["value"];
    private static void Wire(GraphEditorService g, NodeBaseViewModel a, string output, NodeBaseViewModel b, string input)
    {
        var source = a.OutputPins.Single(p => p.Name == output);
        var target = b.InputPins.Single(p => p.Name == input);
        Assert.IsTrue(g.CanConnect(source, target, out var reason), reason);
        g.CreateConnection(source, target);
        g.UpdatePinConnectionStates();
    }

    [TestMethod]
    public void EveryUtilityHasAnEditableSerializableAndEvaluableDefault()
    {
        var registry = NodeRegistry.CreateDefault();
        var provider = new ValueToolInspectorProvider();
        foreach (var spec in ValueToolCatalog.All)
        {
            var node = Tool(spec.Kind);
            Assert.IsTrue(NodeTraits.IsPure(spec.Kind));
            Assert.IsFalse(node.CanDisable || node.CanBreak || NodeTraits.ShouldAssignNodeNumber(spec.Kind));
            Assert.IsTrue(node.InputPins.Concat(node.OutputPins).All(p => p.IsData));
            Assert.IsTrue(registry.TryGetDefinition(spec.Kind, out var definition));
            Assert.AreEqual(spec.Arguments.Length, definition.DefaultValues.Count);
            Assert.IsTrue(definition.ValidationHints.ContainsKey("description"));
            var inspector = new InspectorViewModel();
            provider.Load(node, inspector);
            string saved = JsonSerializer.Serialize(NodeSerializer.ToFileModel(node));
            provider.Apply(node, inspector);
            Assert.AreEqual(saved, JsonSerializer.Serialize(NodeSerializer.ToFileModel(node)), spec.TypeKey);
            var restored = NodeSerializer.FromFileModel(JsonSerializer.Deserialize<NodeFileModel>(saved)!)!;
            var outputs = Read(restored);
            Assert.IsTrue(outputs.Keys.All(key => spec.Outputs.Any(pin => pin.Name == key)));
            foreach (var pin in spec.Outputs)
            {
                if (spec.Kind is (NodeKind.ArrayGetPoint or NodeKind.ArrayRandomPoint or NodeKind.ArrayGet or NodeKind.ArrayRandom)
                    && pin.Name == "value")
                {
                    Assert.IsFalse(outputs.ContainsKey("value"));
                    Assert.AreEqual(false, outputs["valid"]);
                    continue;
                }
                Assert.IsTrue(outputs.TryGetValue(pin.Name, out var value), spec.TypeKey + ":" + pin.Name);
                Assert.IsTrue(pin.Kind switch
                {
                    PinKind.String => value is string,
                    PinKind.Boolean => value is bool,
                    PinKind.Integer => value is int,
                    PinKind.Float => value is double,
                    PinKind.Vector2D => value is Point,
                    PinKind.Color => value is Color,
                    PinKind.Rect => value is Rectangle,
                    PinKind.Image or PinKind.Window => value is string,
                    PinKind.Array => value is JsonElement { ValueKind: JsonValueKind.Array },
                    _ when ArrayKinds.IsTyped(pin.Kind) => value is ArrayValue list && list.Kind == pin.Kind,
                    PinKind.DateTime => value is DateTimeOffset,
                    _ => false
                }, spec.TypeKey);
            }
        }
    }

    [TestMethod]
    [DataRow("格式化字符串", NodeKind.FormatText)]
    [DataRow("format text", NodeKind.FormatText)]
    [DataRow("拆分坐标", NodeKind.BreakPoint)]
    [DataRow("break vector2d", NodeKind.BreakPoint)]
    [DataRow("safe divide", NodeKind.MathSafeDivide)]
    [DataRow("array length", NodeKind.ArrayLength)]
    public void PaletteSearchRecognizesBothLanguages(string query, NodeKind kind)
    {
        Assert.IsTrue(NodeRegistry.CreateDefault().TryGetDefinition(kind, out var definition));
        Assert.IsTrue(NodePaletteController.MatchesFilter(definition, query));
    }

    [TestMethod]
    public void TextSlicePreservesUnicodeAndNewlines()
    {
        string text = "图👩‍💻e\u0301完";
        Assert.AreEqual(4, Value(NodeKind.TextLength, text));
        Assert.AreEqual("图👩‍💻", Value(NodeKind.TextLeft, text, "2"));
        Assert.AreEqual("e\u0301完", Value(NodeKind.TextRight, text, "2"));
        Assert.AreEqual("👩‍💻e\u0301", Value(NodeKind.TextMid, text, "1", "2"));
        Assert.AreEqual(3, Value(NodeKind.TextFind, text, "完"));
        Assert.AreEqual(-1, Value(NodeKind.TextFind, text, "Y"));
        Assert.AreEqual("", Value(NodeKind.TextMid, text, "20", "2"));
        Assert.AreEqual("", Value(NodeKind.TextLeft, text, "0"));
        Assert.AreEqual(text, Value(NodeKind.TextRight, text, int.MaxValue.ToString()));
        Assert.AreEqual("中\n文", Value(NodeKind.TextTrim, " \n中\n文\r\n"));
    }

    [TestMethod]
    public void SearchEditAndSelectionRespectCaseAndBoundaries()
    {
        Assert.AreEqual(false, Value(NodeKind.TextIsEmpty, " "));
        Assert.AreEqual(true, Value(NodeKind.TextIsEmpty, ""));
        Assert.AreEqual(true, Value(NodeKind.TextContains, "A2文字", "a2"));
        Assert.AreEqual(false, Value(NodeKind.TextContains, "A2文字", "a2", "false"));
        Assert.AreEqual(true, Value(NodeKind.TextStartsWith, "ABC", "a"));
        Assert.AreEqual(false, Value(NodeKind.TextEndsWith, "ABcd", "CD", "False"));
        Assert.AreEqual("abc", Value(NodeKind.TextLower, "AbC"));
        Assert.AreEqual("ABC", Value(NodeKind.TextUpper, "AbC"));
        Assert.AreEqual("甲{x}乙{x}", Value(NodeKind.TextReplace, "甲a乙A", "a", "{x}"));
        Assert.AreEqual("未中", Value(NodeKind.SelectText, "False", "命中", "未中"));
        var extracted = Read(Tool(NodeKind.TextBetween, "a[id=71] [B]", "[", "]"));
        Assert.AreEqual("id=71", extracted["value"]); Assert.AreEqual(true, extracted["found"]);
        Assert.AreEqual(false, Read(Tool(NodeKind.TextBetween, "a[x"))["found"]);
        Assert.AreEqual(true, Read(Tool(NodeKind.TextBetween, "[]"))["found"]);
    }

    [TestMethod]
    public void SplitIndexJoinAndInvalidIndexAreDistinct()
    {
        var split = Tool(NodeKind.TextSplit, "汉字<>a<><>b", "<>");
        var join = Tool(NodeKind.TextJoin, "[]", ";");
        var at = Tool(NodeKind.ArrayGetText, "[]", "2");
        var g = new GraphEditorService();
        g.AddNode(split); g.AddNode(join); g.AddNode(at);
        Wire(g, split, "value", join, "items"); Wire(g, split, "value", at, "items");
        Assert.AreEqual("汉字;a;;b", Read(join, g)["value"]);
        StringAssert.Contains(RuntimeContext.FormatValue(Read(split, g)["value"]), "汉字");
        var item = Read(at, g);
        Assert.AreEqual("", item["value"]); Assert.AreEqual(true, item["valid"]);
        at.SetDefault("index", "-1");
        Assert.AreEqual(false, Read(at, g)["valid"]);
        Assert.AreEqual(3, Value(NodeKind.ArrayLength, "[0,1,2]"));
        Assert.AreEqual(true, Value(NodeKind.ArrayIsValid, "[1,2]", "1"));
        Assert.AreEqual(false, Value(NodeKind.ArrayIsValid, "[1,2]", "2"));
        Assert.AreEqual(new Point(4, 5), Value(NodeKind.ArrayGetPoint, "[[-1,2],[4,5]]", "1"));
        foreach (var json in new[] { "[]", "[1]", "[[1]]", "[[1,null]]" })
        {
            var result = Read(Tool(NodeKind.ArrayGetPoint, json));
            Assert.AreEqual(false, result["valid"]);
            Assert.IsFalse(result.ContainsKey("value"));
        }
    }

    [TestMethod]
    public void InvalidInputDoesNotSilentlyProduceData()
    {
        foreach (var node in new[]{Tool(NodeKind.TextSplit,"abc",""),Tool(NodeKind.TextReplace,"a","","b"),
            Tool(NodeKind.TextBetween,"abc","","x"),Tool(NodeKind.OffsetPoint,"bad"),Tool(NodeKind.MakeColor,"256"),
            Tool(NodeKind.TextJoin,"{}"),Tool(NodeKind.TextRight,"abc","-1")})
        {
            Assert.ThrowsExactly<PureNodeEvaluationException>(() => Read(node));
            var g = new GraphEditorService(); g.AddNode(new StartNodeViewModel("s")); g.AddNode(node);
            Assert.IsTrue(new GraphValidator().Validate(g.BuildExecutionPlan()).Issues.Any(i => i.NodeId == node.Id && i.Severity == GraphValidationSeverity.Error), node.Title);
        }
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Value(NodeKind.TextReplace, new string('a', 5000), "a", new string('x', 100)));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Value(NodeKind.TextSplit, new string(',', 5000), ","));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Value(NodeKind.OffsetPoint, "2147483647,20", "1", "0"));
    }

    [TestMethod]
    public void RandomItemAndIndexCorrespondAndEmptyPointIsOmitted()
    {
        var random = Tool(NodeKind.ArrayRandomText, "[1,2,3]");
        for (int i = 0; i < 60; i++)
        {
            var sample = Read(random);
            Assert.AreEqual(true, sample["valid"]);
            Assert.AreEqual(((int)sample["index"] + 1).ToString(), sample["value"]);
        }
        var empty = Read(Tool(NodeKind.ArrayRandomPoint, "[]"));
        Assert.IsFalse(empty.ContainsKey("value"));
        Assert.AreEqual(-1, empty["index"]);
        Assert.AreEqual(false, empty["valid"]);
        var point = Read(Tool(NodeKind.ArrayRandomPoint, "[[-40,211]]"));
        Assert.AreEqual(new Point(-40, 211), point["value"]);
        Assert.AreEqual(0, point["index"]);
    }

    [TestMethod]
    public void TimeAndExtensions()
    {
        Assert.AreEqual("02:05.123", Value(NodeKind.DurationText, "125.123"));
        Assert.AreEqual("00:01.500", Value(NodeKind.DurationText, "1500", "True"));
        Assert.AreEqual("-00:02.000", Value(NodeKind.DurationText, "-1.9999"));
        Assert.AreEqual(".png", Value(NodeKind.PathExtension, "abc.png", "True"));
        Assert.AreEqual("png", Value(NodeKind.PathExtension, "a.01.png"));
        Assert.AreEqual("", Value(NodeKind.PathExtension, "abc"));
    }

    [TestMethod]
    public void PathsAreEvaluatedWithoutFileAccess()
    {
        Assert.AreEqual("标识", Value(NodeKind.FileName, @"C:\图\标识.png", "False"));
        Assert.AreEqual("标识.png", Value(NodeKind.FileName, @"C:\图\标识.png"));
        Assert.AreEqual(@"C:\图", Value(NodeKind.DirectoryName, @"C:\图\标识.png"));
        Assert.AreEqual(@"C:\图\标识.png", Value(NodeKind.CombinePath, @"C:\图", "标识.png"));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Value(NodeKind.CombinePath, @"C:\图", @"D:\a"));
    }

    [TestMethod]
    public void NumberParsersSeparateFailureFromActualZero()
    {
        Assert.AreEqual(true, Value(NodeKind.TextIsNumeric, "1.25e-2"));
        Assert.AreEqual(false, Value(NodeKind.TextIsNumeric, "NaN"));
        Assert.AreEqual(false, Value(NodeKind.TextIsNumeric, "1,000"));
        Assert.AreEqual(120.5, Value(NodeKind.TextToFloat, "120.5"));
        Assert.AreEqual(-42, Value(NodeKind.TextToInt, " -42 "));
        Assert.AreEqual(true, Read(Tool(NodeKind.TextToInt, "0"))["valid"]);
        foreach (var invalid in new[] { "2.5", "2147483648", "hello" })
        {
            var result = Read(Tool(NodeKind.TextToInt, invalid));
            Assert.AreEqual(0, result["value"]); Assert.AreEqual(false, result["valid"]);
        }
    }

    [TestMethod]
    public void CoordinatesAndColorsExposeIndependentTypedOutputs()
    {
        var p = Read(Tool(NodeKind.BreakPoint, "-125,22"));
        Assert.AreEqual(-125, p["x"]); Assert.AreEqual(22, p["y"]);
        Assert.AreEqual(new Point(-120, 12), Value(NodeKind.OffsetPoint, "-125,22", "5", "-10"));
        Assert.AreEqual(5d, Value(NodeKind.PointDistance, "-1,0", "2,4"));
        Assert.AreEqual(true, Value(NodeKind.PointInRect, "-10,0", "-10,0,5,5"));
        Assert.AreEqual(false, Value(NodeKind.PointInRect, "-5,0", "-10,0,5,5"));
        var rgb = Read(Tool(NodeKind.BreakColor, "#4FA3FF"));
        Assert.AreEqual(79, rgb["r"]); Assert.AreEqual(163, rgb["g"]); Assert.AreEqual(255, rgb["b"]);
        Assert.AreEqual("#4FA3FF", RuntimeContext.FormatValue(Value(NodeKind.MakeColor, "79", "163", "255")));
    }

    [TestMethod]
    public void MultiOutputPreviewAndRuntimeUseTheCorrectMember()
    {
        var g = new GraphEditorService(); var start = new StartNodeViewModel("s"); var log = new PrintLogNodeViewModel("p");
        var point = Tool(NodeKind.BreakPoint, "12,-123"); var format = Tool(NodeKind.FormatText);
        g.AddNode(start); g.AddNode(log); g.AddNode(point); g.AddNode(format);
        Wire(g, start, "exec_out", log, "exec_in"); Wire(g, point, "x", format, "arg_x");
        Wire(g, point, "y", format, "arg_y"); Wire(g, format, "value", log, "message");
        var plan = g.BuildExecutionPlan();
        var code = new FinalCodePreviewGenerator().Generate(plan, "main", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        StringAssert.Contains(code.Text, ".x"); StringAssert.Contains(code.Text, ".y");
        Assert.AreEqual(1, code.Text.Split("break_point(").Length - 1);
        Assert.AreEqual("12：-123", Read(format, g)["value"]);
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        var result = executor.Execute(plan, ".", new RuntimeAssetLibrary(new Dictionary<string, GraphExecutionPlan>(), new Dictionary<string, RuntimeCustomEventTarget>()), default, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("已输出：12：-123", journal.Snapshot().Last().Message);
        Assert.AreEqual(2, journal.Snapshot().Length);
    }
}
