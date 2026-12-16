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

    private void NodeGuide_Opening(object sender, System.Windows.Controls.ToolTipEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NodeBaseViewModel node } card ||
            !ReferenceEquals(sender, e.OriginalSource)) return;
        if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed ||
            SurfaceContext?.PinConnectionController.IsConnecting == true)
        {
            e.Handled = true;
            return;
        }
        // A closed ToolTip is detached from the theme resource tree. Build
        // only on demand, using the current palette, current pins and last run.
        card.ToolTip = new System.Windows.Controls.ToolTip
        {
            Content = NodeGuide.Describe(node), ContentTemplate = (DataTemplate)FindResource("NodeGuideCard"),
            Style = (Style)FindResource(typeof(System.Windows.Controls.ToolTip)),
            Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse,
            MaxWidth = 380, Padding = new Thickness(14,11,14,11), VerticalOffset = 5
        };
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
                NumberNodeViewModel { IsLiteral: true } literal => literal.Spec.Title,
                _ => "",
            };
            string? initial = InlineNodeValue.Read(node);
            bool mixed = selection.Any(n => InlineNodeValue.Read(n) != initial);
            BatchLabel.Text = label + (mixed ? " · 多个值" : "");
            BatchValue.Text = mixed ? "" : initial;
            BatchTools.Visibility = Visibility.Visible;
        }
        NodeHelpPanel.Visibility = node is null ? Visibility.Collapsed : Visibility.Visible;
        if (node is not null)
        {
            string sample = NodeGuide.Sample(node.NodeKind);
            NodeHelpText.Text = NodeGuide.Explain(node.NodeKind) + (sample.Length > 0 ? "\n例如：" + sample : "");
        }
        SelectedNodeGlyph.DataContext = node;
        SelectedNodeGlyph.Visibility = NodeActions.Visibility = node is null ? Visibility.Collapsed : Visibility.Visible;
        DetailsPanelTitleTextBlock.Text = node is null ? "节点属性" :
            $"节点属性   /   {NodePresentationCatalog.Get(node.NodeKind).Category.Split('/')[^1]}";
        DuplicateNodeButton.IsEnabled = selection.Any(n => n.CanDelete);
        var executable = selection.Where(n => n.CanDisable).ToArray();
        var breakable = selection.Where(n => n.CanBreak).ToArray();
        DisableNodeButton.Visibility = executable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool disabled = executable.Length != 0 && executable.All(n => n.Disabled);
        DisableNodeButton.Content = disabled ? "重新启用" : "禁用";
        DisableNodeButton.ToolTip = disabled ? "已禁用 · 点击恢复执行" : "禁用后跳过此节点，不触发它的断点。";
        DisableNodeButton.SetResourceReference(ForegroundProperty, disabled ? "CompileDirtyBorderBrush" : "EditorMutedTextBrush");
        DisableNodeButton.SetResourceReference(BackgroundProperty, disabled ? "CompileDirtyBackgroundBrush" : "StudioTransparentBrush");
        BreakpointButton.Visibility = breakable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool active = breakable.Length > 0 && breakable.All(n => n.Breakpoint);
        BreakpointButton.Content = active ? "移除断点" : "设断点";
        BreakpointButton.ToolTip = active ? "移除断点" : "设置断点 · 仅手动试跑时暂停";
        BreakpointButton.SetResourceReference(ForegroundProperty, active ? "NodeNoticeBrush" : "EditorMutedTextBrush");
        BreakpointButton.SetResourceReference(BackgroundProperty, active ? "StudioNegativeFillBrush" : "StudioTransparentBrush");
        DisplayFrameInfo(node);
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
        if (e.Key == Key.Escape) DisplayFrameInfo(_displayed);
        GraphViewport.Focus();
    }

    private void AnnotationTitle_Commit(object sender, KeyboardFocusChangedEventArgs e) => ChangeAnnotation(false);
    private void RemoveAnnotation_Click(object sender, RoutedEventArgs e) => ChangeAnnotation(true);

    private void ChangeAnnotation(bool remove)
    {
        if (_syncFrame || AnnotationTitle.Tag is not string id) return;
        string text = AnnotationTitle.Text.Trim();
        EditFrame(id,remove ? "移除注释框" : "修改注释", frame =>
            remove ? null : frame with { Text = text.Length == 0 ? "注释" : text });
    }

    private void SelectGroup_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is null ||
            AnnotationTitle.Tag is not string id || Services.GraphFrames.Find(Session.EditorService,id) is not { } frame) return;
        SurfaceContext.PinConnectionController.ClearSelectedConnectionPath();
        Session.EditorService.SelectedFrameId = null;
        foreach (var node in Session.Nodes) node.IsSelected = frame.Includes(node);
        SurfaceContext.LoadInspector(Session.Nodes.FirstOrDefault(n => n.IsSelected));
        GraphViewport.Focus();
    }
}
