using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

internal sealed class BlueprintGraph
{
    internal readonly NodeFactory Factory = new();
    internal readonly GraphEditorService Canvas = new();
    internal readonly NodeBaseViewModel Start;
    internal BlueprintGraph()
    {
        Start = Factory.CreateStartNode();
        Canvas.AddNode(Start);
    }
    internal NodeBaseViewModel Add(NodeKind kind)
    {
        var node = Factory.CreateNode(kind, 0, 0);
        Canvas.AddNode(node);
        return node;
    }
    internal NumberNodeViewModel Number(NodeKind kind, params double[] values)
    {
        var node = (NumberNodeViewModel)Add(kind);
        for (int i = 0; i < values.Length; i++)
            Assert.IsTrue(node.TrySetDefault(node.Spec.Arguments[i].Name, values[i]), node.Title);
        return node;
    }
    internal ValueToolNodeViewModel Tool(NodeKind kind, params string[] values)
    {
        var node = (ValueToolNodeViewModel)Add(kind);
        for (int i = 0; i < values.Length; i++) node.SetDefault(node.Fields[i].Name, values[i]);
        return node;
    }
    internal FlowNodeViewModel Flow(NodeKind kind, params (string Name, string Value)[] settings)
    {
        var node = (FlowNodeViewModel)Add(kind);
        foreach (var (key, value) in settings) node.SetDefault(key, value);
        return node;
    }
    internal void Link(NodeBaseViewModel source, NodeBaseViewModel target, string output = "exec_out", string input = "exec_in")
    {
        var from = source.OutputPins.Single(p => p.Name == output);
        var to = target.InputPins.Single(p => p.Name == input);
        Assert.IsTrue(Canvas.CanConnect(from, to, out var error), error);
        Canvas.CreateConnection(from, to);
        Canvas.UpdatePinConnectionStates();
    }
    internal PrintLogNodeViewModel Print(NodeBaseViewModel parent, string label, string output = "exec_out")
    {
        var print = (PrintLogNodeViewModel)Add(NodeKind.PrintLog);
        print.Message = label;
        Link(parent, print, output);
        return print;
    }
    internal GraphExecutionPlan Reload(bool validate = true)
    {
        var json = JsonSerializer.Serialize(GraphModelCopyMapper.Copy(Canvas.ExportGraphModel("回归")));
        var editor = new GraphEditorService();
        editor.LoadFromModel(JsonSerializer.Deserialize<GraphFileModel>(json)!);
        Assert.AreEqual(Canvas.Connections.Count, editor.Connections.Count);
        Assert.AreEqual(Canvas.Nodes.Count, editor.Nodes.Count);
        var plan = editor.BuildExecutionPlan();
        if (validate)
        {
            var validation = new GraphValidator().Validate(plan);
            Assert.IsFalse(validation.HasErrors, string.Join("；", validation.Issues.Select(i => i.Message)));
        }
        return plan;
    }
    internal object Sample(NumberNodeViewModel node) =>
        GraphRuntimeExecutor.PreviewNumbers(Reload(), node.Id, 1, default)[0];
    internal IReadOnlyDictionary<string, object> Sample(ValueToolNodeViewModel node) =>
        GraphRuntimeExecutor.PreviewTool(Reload(), node.Id, default);
    internal ExecutionStep[] Run(string expected, GraphExecutionPlan? plan = null)
    {
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor { Journal = journal };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var result = runtime.Execute(plan ?? Reload(), ".", new(new Dictionary<string, GraphExecutionPlan>(),
            new Dictionary<string, RuntimeCustomEventTarget>()), limit.Token, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        var rows = journal.Snapshot();
        Assert.IsTrue(rows.All(r => r.State == StepState.Completed), string.Join("；", rows.Select(r => r.Message)));
        Assert.AreEqual(expected, string.Join("|", rows.Where(r => r.Message.StartsWith("已输出：")).Select(r => r.Message[4..])));
        return rows;
    }
}
