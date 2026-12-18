using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

internal static class FunctionEntryTitle
{
    internal static string For(string name) => $"{name}开始";

    internal static void Apply(GraphFileModel graph, string name)
    {
        graph.Name = name;
        foreach (var entry in graph.Nodes.Where(n => n.NodeTypeKey == "function_entry"))
        {
            entry.Title = For(name);
            foreach (var jump in graph.Nodes.Where(n => n.TargetNodeId == entry.Id))
                jump.TargetNodeTitle = entry.Title;
        }
    }

    internal static void Apply(IEnumerable<NodeBaseViewModel> nodes, string name)
    {
        foreach (var entry in nodes.OfType<FunctionEntryNodeViewModel>())
        {
            entry.Title = For(name);
            foreach (var jump in nodes.OfType<ToDoNodeViewModel>().Where(n => n.TargetNodeId == entry.Id))
            {
                jump.TargetNodeTitle = entry.Title;
                jump.RefreshDescription();
            }
        }
    }
}
