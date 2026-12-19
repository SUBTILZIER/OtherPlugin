using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    // Selection belongs to this surface and graph, not to the asset or the undo snapshot.
    private sealed record VariableSelection(GraphListItemViewModel Owner, VariableBinding Binding, int Index, int Count);
    private sealed record VariableUse(GraphListItemViewModel Graph, string NodeId, string Number, bool Write)
    {
        public string Action => Write ? "SET" : "GET";
        public string Location => string.IsNullOrWhiteSpace(Number) ? Graph.Name : $"{Graph.Name}   ·   {Number}";
    }

    private VariableSelection? _variableSelection;
    private bool _savingVariable;
    internal bool HasVariableSelection => _variableSelection != null;
    private VariableEditorForm? DefinitionForm => DefinitionHost.Content as VariableEditorForm;

    private void HighlightVariable()
    {
        foreach (VariableRow row in VariableList.Items)
            row.Selected = _variableSelection is { } selected && row.Binding.Type == selected.Binding.Type &&
                VariableDefinitions.Same(row.Binding, selected.Binding);
    }

    internal void ClearVariableSelection()
    {
        if (_variableSelection is null) return;
        _variableSelection = null;
        DefinitionHost.Content = DefinitionReferences.ItemsSource = null;
        VariableDetails.Visibility = Visibility.Collapsed;
        HighlightVariable();
    }

    private void VariableRow_KeyDown(object sender, KeyEventArgs e)
    {
        if (!CanEditVariables || sender is not FrameworkElement { DataContext: VariableRow row } ||
            Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Enter or Key.Space or Key.F2)) return;
        e.Handled = true;
        SelectVariable(row.Binding, e.Key == Key.F2);
    }

    private void SelectVariable(VariableBinding source, bool rename = false)
    {
        if (!CanEditVariables || SurfaceContext is not { } ctx || !FinishPendingInput()) return;
        var binding = AvailableVariables().FirstOrDefault(v => v.Type == source.Type && VariableDefinitions.Same(v, source));
        if (binding is null) return;
        if (_variableSelection?.Binding != binding)
        {
            ctx.ApplyInspectorChanges();
            ctx.SelectNode(null);
            ShowDefinition(binding);
        }
        if (!InspectorOpen) SetPanel(false, true);
        InspectorScrollViewer.ScrollToTop();
        if (rename && DefinitionForm is { IsEnabled: true } form)
        {
            form.NameBox.Focus();
            form.NameBox.SelectAll();
        }
    }

    private IEnumerable<VariableUse> FindUses(VariableBinding binding, GraphListItemViewModel owner)
    {
        if (Session is null) yield break;
        foreach (var n in VariableDefinitions.References(Session.EditorService, binding))
            yield return new(owner, n.Id, n.NodeNumber, n.IsWrite);
        if (binding.Scope != VariableScope.Script) yield break;
        foreach (var graph in Session.GraphListItems.Concat(Session.FunctionListItems).Where(g => g.Id != owner.Id))
            foreach (var n in graph.Graph.Nodes)
                if (n.Variable is { } other && VariableDefinitions.Same(other, binding))
                    yield return new(graph, n.Id, n.NodeNumber, n.NodeTypeKey is "variable_write" or "increment" or "decrement");
    }

    private void ShowDefinition(VariableBinding binding)
    {
        if (Session is null || SurfaceContext?.ActiveAssetController?.ActiveItem is not { } owner) return;
        var graph = Session.EditorService;
        var definition = DefinitionFor(binding);
        var value = definition ?? binding;
        var selection = new VariableSelection(owner, value, graph.Variables.IndexOf(value), graph.Variables.Count);
        if (_variableSelection is null) VariableReferencesExpander.IsExpanded = false;
        _variableSelection = selection;
        HighlightVariable();
        VariableDetails.Visibility = Visibility.Visible;
        NodeBasicsSection.Visibility = ScriptPropertiesSummaryHost.Visibility = Visibility.Collapsed;
        InspectorHintTextBlock.Text = "变量详情";
        DefinitionGraph.Text = owner.Name;
        DefinitionGraph.ToolTip = owner.Name;
        VariableDetails.IsEnabled = !IsExecutionFrozen;

        var uses = FindUses(value, owner).ToArray();
        int writes = uses.Count(u => u.Write);
        bool otherGraph = uses.Any(u => u.Graph != owner);
        bool external = value.Scope == VariableScope.Script && !IsMain;
        DefinitionReferences.ItemsSource = uses;
        ReferenceSummary.Text = $"读取 {uses.Length - writes}     写入 {writes}";
        ReferenceHelp.Text = uses.Length == 0 ? "还没有引用。拖入画布读取，按住 Alt 拖动设置。" :
            "点击引用定位节点。修改初始值不会覆盖 SET 的写入值。";
        DefinitionNotice.Text = external ? "这是共享变量。请到主事件图修改定义。" :
            definition is null ? "只有节点引用，尚无独立定义。此处显示引用值。" :
            otherGraph ? "其他图表仍在引用，仅可修改初始值。" :
            uses.Length != 0 ? "已有读写引用。移除引用后可更改类型。" : "";
        DefinitionNotice.Visibility = DefinitionNotice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DefinitionLink.Visibility = external || definition is null ? Visibility.Visible : Visibility.Collapsed;
        DefinitionLink.Content = external ? "前往主事件图" : "定义为变量…";
        DefinitionLink.IsEnabled = !external || Session.GraphListItems.Any(g => g.EntryRole == GraphEntryRole.MainEvent);
        var outside = OtherVariables().ToArray();
        var form = new VariableEditorForm(value, "变量详情",
            definition is null || external ? null : next => VariableDefinitions.Check(graph, definition, next, outside),
            allowScript: IsMain && !otherGraph, lockType: uses.Length > 0, inline: true);
        if (external || definition is null)
        {
            form.EditName.Visibility = Visibility.Collapsed;
            form.IsEnabled = false;
            form.Actions.Visibility = form.Message.Visibility = Visibility.Collapsed;
        }
        else
        {
            form.NameBox.IsReadOnly = otherGraph;
            if (otherGraph) form.EditName.Visibility = Visibility.Collapsed;
            if (otherGraph) form.ScopeBox.ToolTip = DefinitionNotice.Text;
            form.Accepted += _ => { if (ReferenceEquals(selection, _variableSelection)) CommitDefinition(); };
            form.Canceled += () =>
            {
                if (ReferenceEquals(selection, _variableSelection)) ShowDefinition(value);
            };
        }
        DefinitionHost.Content = form;
    }

    // GraphChanged also fires during undo/redo. A rename replaces the declaration in its
    // existing slot. Never map a deleted variable onto its neighbour or a different graph.
    private void RefreshVariableSelection()
    {
        if (_savingVariable || _variableSelection is not { } selected || Session is null) return;
        var graph = Session.EditorService;
        if (SurfaceContext?.ActiveAssetController?.ActiveItem != selected.Owner ||
            HasFrameSelection || Session.Nodes.Any(n => n.IsSelected))
        {
            ClearVariableSelection();
            return;
        }
        var value = selected.Index >= 0 ? VariableDefinitions.Find(graph.Variables, selected.Binding)
            : AvailableVariables().FirstOrDefault(v => VariableDefinitions.Same(v, selected.Binding) && v.Type == selected.Binding.Type);
        if (value is null && SurfaceContext.CommandService.IsRestoring && selected.Index >= 0 &&
            graph.Variables.Count == selected.Count) value = graph.Variables[selected.Index];
        if (value is null) ClearVariableSelection();
        else if (DefinitionForm?.Pending != true || value != selected.Binding) ShowDefinition(value);
    }

    private bool CommitDefinition()
    {
        if (_savingVariable || DefinitionForm is not { IsEnabled: true } form ||
            _variableSelection is not { Index: >= 0 } selected) return true;
        if (!CanEditVariables || SurfaceContext is not { } ctx || ctx.ActiveAssetController?.ActiveItem != selected.Owner ||
            Session is null || form.ValidateDraft() is not { } result) return false;
        if (!form.HasChanges)
        {
            if (form.NameBox.Text != selected.Binding.Name) form.NameBox.Text = selected.Binding.Name;
            return true;
        }
        _savingVariable = true;
        try
        {
            ctx.CommandService.Execute("修改变量", () => VariableDefinitions.Save(Session.EditorService,
                selected.Binding, result, OtherVariables().ToArray()));
            ShowDefinition(result);
            ctx.ShowStatus($"已修改变量「{result.Name}」 · Ctrl+Z 撤销");
            return true;
        }
        catch (FormatException ex)
        {
            ctx.ShowStatus(ex.Message);
            return false;
        }
        finally { _savingVariable = false; }
    }

    private void DefinitionLink_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditVariables || _variableSelection is not { } selected || Session is null) return;
        OpenVariableDefinition(selected.Binding);
    }

    private void OpenVariableDefinition(VariableBinding value)
    {
        if (!CanEditVariables || Session is null || !FinishPendingInput()) return;
        if (value.Scope == VariableScope.Script && !IsMain &&
            (Session.GraphListItems.FirstOrDefault(g => g.EntryRole == GraphEntryRole.MainEvent) is not { } main ||
             SurfaceContext?.NavigateVariableGraph(main) != true)) return;
        if (DefinitionFor(value) is { } definition) SelectVariable(definition);
        else EditDefinition(value, true);
    }

    private void VariableReference_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: VariableUse use } || !CanEditVariables ||
            !FinishPendingInput() || Session is null || SurfaceContext is not { } ctx) return;
        if (ctx.ActiveAssetController?.ActiveItem != use.Graph && !ctx.NavigateVariableGraph(use.Graph)) return;
        if (Session.Nodes.OfType<VariableNodeViewModel>().FirstOrDefault(n => n.Id == use.NodeId) is { } node)
            RevealNode(node);
    }
}
