using System.Drawing;
using System.Globalization;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ArrayVariableTests
{
    private static ValueToolNodeViewModel Make(NodeKind kind, PinKind type, params string[] args)
    {
        var spec = ArrayToolCatalog.For(kind, type);
        var tool = new ValueToolNodeViewModel(Guid.NewGuid().ToString("N"), spec);
        for (int i = 0; i < args.Length; i++) tool.SetDefault(spec.Arguments[i].Name, args[i]);
        return tool;
    }
    private static ValueToolNodeViewModel Load(ValueToolNodeViewModel node)
    {
        var model = NodeSerializer.ToFileModel(node);
        var clone = GraphModelCopyMapper.Copy(model);
        Assert.AreNotSame(model.ValueInputs, clone.ValueInputs);
        var loaded = NodeSerializer.FromFileModel(JsonSerializer.Deserialize<NodeFileModel>(JsonSerializer.Serialize(clone))!);
        return (ValueToolNodeViewModel)loaded!;
    }
    private static IReadOnlyDictionary<string, object> Read(ValueToolNodeViewModel tool)
    {
        var restored = Load(tool);
        Assert.AreEqual(tool.ArrayKind, restored.ArrayKind);
        return GraphRuntimeExecutor.PreviewTool(new([NodeSerializer.ToRuntimeNode(restored)], []), restored.Id, default);
    }
    private static GraphCommandService Commands(GraphEditorService graph) =>
        new(graph, () => graph.CurrentAssetKind, () => { }, _ => { });

    [TestMethod]
    [DataRow(PinKind.StringArray, "[\"甲\",\"乙\",\"丙\"]")]
    [DataRow(PinKind.IntegerArray, "[-2147483648,0,2147483647]")]
    [DataRow(PinKind.FloatArray, "[0.5,-0.25,123]")]
    [DataRow(PinKind.BooleanArray, "[true,false]")]
    [DataRow(PinKind.PointArray, "[[0,-4],[10,15]]")]
    [DataRow(PinKind.ColorArray, "[\"#FF0011\",\"#000000\"]")]
    public void AllArrayOperationsRetainTypedPinsThroughInspectorAndJson(PinKind type, string items)
    {
        foreach (var def in ArrayToolCatalog.Defaults)
        {
            var tool = Make(def.Kind, type);
            if (!tool.IsMakeArray) tool.SetDefault("items", items);
            Assert.AreEqual(type, tool.ArrayKind);
            var editor = new InspectorViewModel(); var provider = new ValueToolInspectorProvider();
            var before = JsonSerializer.Serialize(NodeSerializer.ToFileModel(tool));
            provider.Load(tool, editor); provider.Apply(tool, editor);
            Assert.AreEqual(before, JsonSerializer.Serialize(NodeSerializer.ToFileModel(tool)), tool.Title);
            var restored = Load(tool);
            CollectionAssert.AreEqual(tool.InputPins.Select(p => p.Kind).ToArray(), restored.InputPins.Select(p => p.Kind).ToArray());
            CollectionAssert.AreEqual(tool.OutputPins.Select(p => p.Kind).ToArray(), restored.OutputPins.Select(p => p.Kind).ToArray());
            Assert.IsFalse(restored.InputPins.Concat(restored.OutputPins).Any(p => p.IsExecution));
            Assert.IsTrue(NodeTraits.IsPure(tool.NodeKind));
            var data = Read(tool);
            Assert.IsTrue(data.ContainsKey("value"), tool.Title);
            if (data["value"] is ArrayValue array) Assert.AreEqual(type, array.Kind);
            if (def.Kind == NodeKind.ArrayGet)
                Assert.AreEqual(ArrayValue.Parse(type, items)[0], data["value"]);
        }
    }

    [TestMethod]
    [DataRow(PinKind.IntegerArray, "[1.5]")]
    [DataRow(PinKind.IntegerArray, "[2147483648]")]
    [DataRow(PinKind.FloatArray, "[1e309]")]
    [DataRow(PinKind.BooleanArray, "[0]")]
    [DataRow(PinKind.StringArray, "[42]")]
    [DataRow(PinKind.PointArray, "[[1.5,4]]")]
    [DataRow(PinKind.PointArray, "[[1,4,2]]")]
    [DataRow(PinKind.ColorArray, "[\"#ABC\"]")]
    [DataRow(PinKind.StringArray, "[null]")]
    [DataRow(PinKind.StringArray, "{}")]
    public void InvalidElementOrContainerIsNotImplicitlyChanged(PinKind type, string text)
    {
        Assert.ThrowsExactly<FormatException>(() => ArrayValue.Parse(type, text));
        var graph = new GraphEditorService(); graph.NewMainEventGraph();
        var tool = Make(NodeKind.ArrayGet, type, text);
        graph.AddNode(tool);
        Assert.IsTrue(new GraphValidator().Validate(graph.BuildExecutionPlan()).Issues.Any(i => i.NodeId == tool.Id));
    }

    [TestMethod]
    public void LimitsApplyToCreationAndAppend()
    {
        var exact = ArrayValue.FromRows(PinKind.IntegerArray, Enumerable.Repeat("2", 4096));
        Assert.AreEqual(4096, exact.Count);
        Assert.ThrowsExactly<FormatException>(() => exact.Edit(items => items.Add(1)));
        Assert.ThrowsExactly<FormatException>(() => exact.Append(exact));
        Assert.ThrowsExactly<FormatException>(() => ArrayValue.FromRows(PinKind.StringArray, [new string('x', 65537)]));
        Assert.AreEqual(4096, exact.Count);
    }

    [TestMethod]
    [DataRow(NodeKind.ArrayAdd, "9", "", "[1,2,3,9]")]
    [DataRow(NodeKind.ArrayAppend, "[4,5]", "", "[1,2,3,4,5]")]
    [DataRow(NodeKind.ArraySet, "1", "55", "[1,55,3]")]
    [DataRow(NodeKind.ArrayInsert, "0", "99", "[99,1,2,3]")]
    [DataRow(NodeKind.ArrayInsert, "3", "9", "[1,2,3,9]")]
    [DataRow(NodeKind.ArrayRemoveAt, "2", "", "[1,2]")]
    [DataRow(NodeKind.ArrayClear, "", "", "[]")]
    [DataRow(NodeKind.ArrayReverse, "", "", "[3,2,1]")]
    [DataRow(NodeKind.ArraySlice, "1", "100", "[2,3]")]
    [DataRow(NodeKind.ArraySlice, "4", "2", "[]")]
    [DataRow(NodeKind.ArrayFind, "3", "", "2")]
    [DataRow(NodeKind.ArrayFind, "4", "", "-1")]
    [DataRow(NodeKind.ArrayContains, "1", "", "True")]
    public void ArrayEditsReturnNewValues(NodeKind op, string a, string b, string expected)
    {
        var args = new List<string> { "[1,2,3]" };
        if (a.Length > 0) args.Add(a);
        if (b.Length > 0) args.Add(b);
        var t = Make(op, PinKind.IntegerArray, args.ToArray());
        var result = Read(t);
        Assert.AreEqual(expected, RuntimeContext.FormatValue(result["value"]));
        Assert.AreEqual("[1,2,3]", t.Default("items"));
        if (op == NodeKind.ArrayAdd) Assert.AreEqual(3, result["index"]);
    }

    [TestMethod]
    [DataRow(NodeKind.ArraySet)]
    [DataRow(NodeKind.ArrayInsert)]
    [DataRow(NodeKind.ArrayRemoveAt)]
    [DataRow(NodeKind.ArrayGet)]
    public void InvalidIndexDoesNotMutateOrInventAnElement(NodeKind kind)
    {
        foreach (var i in new[] { "-1", "3", "2147483647" })
        {
            var result = Read(Make(kind, PinKind.PointArray, "[[2,5]]", i));
            Assert.AreEqual(false, result["valid"]);
            if (kind == NodeKind.ArrayGet) Assert.IsFalse(result.ContainsKey("value"));
            else Assert.AreEqual("[[2,5]]", RuntimeContext.FormatValue(result["value"]));
        }
    }

    [TestMethod]
    public void TypedRandomValueMatchesItsIndex()
    {
        int[] sequence = [5, 42, -127];
        var pick = Make(NodeKind.ArrayRandom, PinKind.IntegerArray, JsonSerializer.Serialize(sequence));
        for (int i = 0; i < 80; i++)
        {
            var result = Read(pick);
            Assert.AreEqual(sequence[(int)result["index"]], result["value"]);
            Assert.AreEqual(true, result["valid"]);
        }
        var empty = Read(Make(NodeKind.ArrayRandom, PinKind.IntegerArray));
        Assert.AreEqual(-1, empty["index"]);
        Assert.IsFalse(empty.ContainsKey("value"));
    }

    [TestMethod]
    public void DynamicMakePinsPreserveValuesAndCount()
    {
        var node = Make(NodeKind.MakeArray, PinKind.IntegerArray, "17", "21");
        Assert.IsTrue(node.AddDynamicPin());
        node.SetDefault("item_2", "-400");
        Assert.AreEqual("[17,21,-400]", Read(node)["value"].ToString());
        Assert.IsTrue(node.RemoveLastDynamicPin()); Assert.IsTrue(node.RemoveLastDynamicPin());
        Assert.IsFalse(node.RemoveLastDynamicPin());
        Assert.AreEqual("[17]", Read(node)["value"].ToString());
        while (node.AddDynamicPin()) { }
        Assert.AreEqual(64, Load(node).InputPins.Count);
    }

    [TestMethod]
    public void DeclarationWithoutNodesPersistsAndReferenceEditsAreUndoable()
    {
        var graph = new GraphEditorService(); graph.NewMainEventGraph();
        var v = new VariableBinding("可用", Type: PinKind.IntegerArray, Literal: "[5,10]");
        VariableDefinitions.Save(graph, null, v);
        var model = graph.ExportGraphModel("demo");
        var clone = GraphModelCopyMapper.Copy(model);
        model.Variables!.Clear();
        graph.LoadFromModel(clone);
        Assert.AreEqual(v, graph.Variables.Single());
        var get = new VariableNodeViewModel("get", NodeKind.GetVariable, v);
        var set = new VariableNodeViewModel("set", NodeKind.SetVariable, v with { Literal = "[25]" });
        graph.AddNode(get); graph.AddNode(set);
        var history = Commands(graph);
        var next = v with { Name = "长度列表", Literal = "[3,4,5]" };
        history.Execute("重命名", () => VariableDefinitions.Save(graph, v, next));
        Assert.AreEqual(next, get.Binding);
        Assert.AreEqual(next.Name, set.Binding.Name);
        Assert.AreEqual("[25]", set.Binding.Literal);
        Assert.IsFalse(VariableDefinitions.Remove(graph, next));
        Assert.IsTrue(history.Undo()); Assert.AreEqual(v, graph.Variables.Single());
        Assert.IsTrue(graph.Nodes.OfType<VariableNodeViewModel>().All(n => n.Binding.Name == v.Name));
        Assert.IsTrue(history.Redo()); Assert.AreEqual(next, graph.Variables.Single());
        Assert.ThrowsExactly<FormatException>(() => VariableDefinitions.Save(graph, null, next));
        Assert.ThrowsExactly<FormatException>(() => VariableDefinitions.Save(graph, next, next with { Type = PinKind.FloatArray }));
        graph.RemoveNode(graph.Nodes.Single(n => n.Id == "get"));
        graph.RemoveNode(graph.Nodes.Single(n => n.Id == "set"));
        Assert.AreEqual(next, graph.Variables.Single());
        Assert.IsTrue(VariableDefinitions.Remove(graph, next));
    }

    [TestMethod]
    public void ScriptDefaultsRemainLocalToOneRunAndForkWritesArePrivate()
    {
        var b = new VariableBinding("数组", VariableScope.Script, PinKind.IntegerArray, "[1]");
        using var parent = new RuntimeContext(); parent.Variables.Initialize([b]);
        var a = (ArrayValue)parent.Variables.Read(b);
        using var child = parent.CreateChild(); child.Variables.Write(b, a.Edit(x => x.Add(20)));
        using var branch = parent.Fork(parent.SnapshotValues());
        branch.Variables.Write(b, a.Edit(x => x.Clear()));
        Assert.AreEqual("[]", branch.Variables.Read(b).ToString());
        Assert.AreEqual("[1,20]", parent.Variables.Read(b).ToString());
        Assert.AreEqual("[1]", a.ToString());
        using var fresh = new RuntimeContext(); fresh.Variables.Initialize([b]);
        Assert.AreEqual("[1]", fresh.Variables.Read(b).ToString());
    }

    [TestMethod]
    public void APlainGetPreviewUsesTheDeclaredDefaultNotAnOldNodeLiteral()
    {
        var graph = new GraphEditorService(); graph.NewMainEventGraph();
        var v = new VariableBinding("坐标", Type: PinKind.PointArray, Literal: "[[3,4]]");
        VariableDefinitions.Save(graph, null, v);
        var read = new VariableNodeViewModel("read", NodeKind.GetVariable, v with { Literal = "[]" });
        var get = Make(NodeKind.ArrayGet, PinKind.StringArray);
        graph.AddNode(read); graph.AddNode(get);
        var from = read.FindPin("value")!; var to = get.FindPin("items")!;
        Assert.IsTrue(graph.CanConnect(from, to, out _));
        graph.CreateConnection(from, to);
        Assert.AreSame(to, get.FindPin("items"));
        Assert.AreEqual(PinKind.Vector2D, get.FindPin("value")!.Kind);
        var data = GraphRuntimeExecutor.PreviewTool(graph.BuildExecutionPlan(), get.Id, default, out var initial);
        Assert.IsTrue(initial);
        Assert.AreEqual(new Point(3, 4), data["value"]);
        Assert.IsFalse(get.CanChangeArrayType);
        graph.ClearConnectionsForPin(to);
        Assert.IsTrue(get.CanChangeArrayType);
        get.ChangeArrayType(PinKind.IntegerArray);
        Assert.AreEqual(PinKind.Integer, get.FindPin("value")!.Kind);
    }

    [TestMethod]
    public void KnownAndGenericArraysCanUseNativeOutputsWithoutGuessingCoordinates()
    {
        Assert.IsTrue(PinCompatibility.Accepts(PinKind.Array, PinKind.PointArray));
        Assert.IsTrue(PinCompatibility.Accepts(PinKind.FloatArray, PinKind.Array));
        Assert.IsFalse(PinCompatibility.Accepts(PinKind.IntegerArray, PinKind.FloatArray));
        Assert.AreEqual("[(4, 7)]", "[" + RuntimeContext.FormatValue(ArrayValue.Require(PinKind.PointArray, new[] { new Point(4, 7) })[0]) + "]");
        Assert.ThrowsExactly<FormatException>(() => ArrayValue.Require(PinKind.IntegerArray, new[] { new Point(4, 7) }));
        var graph = new GraphEditorService(); graph.NewMainEventGraph();
        var factory = new NodeFactory(); var find = factory.CreateFindImageNode();
        var each = (IterationNodeViewModel)factory.CreateNode(NodeKind.ForEachLoop, 500, 100);
        graph.AddNode(find); graph.AddNode(each);
        graph.CreateConnection(find.FindPin("matches")!, each.FindPin("items")!);
        Assert.AreEqual(PinKind.Vector2D, each.FindPin("item")!.Kind);
        Assert.AreEqual(PinKind.PointArray, each.ArrayKind);
    }

    [TestMethod]
    [DataRow(NodeKind.IntegerAdd, 9, 4, 13)]
    [DataRow(NodeKind.IntegerSubtract, -4, 9, -13)]
    [DataRow(NodeKind.IntegerMultiply, -4, -4, 16)]
    [DataRow(NodeKind.IntegerDivide, -7, 3, -2)]
    public void IntegerMathStaysInteger(NodeKind op, int a, int b, int result)
    {
        var n = new NumberNodeViewModel("num", NumericCatalog.Find(op)!);
        n.TrySetDefault("a", a); n.TrySetDefault("b", b);
        var values = GraphRuntimeExecutor.PreviewNumbers(new([NodeSerializer.ToRuntimeNode(n)], []), n.Id, 1, default);
        Assert.AreEqual(result, values[0]);
    }

    [TestMethod]
    public void NativeConversionsAndCheckedOverflow()
    {
        object Cast(NodeKind kind, double value)
        {
            var n = new NumberNodeViewModel("n", NumericCatalog.Find(kind)!);
            n.TrySetDefault(n.Spec.Arguments[0].Name, value);
            if (kind == NodeKind.IntegerAdd) n.TrySetDefault("b", 1);
            return GraphRuntimeExecutor.PreviewNumbers(new([NodeSerializer.ToRuntimeNode(n)], []), "n", 1, default)[0];
        }
        Assert.AreEqual(-4d, Cast(NodeKind.IntegerToFloat, -4));
        Assert.AreEqual(-4, Cast(NodeKind.MathTruncate, -4.99));
        Assert.AreEqual(-5, Cast(NodeKind.MathRound, -4.5));
        Assert.AreEqual(-5, Cast(NodeKind.MathFloor, -4.01));
        Assert.AreEqual(-4, Cast(NodeKind.MathCeiling, -4.88));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Cast(NodeKind.IntegerAdd, int.MaxValue));
    }
}
