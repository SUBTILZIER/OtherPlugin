using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private GraphListItemViewModel? _detailsGraph;
    internal bool HasAuxiliaryDetails => _detailsGraph is { Kind: GraphAssetKind.EventGraph, EntryRole: GraphEntryRole.AuxiliaryEvent };
    private bool HasGraphNameDraft => _detailsGraph is { IsEditing: false } graph && GraphNameEditor.Text != graph.Name;

    internal void ClearGraphDetails()
    {
        if (_detailsGraph is null) return;
        _detailsGraph = null;
        GraphDetails.Visibility = Visibility.Collapsed;
        GraphDetails.DataContext = EventLinks.ItemsSource = null;
    }

    internal void ShowGraphDetails(GraphListItemViewModel item, bool output = false)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is not { } ctx ||
            ctx.ActiveAssetController?.ActiveItem != item || !FinishPendingInput()) return;
        ctx.ApplyInspectorChanges();
        bool function = item.Kind == GraphAssetKind.Function;
        // Keep the real signature node as the target. All pin changes, defaults,
        // wire repairs and history then share the canvas inspector's implementation.
        NodeBaseViewModel? target = !function ? null : output
            ? Session.Nodes.OfType<FunctionReturnNodeViewModel>().FirstOrDefault()
            : Session.Nodes.OfType<FunctionEntryNodeViewModel>().FirstOrDefault();
        ctx.SelectNode(target);
        _detailsGraph = item;
        GraphDetails.DataContext = item;
        GraphDetails.Visibility = Visibility.Visible;
        GraphDetailsTitle.Text = function ? "函数详情" : "事件图详情";
        GraphNameLabel.Text = function ? "函数名称" : "图表名称";
        EventNavigation.Visibility = function ? Visibility.Collapsed : Visibility.Visible;
        SignatureSwitch.Visibility = function ? Visibility.Visible : Visibility.Collapsed;
        RefreshGraphDetails(target);
        if (!InspectorOpen) SetPanel(false, true);
        InspectorScrollViewer.ScrollToTop();
    }

    private void RefreshGraphDetails(NodeBaseViewModel? node)
    {
        if (_detailsGraph is not { } item || Session is null) return;
        if (SurfaceContext?.ActiveAssetController?.ActiveItem != item || HasFrameSelection ||
            (item.Kind == GraphAssetKind.Function ? node is not (FunctionEntryNodeViewModel or FunctionReturnNodeViewModel) : node != null))
        {
            ClearGraphDetails();
            return;
        }
        if (item.Kind == GraphAssetKind.Function)
        {
            var input = Session.Nodes.OfType<FunctionEntryNodeViewModel>().FirstOrDefault();
            var output = Session.Nodes.OfType<FunctionReturnNodeViewModel>().FirstOrDefault();
            GraphDetailsSummary.Text = $"输入 {input?.Parameters.Count ?? 0}   ·   输出 {output?.Parameters.Count ?? 0}";
            ShowInputs.IsEnabled = input != null;
            ShowOutputs.IsEnabled = output != null;
            ShowInputs.SetResourceReference(BackgroundProperty, node == input ? "EditorListSelectedBrush" : "EditorFieldCardBrush");
            ShowOutputs.SetResourceReference(BackgroundProperty, node == output ? "EditorListSelectedBrush" : "EditorFieldCardBrush");
            NodeBasicsSection.Visibility = NodeActions.Visibility = NodeHelpPanel.Visibility = Visibility.Collapsed;
            ScriptPropertiesSummaryHost.Visibility = Visibility.Collapsed;
        }
        else
        {
            GraphDetailsSummary.Text = HasAuxiliaryDetails ? "辅助事件图" : "主事件图";
            RevealStart.Visibility = HasAuxiliaryDetails ? Visibility.Collapsed : Visibility.Visible;
            EventHint.Visibility = AuxiliaryLabel.Visibility = HasAuxiliaryDetails ? Visibility.Visible : Visibility.Collapsed;
            EventLinks.ItemsSource = Session.Nodes.OfType<CustomEventNodeViewModel>().ToList();
            if (HasAuxiliaryDetails) ScriptPropertiesSummaryHost.Visibility = NodeBasicsSection.Visibility = Visibility.Collapsed;
        }
    }

    private void CommitGraphName()
    {
        if (!HasGraphNameDraft || IsExecutionFrozen || _detailsGraph is not { } item ||
            SurfaceContext?.ActiveAssetController is not { } controller || controller.ActiveItem != item) return;
        var name = GraphNameEditor.Text.Trim();
        GraphNameEditor.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, item.Name);
        if (name.Length > 0 && name != item.Name) controller.RenameItem(item, name);
    }

    private void GraphNameEditor_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitGraphName();

    private void GraphNameEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (_detailsGraph is not { } item || e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Enter) CommitGraphName();
        else GraphNameEditor.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, item.Name);
        GraphNameEditor.SelectAll();
        e.Handled = true;
    }

    private void ShowSignature_Click(object sender, RoutedEventArgs e)
    {
        if (_detailsGraph is { } item) ShowGraphDetails(item, sender == ShowOutputs);
    }

    private void RevealStart_Click(object sender, RoutedEventArgs e)
    {
        if (Session?.Nodes.OfType<StartNodeViewModel>().FirstOrDefault() is { } start) RevealNode(start);
    }

    private void RevealEvent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CustomEventNodeViewModel node } && Session?.Nodes.Contains(node) == true)
            RevealNode(node);
    }

    private void CreateEvent_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || SurfaceContext is not { } ctx || _detailsGraph?.Kind != GraphAssetKind.EventGraph ||
            ctx.ActiveAssetController?.ActiveItem != _detailsGraph || !FinishPendingInput()) return;
        ctx.NodePaletteController.AddFromHelp(NodeKind.CustomEvent, new System.Windows.Point(
            GraphViewport.ActualWidth / 2, GraphViewport.ActualHeight / 2));
    }
}
