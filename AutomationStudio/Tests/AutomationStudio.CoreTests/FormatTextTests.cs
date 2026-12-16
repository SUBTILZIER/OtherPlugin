using System.Drawing;
using System.Globalization;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class FormatTextTests
{
    private static ValueToolNodeViewModel Format(string template) =>
        new("format", ValueToolCatalog.Find(NodeKind.FormatText)!, template);

    private static void Link(GraphEditorService g, NodeBaseViewModel from, string source, NodeBaseViewModel to, string target)
    {
        var a = from.OutputPins.Single(p => p.Name == source);
        var b = to.InputPins.Single(p => p.Name == target);
        Assert.IsTrue(g.CanConnect(a, b, out var message), message);
        g.CreateConnection(a, b);
        g.UpdatePinConnectionStates();
    }

    private static string Read(GraphEditorService g, ValueToolNodeViewModel format) =>
        (string)GraphRuntimeExecutor.PreviewTool(g.BuildExecutionPlan(), format.Id, default)["value"];

    private static GraphCommandService Commands(GraphEditorService g) =>
        new(g, () => GraphAssetKind.EventGraph, () => { }, _ => { });

    [TestMethod]
    public void NamedMultilinePinsTrackNamesNotIndexesAndKeepTheirConnections()
    {
        var format = Format(TextPattern.ImageExample);
        var factory = new NodeFactory();
        var g = new GraphEditorService();
        g.AddNode(new StartNodeViewModel("entry"));
        var hit = (NumberNodeViewModel)factory.CreateNode(NodeKind.RandomChance, 0, 0);
        hit.TrySetDefault("chance", 100);
        var position = (NumberNodeViewModel)factory.CreateNode(NodeKind.MakePoint, 0, 0);
        position.TrySetDefault("x", -303); position.TrySetDefault("y", 87);
        foreach (var n in new NodeBaseViewModel[] { hit, position, format }) g.AddNode(n);
        Link(g, hit, "value", format, "arg_x");
        Link(g, position, "value", format, "arg_y");
        Assert.AreEqual("找图截图True：\n找图坐标(-303, 87)", Read(g, format));
        var original = format.InputPins[0];
        format.ChangePattern("坐标 {y:X} / {y:Y}；{x:成功|失败}，重复 {x}");
        Assert.AreSame(original, format.InputPins[1]);
        Assert.AreEqual(2, format.InputPins.Count);
        Assert.AreEqual("坐标 -303 / 87；成功，重复 True", Read(g, format));
        Assert.IsTrue(g.Connections.All(c => format.InputPins.Contains(c.TargetPin)));
        format.ChangePattern("{y} {");
        Assert.IsNotNull(format.Parsed!.Error);
        Assert.AreEqual(2, format.InputPins.Count);
        Assert.IsTrue(new GraphValidator().Validate(g.BuildExecutionPlan()).HasErrors);
        format.ChangePattern("{y}");
        Assert.AreEqual("x", format.Unused.Single().Label);
        StringAssert.Contains(format.InputPins[1].DisplayName, "未用");
        format.ChangePattern("{y}{x}");
        Assert.AreEqual("x", format.InputPins[1].DisplayName);
        Assert.IsFalse(format.Unused.Any());
        Assert.AreEqual("(-303, 87)True", Read(g, format));
    }

    [TestMethod]
    public void OrphanWiresSurviveRoundTripAndRemovalIsUndoable()
    {
        var format = Format("{x}{y}");
        var g = new GraphEditorService(); g.AddNode(new StartNodeViewModel("entry"));
        var number = new NodeFactory().CreateNode(NodeKind.IntegerConstant, 0, 0);
        g.AddNode(number); g.AddNode(format);
        Link(g, number, "value", format, "arg_y");
        format.SetDefault("arg_x", "正文");
        format.ChangePattern("{x}");
        string json = JsonSerializer.Serialize(g.ExportGraphModel("main"));
        var restored = new GraphEditorService();
        restored.LoadFromModel(JsonSerializer.Deserialize<GraphFileModel>(json)!);
        ValueToolNodeViewModel Get() => restored.Nodes.OfType<ValueToolNodeViewModel>().Single();
        Assert.AreEqual(1, restored.Connections.Count);
        Assert.AreEqual("正文", Read(restored, Get()));
        var history = Commands(restored);
        history.Execute("drop", () => FormatActions.DropUnused(restored, Get()));
        Assert.AreEqual(1, Get().InputPins.Count);
        Assert.AreEqual(0, restored.Connections.Count);
        Assert.IsTrue(history.Undo());
        Assert.AreEqual("arg_y", restored.Connections.Single().TargetPin.Name);
        Assert.IsTrue(history.Redo());
        Assert.AreEqual(1, Get().InputPins.Count);
    }

    [TestMethod]
    public void TemplateEditsAndLiteralDefaultsAreGroupedWithoutLosingOtherValues()
    {
        var g = new GraphEditorService(); g.AddNode(new StartNodeViewModel("entry"));
        var history = Commands(g);
        var node = Format("{x}+{y}");
        g.AddNode(node);
        node.SetDefault("arg_x", "一");
        node.SetDefault("arg_y", "二");
        var group = new object();
        foreach (var text in new[] { "{y} {", "{y} + {x}", "{y} + {x} = {合计}" })
        {
            var before = NodeSerializer.ToFileModel(node);
            node.ChangePattern(text);
            history.RecordNodeEdit(before, node, group);
        }
        Assert.AreEqual("二 + 一 = ", Read(g, node));
        Assert.IsTrue(history.Undo());
        Assert.AreEqual("一+二", Read(g, g.Nodes.OfType<ValueToolNodeViewModel>().Single()));
        Assert.IsTrue(history.Redo());
        var redone = g.Nodes.OfType<ValueToolNodeViewModel>().Single();
        Assert.AreEqual("二 + 一 = ", Read(g, redone));
        redone.SetDefault("arg_合计", "三");
        var saved = NodeSerializer.ToFileModel(redone);
        var copy = GraphModelCopyMapper.Copy(saved);
        saved.ValueInputs!["arg_合计"] = "旧";
        Assert.AreEqual("三", copy.ValueInputs!["arg_合计"]);
    }

    [TestMethod]
    public void UserTextAndEscapedBracesAreNeverReparsed()
    {
        var node = Format("{{{姓名}}}\n{0} / {姓名}\n{{原样}}");
        node.SetDefault("arg_姓名", "{0}");
        node.SetDefault("arg_0", "50%  $1{姓名} 🌟");
        var g = new GraphEditorService(); g.AddNode(node);
        Assert.AreEqual("{{0}}\n50%  $1{姓名} 🌟 / {0}\n{原样}", Read(g, node));
        Assert.AreEqual(2, node.InputPins.Count);
        node.ChangePattern("{{}}"); Assert.AreEqual("{}", Read(g, node));
        node.ChangePattern(""); Assert.AreEqual("", Read(g, node));
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("}")]
    [DataRow("{}")]
    [DataRow("{ }")]
    [DataRow("{name:}")]
    [DataRow("{a.b}")]
    [DataRow("{a:b:c}")]
    [DataRow("{a:N999999999}")]
    [DataRow("{a,1000000}")]
    [DataRow("{a:{b}}")]
    [DataRow("{a|b}")]
    [DataRow("{a:a|b|c}")]
    public void InvalidFormatGetsLocatedDiagnostic(string raw)
    {
        var tool = Format(raw);
        var g = new GraphEditorService(); g.AddNode(new StartNodeViewModel("entry")); g.AddNode(tool);
        var issues = new GraphValidator().Validate(g.BuildExecutionPlan()).Issues;
        Assert.IsTrue(issues.Any(i => i.Severity == GraphValidationSeverity.Error && i.NodeId == tool.Id));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Read(g, tool));
    }

    [TestMethod]
    public void BoundsRejectExcessiveExpansion()
    {
        Assert.IsNotNull(TextPattern.Parse(new string('a', TextPattern.MaxLength + 1)).Error);
        Assert.IsNotNull(TextPattern.Parse(string.Concat(Enumerable.Range(0, 33).Select(i => "{p" + i + "}"))).Error);
        var many = TextPattern.Parse(string.Concat(Enumerable.Repeat("{x}", 1000)));
        Assert.IsNull(many.Error);
        Assert.AreEqual(1, many.Names.Count);
        Assert.ThrowsExactly<FormatException>(() => many.Render((_, _) => new string('a', 100)));
    }

    [TestMethod]
    public void NumericAndDateFormattingUseInvariantPunctuation()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.AreEqual("7.50", TextFormatter.Format("a", 7.5, "F2"));
            Assert.AreEqual("007", TextFormatter.Format("a", "7", "D3"));
            Assert.AreEqual("-08.4", TextFormatter.Format("a", -8.4, "00.0"));
            Assert.AreEqual("85.0 %", TextFormatter.Format("a", .85, "P1"));
            Assert.AreEqual("02:03:04", TextFormatter.Format("t", new DateTimeOffset(2026, 2, 1, 2, 3, 4, TimeSpan.Zero), "HH:mm:ss"));
            Assert.AreEqual("未找到", TextFormatter.Format("b", false, "找到|未找到"));
            Assert.ThrowsExactly<FormatException>(() => TextFormatter.Format("p", true, "F1"));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    public void SameDrawWithMultipleFormatsInOneActionAndCorrectCodePreview()
    {
        var g = new GraphEditorService(); g.AddNode(new StartNodeViewModel("entry"));
        var random = new NodeFactory().CreateNode(NodeKind.RandomInteger, 0, 0);
        var format = Format("{x:D3} / {x} / {y}");
        var log = new PrintLogNodeViewModel("out");
        g.AddNode(random); g.AddNode(format); g.AddNode(log);
        Link(g, random, "value", format, "arg_x"); Link(g, random, "value", format, "arg_y");
        Link(g, g.Nodes[0], "exec_out", log, "exec_in"); Link(g, format, "value", log, "message");
        var plan = g.BuildExecutionPlan();
        var code = new FinalCodePreviewGenerator().Generate(plan, "sample", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        StringAssert.Contains(code.Text, "format_text(");
        StringAssert.Contains(code.Text, "{x:D3}");
        Assert.AreEqual(1, code.Text.Split("random_integer_in_range(").Length - 1);
        for (int i = 0; i < 32; i++)
        {
            var parts = Read(g, format).Split(" / ");
            Assert.AreEqual(int.Parse(parts[0]), int.Parse(parts[1]));
            Assert.AreEqual(3, parts[0].Length);
            Assert.AreEqual(parts[1], parts[2]);
        }
    }

    [TestMethod]
    public void ConvertingExistingConcatRetainsOldInputsAndConsumers()
    {
        var f = new NodeFactory(); var g = new GraphEditorService(); g.AddNode(new StartNodeViewModel("entry"));
        var cat = (CommonNodeViewModel)f.CreateNode(NodeKind.StringConcat, 200, 300);
        cat.VariadicInputCount = 3;
        cat.SetVariadicInputDefault("right", "---");
        var orig = f.CreateNode(NodeKind.IntegerConstant, 0, 100);
        var last = f.CreateNode(NodeKind.MakePoint, 0, 200);
        var log = f.CreateNode(NodeKind.PrintLog, 800, 100);
        var second = f.CreateNode(NodeKind.TextLength, 800, 300);
        foreach (var n in new[] { cat, orig, last, log, second }) g.AddNode(n);
        Link(g, orig, "value", cat, "left"); Link(g, last, "value", cat, CommonNodeViewModel.VariadicInputName(3));
        Link(g, cat, "value", log, "message"); Link(g, cat, "value", second, "text");
        var h = Commands(g);
        h.Execute("convert", () => FormatActions.ConvertConcat(g, cat));
        var converted = g.Nodes.OfType<ValueToolNodeViewModel>().Single(t => t.IsFormat);
        Assert.AreEqual(cat.Id, converted.Id);
        Assert.AreEqual("0---(0, 0)", Read(g, converted));
        Assert.AreEqual(4, g.Connections.Count);
        Assert.IsTrue(h.Undo());
        Assert.IsTrue(g.Nodes.Any(n => n.NodeKind == NodeKind.StringConcat));
        Assert.AreEqual(4, g.Connections.Count);
        Assert.IsTrue(h.Redo());
        Assert.IsFalse(g.Nodes.Any(n => n.NodeKind == NodeKind.StringConcat));
        Assert.AreEqual(4, g.Connections.Count);
    }

    [TestMethod]
    public void ExistingExecutionConnectionIsNeverReplaced()
    {
        var g = new GraphEditorService(); var f = new NodeFactory();
        var find = f.CreateFindImageNode(); var delay = f.CreateNode(NodeKind.Delay, 400, 0);
        g.AddNode(find); g.AddNode(delay); Link(g, find, "exec_out", delay, "exec_in");
        var format = FormatActions.FromImage(g, f, find);
        Assert.IsNotNull(format);
        Assert.AreEqual(delay, g.Connections.Single(c => c.SourcePin.IsExecution).TargetPin.Owner);
        Assert.AreEqual(3, g.Nodes.Count);
        Assert.AreEqual(3, g.Connections.Count);
    }
}
