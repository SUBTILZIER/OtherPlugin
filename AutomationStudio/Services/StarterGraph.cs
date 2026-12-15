using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

/// <summary>A deterministic first run: no desktop input, external processes or files.</summary>
internal static class StarterGraph
{
    internal static GraphFileModel Create(string name)
    {
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode(20, 160);
        var delay = (DelayNodeViewModel)factory.CreateNode(NodeKind.Delay, 240, 160);
        delay.DelayMs = 800;
        var branch = (IfNodeViewModel)factory.CreateNode(NodeKind.If, 560, 160);
        branch.ConditionValue = true;
        var yes = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 900, 60);
        var no = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 900, 260);
        yes.Message = "条件成立，任务已完成";
        no.Message = "条件不成立，稍后再试";

        graph.RunBatchedEdit(() =>
        {
            foreach (var node in new NodeBaseViewModel[] { start, delay, branch, yes, no })
                graph.AddNode(node);
            graph.CreateConnection(start.FindPin("exec_out")!, delay.FindPin("exec_in")!);
            graph.CreateConnection(delay.FindPin("exec_out")!, branch.FindPin("exec_in")!);
            graph.CreateConnection(branch.FindPin("exec_true")!, yes.FindPin("exec_in")!);
            graph.CreateConnection(branch.FindPin("exec_false")!, no.FindPin("exec_in")!);
        });
        return graph.ExportGraphModel(name);
    }
}
