using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class CodePreviewFlowTests
{
    private static GraphRuntimeConnection Exec(string from, string to) =>
        new(from, "exec_out", PinKind.Execution, to, "exec_in", PinKind.Execution);

    private static GraphRuntimeNode Number(string id, NodeKind kind) =>
        NodeSerializer.ToRuntimeNode(new NumberNodeViewModel(id, NumericCatalog.Find(kind)!));

    [TestMethod, Timeout(5000, CooperativeCancellation = true)]
    public void RepeatedDiamondsDoNotExpandTheExpressionExponentially()
    {
        List<GraphRuntimeNode> nodes = [GraphRuntimeNode.ForStart("s", "start"), Number("n0", NodeKind.RandomFloat)];
        List<GraphRuntimeConnection> edges = [];
        for (int i = 1; i <= 45; i++)
        {
            nodes.Add(Number($"n{i}", NodeKind.MathAdd));
            foreach (var pin in new[] { "a", "b" })
                edges.Add(new($"n{i - 1}", "value", PinKind.Float, $"n{i}", pin, PinKind.Float));
        }
        nodes.Add(GraphRuntimeNode.ForPrintLog("p", "print", ""));
        edges.Add(Exec("s", "p"));
        edges.Add(new("n45", "value", PinKind.Float, "p", "message", PinKind.String));
        var code = new FinalCodePreviewGenerator().Generate(new(nodes, edges), "math", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        Assert.IsTrue(code.Text.Length < 3000);
        Assert.AreEqual(1, code.Text.Split("random_float_in_range(").Length - 1);
        Assert.AreEqual(45, code.Text.Split("math_add(").Length - 1);
        StringAssert.Contains(code.Text, "v1 :=");
    }

    [TestMethod]
    public void LongChainsAreIterativeAndUseResultReferences()
    {
        List<GraphRuntimeNode> nodes = [GraphRuntimeNode.ForStart("s", "start")];
        List<GraphRuntimeConnection> edges = [];
        for (int i = 0; i < 1000; i++)
        {
            string id = $"n{i}";
            edges.Add(Exec(nodes[^1].Id, id));
            nodes.Add(GraphRuntimeNode.ForDelay(id, "延迟", i));
        }
        nodes.Add(GraphRuntimeNode.ForPrintLog("log", "打印", ""));
        edges.Add(Exec("n999", "log"));
        edges.Add(new("n999", "duration_ms", PinKind.Integer, "log", "message", PinKind.String));
        var code = new FinalCodePreviewGenerator().Generate(new(nodes, edges), "demo", GraphAssetKind.EventGraph);
        Assert.IsNull(code.ErrorMessage);
        StringAssert.Contains(code.Text, "n999 = delay_ms(999)");
        StringAssert.Contains(code.Text, "print(n999.duration_ms)");
        Assert.AreEqual(1000, code.Text.Split("delay_ms(").Length - 1);
    }

    [TestMethod]
    public void FunctionArgumentsAndReturnAreNotResampledAtEachUse()
    {
        var parameter = new GraphParameterDefinition { Id = "v", Name = "值", Type = GraphParameterType.Real, DefaultValue = "0" };
        var function = new GraphExecutionPlan([
            GraphRuntimeNode.ForAssetNode("in", "入口", NodeKind.FunctionEntry, [parameter]),
            GraphRuntimeNode.ForAssetNode("out", "返回", NodeKind.FunctionReturn, [parameter])
        ], [Exec("in", "out"), new("in", "v", PinKind.Float, "out", "v", PinKind.Float)]);
        var plan = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("s", "开始"), Number("n", NodeKind.RandomFloat),
            GraphRuntimeNode.ForFunctionCall("call", "取值", "func", [parameter], [parameter]),
            GraphRuntimeNode.ForPrintLog("print", "打印", "")
        ], [Exec("s", "call"), Exec("call", "print"),
            new("n", "value", PinKind.Float, "call", "v", PinKind.Float),
            new("call", "v", PinKind.Float, "print", "message", PinKind.String)]);
        var code = new FinalCodePreviewGenerator().Generate(plan, "demo", GraphAssetKind.EventGraph,
            new Dictionary<string, GraphExecutionPlan> { ["func"] = function });
        Assert.IsNull(code.ErrorMessage);
        Assert.AreEqual(1, code.Text.Split("random_float_in_range(").Length - 1);
        StringAssert.Contains(code.Text, "return 值=arg.值;");
        StringAssert.Contains(code.Text, "print(call.值)");
    }
}
