using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

internal static class ImageActionBuilder
{
    // Intentionally cannot replace an existing execution path or turn
    // image-relative coordinates into desktop input.
    internal static bool CanAttach(FindImageNodeViewModel node, GraphEditorService? editor = null) =>
        node.SourceMode == ImageSearchSourceMode.RealtimeScreenshot &&
        node.FindPin("exec_out") is { HasConnection: false } output &&
        (editor is null || !editor.Connections.Any(c => c.SourcePin == output));

    internal static void Attach(GraphEditorService editor, NodeFactory factory, FindImageNodeViewModel find)
    {
        if (!editor.Nodes.Contains(find) || !CanAttach(find, editor)) return;
        double x = find.X + find.Width + 72;
        double y = find.Y - 58;
        while (editor.Nodes.Any(other => other.X < x + 640 && other.X + other.Width > x - 20 &&
              other.Y < y + 216 && other.Y + other.Height > y - 30)) y += 236;
        var branch = (IfNodeViewModel)factory.CreateNode(NodeKind.If, x, y);
        branch.Title = "找到目标？";
        var click = (MouseClickNodeViewModel)factory.CreateNode(NodeKind.MouseClick, x + branch.Width + 72, y + 60);
        click.OperationMode = PressReleaseMode.Click;
        click.TriggerCount = 1;
        editor.RunBatchedEdit(() =>
        {
            editor.AddNode(branch);
            editor.AddNode(click);
            editor.CreateConnection(find.FindPin("exec_out")!, branch.FindPin("exec_in")!);
            editor.CreateConnection(find.FindPin("result")!, branch.FindPin("condition")!);
            editor.CreateConnection(branch.FindPin("exec_true")!, click.FindPin("exec_in")!);
            editor.CreateConnection(find.FindPin("center")!, click.FindPin("position")!);
            editor.UpdatePinConnectionStates();
        });
    }
}
