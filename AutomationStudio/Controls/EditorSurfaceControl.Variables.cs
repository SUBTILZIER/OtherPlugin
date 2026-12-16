using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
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
        public System.Windows.Media.Brush Color => PinBrushes.ForKind(Binding.Type);
        public string Summary => $"{Binding.ScopeLabel} · {VariableBinding.TypeLabel(Binding.Type)}";
        public string Marker => ArrayKinds.IsArray(Binding.Type) ? "[]" : "●";
        public string Hint => $"{Name}  ·  {Summary}\n{(Binding.Literal.Length > 85 ? Binding.Literal[..85] + "…" : Binding.Literal)}\n双击编辑 · 拖动读取 · Ctrl 拖动写入";
    }

    private void InitializeVariables()
    {
        VariableTypeBox.ItemsSource = Enum.GetValues<PinKind>().Where(t => t != PinKind.Execution)
            .Select(t => new TypeChoice(t, VariableBinding.TypeLabel(t))).ToList();
        ElementTypeBox.ItemsSource = ArrayKinds.Typed.Select(t =>
            new TypeChoice(t, VariableBinding.TypeLabel(ArrayKinds.Element(t)))).ToList();
        Loaded += (_, _) => RefreshVariables();
        GraphSidebar.IsVisibleChanged += (_, _) => RefreshVariables();
    }

    private IEnumerable<VariableBinding> Variables()
    {
        if (Session is null) yield break;
        foreach (var v in Session.EditorService.Variables) yield return v;
        foreach (var v in OtherVariables(true)) yield return v;
        foreach (var node in Session.Nodes.OfType<VariableNodeViewModel>().OrderByDescending(n => n.IsWrite))
            yield return node.Binding;
        foreach (var v in OtherVariables()) yield return v;
    }

    internal IEnumerable<VariableBinding> AvailableVariables() => Variables().Where(v => v.Name.Length > 0)
        .DistinctBy(v => (v.Scope, v.Type, v.Name.ToUpperInvariant()));

    private void RefreshVariables()
    {
        if (_displayed is IterationNodeViewModel) ResetLoopPreview();
        if (!IsLoaded || Session is null || !GraphSidebar.IsVisible) return;
        var rows = AvailableVariables().Select(v => new VariableRow(v)).ToList();
        VariableList.ItemsSource = rows;
        VariablesHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DisplayVariable(NodeBaseViewModel? node)
    {
        VariableEditor.Visibility = node is VariableNodeViewModel ? Visibility.Visible : Visibility.Collapsed;
        if (node is not VariableNodeViewModel variable) return;
        var binding = variable.Binding;
        var definition = DefinitionFor(binding);
        bool defined = definition is not null;
        _syncVariable = true;
        try
        {
            VariableName.IsReadOnly = defined;
            VariableScopeBox.IsEnabled = !defined;
            VariableName.Text = binding.Name;
            DefinitionAction.Content = defined ? "编辑定义" : "定义为变量";
            DefinitionAction.IsEnabled = binding.Scope != VariableScope.Script || IsMain;
            DefinitionAction.ToolTip = DefinitionAction.IsEnabled ? "在左侧变量表中管理名称和初始值" : "请在主事件图中编辑脚本变量。";
            VariableTip.Text = defined ? "变量在左侧列表独立保存。修改初始值不会替换「设置变量」的写入值。"
                : "当前是节点内引用。同名同作用域共享运行值。定义后可独立保存和管理。";
            VariableScopeBox.SelectedIndex = (int)binding.Scope;
            VariableTypeBox.SelectedItem = VariableTypeBox.Items.OfType<TypeChoice>().First(t => t.Kind == binding.Type);
            VariableTypeBox.IsEnabled = !defined && variable.CanChangeType;
            VariableTypeBox.ToolTip = defined ? "已定义的变量请通过「编辑定义」管理。" :
                variable.CanChangeType ? null : "先断开数据线再切换类型";
            bool linked = variable.FindPin("input")?.HasConnection == true;
            VariableLiteralLabel.Text = variable.IsWrite ? "写入值" : defined ? "初始值 · 来自变量定义" : "未赋值时的默认值";
            VariableLiteral.IsEnabled = !linked;
            VariableLiteral.IsReadOnly = !variable.IsWrite && defined;
            VariableLiteral.AcceptsReturn = ArrayKinds.IsArray(binding.Type) || binding.Type == PinKind.String;
            VariableLiteral.Text = linked ? "来自连线" : !variable.IsWrite && defined ? definition!.Literal : binding.Literal;
            EditVariableArray.Visibility = ArrayKinds.IsArray(binding.Type) && !linked ? Visibility.Visible : Visibility.Collapsed;
            EditVariableArray.IsEnabled = variable.IsWrite || !defined || DefinitionAction.IsEnabled;
            EditVariableArray.Content = !variable.IsWrite && defined ? "编辑数组初始值…" : "编辑数组元素…";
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
            if (VariableLiteral.IsEnabled) RuntimeVariables.Parse(!node.IsWrite ? DefinitionFor(v) ?? v : v);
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
        if (VariableName.IsReadOnly && (!variable.IsWrite || typeChanged ||
            sender == VariableName || sender == VariableScopeBox)) return;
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

    private void VariableRow_Down(object sender, MouseButtonEventArgs e)
    {
        _variableDown = e.GetPosition(this);
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: VariableRow row }) return;
        _variableDown = null;
        e.Handled = true;
        EditDefinition(row.Binding, true);
    }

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
