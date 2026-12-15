using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private bool _syncVariable;
    private Point? _variableDown;
    private sealed record TypeChoice(PinKind Kind, string Label);
    private sealed record VariableRow(VariableBinding Binding)
    {
        public string Name => Binding.Name;
        public string Summary => $"{Binding.ScopeLabel} · {VariableBinding.TypeLabel(Binding.Type)}";
    }

    private void InitializeVariables()
    {
        VariableTypeBox.ItemsSource = Enum.GetValues<PinKind>().Where(t => t != PinKind.Execution)
            .Select(t => new TypeChoice(t, VariableBinding.TypeLabel(t))).ToList();
        Loaded += (_, _) => RefreshVariables();
        GraphSidebar.IsVisibleChanged += (_, _) => RefreshVariables();
    }

    private IEnumerable<VariableBinding> Variables()
    {
        if (Session is null) yield break;
        foreach (var node in Session.Nodes.OfType<VariableNodeViewModel>().OrderByDescending(n => n.IsWrite))
            yield return node.Binding;
        foreach (var graph in Session.GraphListItems.Concat(Session.FunctionListItems))
        {
            if (graph.Id == SurfaceContext?.ActiveAssetController?.ActiveItem?.Id) continue;
            foreach (var node in graph.Graph.Nodes)
                if (node.Variable is { Scope: VariableScope.Script } value) yield return value;
        }
    }

    private void RefreshVariables()
    {
        if (!IsLoaded || Session is null || !GraphSidebar.IsVisible) return;
        var rows = Variables().Where(v => v.Name.Length > 0)
            .DistinctBy(v => (v.Scope, v.Type, v.Name.ToUpperInvariant()))
            .Select(v => new VariableRow(v)).ToList();
        VariableList.ItemsSource = rows;
        VariablesHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DisplayVariable(NodeBaseViewModel? node)
    {
        VariableEditor.Visibility = node is VariableNodeViewModel ? Visibility.Visible : Visibility.Collapsed;
        if (node is not VariableNodeViewModel variable) return;
        var binding = variable.Binding;
        _syncVariable = true;
        try
        {
            VariableName.Text = binding.Name;
            VariableScopeBox.SelectedIndex = (int)binding.Scope;
            VariableTypeBox.SelectedItem = VariableTypeBox.Items.OfType<TypeChoice>().First(t => t.Kind == binding.Type);
            VariableTypeBox.IsEnabled = variable.CanChangeType;
            VariableTypeBox.ToolTip = variable.CanChangeType ? null : "先断开数据线再切换类型";
            VariableLiteralLabel.Text = variable.IsWrite ? "写入值" : "未赋值时的默认值";
            VariableLiteral.IsEnabled = variable.FindPin("input")?.HasConnection != true;
            VariableLiteral.Text = VariableLiteral.IsEnabled ? binding.Literal : "前置输入";
            ValidateVariable(variable);
        }
        finally { _syncVariable = false; }
    }

    private void ValidateVariable(VariableNodeViewModel node)
    {
        var v = node.Binding;
        VariableHelp.Text = v.Scope == VariableScope.Local ? "仅本次图表调用可见。" : "本次脚本运行共享，运行结束后释放。";
        try
        {
            RuntimeVariables.ValidateName(v);
            if (VariableLiteral.IsEnabled) RuntimeVariables.Parse(v);
            if (Variables().Any(x => x.Scope == v.Scope && x.Type != v.Type && string.Equals(x.Name, v.Name, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("同名变量的类型不一致。");
            VariableValidation.Text = "";
        }
        catch (FormatException ex) { VariableValidation.Text = ex.Message; }
    }

    private void Variable_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncVariable || IsExecutionFrozen || !IsLoaded || VariableScopeBox.SelectedIndex < 0 || _displayed is not VariableNodeViewModel variable ||
            SurfaceContext is null || VariableTypeBox.SelectedItem is not TypeChoice choice) return;
        var binding = variable.Binding;
        bool typeChanged = choice.Kind != binding.Type;
        if (typeChanged && !variable.CanChangeType) { DisplayVariable(variable); return; }
        string literal = typeChanged ? VariableBinding.Default(choice.Kind) :
            VariableLiteral.IsEnabled ? VariableLiteral.Text : binding.Literal;
        var next = new VariableBinding(VariableName.Text.Trim(), (VariableScope)VariableScopeBox.SelectedIndex, choice.Kind, literal);
        if (binding == next) return;
        SurfaceContext.InspectorController.ApplyExternal(variable, () => variable.Binding = next, reload: typeChanged);
        ValidateVariable(variable);
        RefreshVariables();
    }

    private void VariableAdd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button || SurfaceContext is null || Session is null || IsExecutionFrozen) return;
        var center = SurfaceContext.ViewportToGraph(new Point(GraphViewport.ActualWidth / 2, GraphViewport.ActualHeight / 2));
        if (button.DataContext is VariableRow row)
            AddVariable(row.Binding, button.Tag as string == "Set", center);
        else
        {
            var used = Variables().Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int id = 1;
            while (used.Contains($"变量{id}")) id++;
            AddVariable(new($"变量{id}"), true, center);
            VariableName.Focus();
            VariableName.SelectAll();
        }
    }

    private void AddVariable(VariableBinding binding, bool write, Point point)
    {
        if (IsExecutionFrozen || SurfaceContext is null || Session is null ||
            SurfaceContext.ActiveAssetController?.ActiveItem is null) return;
        var node = new VariableNodeViewModel(Session.NodeFactory.CreateNodeId(),
            write ? NodeKind.SetVariable : NodeKind.GetVariable, binding)
        {
            X = point.X - 125, Y = point.Y - 35,
        };
        while (Session.Nodes.Any(n => Math.Abs(n.X - node.X) < 55 && Math.Abs(n.Y - node.Y) < 40))
        {
            node.X += 24;
            node.Y += 80;
        }
        SurfaceContext.CommandService.Execute("添加变量节点", () => Session.EditorService.AddNode(node));
        SurfaceContext.SelectNode(node);
        if (!InspectorOpen) SetPanel(false, true);
        RefreshVariables();
    }

    private void VariableRow_Down(object sender, MouseButtonEventArgs e) => _variableDown = e.GetPosition(this);

    private void VariableRow_Move(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _variableDown is not { } down || IsExecutionFrozen ||
            sender is not FrameworkElement { DataContext: VariableRow row } source ||
            (e.GetPosition(this) - down).Length < SystemParameters.MinimumHorizontalDragDistance) return;
        _variableDown = null;
        System.Windows.DragDrop.DoDragDrop(source, row, DragDropEffects.Copy);
    }

    private void Variable_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !IsExecutionFrozen && e.Data.GetDataPresent(typeof(VariableRow)) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Variable_Drop(object sender, DragEventArgs e)
    {
        if (!IsExecutionFrozen && e.Data.GetData(typeof(VariableRow)) is VariableRow row && SurfaceContext is not null)
            AddVariable(row.Binding, e.KeyStates.HasFlag(DragDropKeyStates.ControlKey),
                SurfaceContext.ViewportToGraph(e.GetPosition(GraphViewport)));
        e.Handled = true;
    }
}
