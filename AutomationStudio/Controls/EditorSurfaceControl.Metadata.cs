using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private void ExtractFunction_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecutionFrozen) SurfaceContext?.ExtractFunction();
    }

    private void DisplayMetadata(NodeBaseViewModel? node)
    {
        var selection = Session?.Nodes.Where(n => n.IsSelected).ToArray() ?? [];
        BatchTools.Visibility = Visibility.Collapsed;
        if (selection.Length > 1 && node is not null &&
            selection.All(n => n.NodeKind == node.NodeKind && InlineNodeValue.Read(n) is not null))
        {
            string label = node switch
            {
                DelayNodeViewModel => "延迟时间（毫秒）",
                ForLoopNodeViewModel => "循环次数",
                FindImageNodeViewModel => "相似度阈值（%）",
                IfNodeViewModel => "条件（True / False）",
                PrintLogNodeViewModel => "日志内容",
                _ => "",
            };
            string? initial = InlineNodeValue.Read(node);
            bool mixed = selection.Any(n => InlineNodeValue.Read(n) != initial);
            BatchLabel.Text = label + (mixed ? " · 多个值" : "");
            BatchValue.Text = mixed ? "" : initial;
            BatchTools.Visibility = Visibility.Visible;
        }
        NodeActions.Visibility = node is null ? Visibility.Collapsed : Visibility.Visible;
        var executable = selection.Where(n => n.CanDisable).ToArray();
        var breakable = selection.Where(n => n.CanBreak).ToArray();
        DisableNodeButton.Visibility = executable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DisableNodeButton.Content = executable.All(n => n.Disabled) ? "启用" : "禁用";
        BreakpointButton.Visibility = breakable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BreakpointButton.Content = breakable.All(n => n.Breakpoint) ? "移除断点" : "断点";
        AnnotationTools.Visibility = node?.Annotation is null ? Visibility.Collapsed : Visibility.Visible;
        AnnotationTitle.Tag = node?.Annotation?.Id;
        AnnotationTitle.Text = node?.Annotation?.Text ?? "";
        AnnotationCanvas.InvalidateVisual();
    }

    private void BatchValue_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { BatchApply_Click(sender, e); e.Handled = true; }
        if (e.Key == Key.Escape) { DisplayMetadata(_displayed); GraphViewport.Focus(); e.Handled = true; }
    }

    private void BatchApply_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || SurfaceContext is null || Session is null || _displayed is null) return;
        var selection = Session.Nodes.Where(n => n.IsSelected).ToArray();
        if (selection.Length < 2 || selection.Any(n => n.NodeKind != _displayed.NodeKind || InlineNodeValue.Read(n) is null)) return;
        string text = BatchValue.Text;
        // All selected nodes have one shared scalar schema. Validate on a
        // detached node before editing anything live, then record one command.
        var probe = Services.NodeSerializer.FromFileModel(Services.NodeSerializer.ToFileModel(_displayed));
        if (probe is null || InlineNodeValue.Apply(probe, text) is not null)
        {
            BatchLabel.Text = "请检查批量值的类型和范围";
            BatchValue.Focus();
            return;
        }
        SurfaceContext.CommandService.Execute("批量修改属性", () =>
        {
            foreach (var node in selection) InlineNodeValue.Apply(node, text);
        });
        Session.EditorService.NotifyMetadataChanged();
        SurfaceContext.LoadInspector(selection[0]);
        GraphViewport.Focus();
    }

    private void AnnotationTitle_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) AnnotationTitle.Text = _displayed?.Annotation?.Text ?? "";
        GraphViewport.Focus();
    }

    private void AnnotationTitle_Commit(object sender, KeyboardFocusChangedEventArgs e) => ChangeAnnotation(false);
    private void RemoveAnnotation_Click(object sender, RoutedEventArgs e) => ChangeAnnotation(true);

    private void ChangeAnnotation(bool remove)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is null || AnnotationTitle.Tag is not string id) return;
        string text = AnnotationTitle.Text.Trim();
        var members = Session.Nodes.Where(n => n.Annotation?.Id == id).ToList();
        if (members.Count == 0) return;
        var annotation = remove ? null : new GraphAnnotation(id, text.Length == 0 ? "注释" : text);
        if (members.All(n => n.Annotation == annotation)) return;
        SurfaceContext.CommandService.Execute(remove ? "移除注释框" : "修改注释", () =>
        {
            foreach (var n in members) n.Annotation = annotation;
        });
        SurfaceContext.MarkLayoutDirty();
        DisplayMetadata(_displayed);
    }

    private void SelectGroup_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is null || AnnotationTitle.Tag is not string id) return;
        SurfaceContext.PinConnectionController.ClearSelectedConnectionPath();
        foreach (var node in Session.Nodes) node.IsSelected = node.Annotation?.Id == id;
        SurfaceContext.LoadInspector(Session.Nodes.FirstOrDefault(n => n.IsSelected));
        GraphViewport.Focus();
    }
}
