using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private bool _syncVariable;
    private sealed record TypeChoice(PinKind Kind, string Label);
    private sealed class VariableRow(VariableBinding binding) : ObservableObject
    {
        private bool _selected;
        public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
        public VariableBinding Binding { get; private set; } = binding;

        public void Update(VariableBinding value)
        {
            if (value == Binding) return;
            Binding = value;
            OnPropertyChanged(string.Empty);
        }

        public string Name => Binding.Name;
        public System.Windows.Media.Brush Color => PinBrushes.ForKind(Binding.Type);
        public string Summary => $"{Binding.ScopeLabel} · {VariableBinding.TypeLabel(Binding.Type)}";
        public string Marker => ArrayKinds.IsArray(Binding.Type) ? "[]" : "●";
        public string Hint => $"{Name}  ·  {Summary}\n{(Binding.Literal.Length > 85 ? Binding.Literal[..85] + "…" : Binding.Literal)}\n单击查看详情 · 双击重命名 · 拖动读取 GET · Alt 拖动设置 SET · Esc 取消";
    }

    private void InitializeVariables()
    {
        VariableTypeBox.ItemsSource = Enum.GetValues<PinKind>().Where(t => t != PinKind.Execution)
            .Select(t => new TypeChoice(t, VariableBinding.TypeLabel(t))).ToList();
        ElementTypeBox.ItemsSource = ArrayKinds.Typed.Select(t =>
            new TypeChoice(t, VariableBinding.TypeLabel(ArrayKinds.Element(t)))).ToList();
        Loaded += (_, _) => RefreshVariables();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelVariableDrag(); };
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

    private void RefreshVariableEntry()
    {
        bool hasGraph = SurfaceContext?.ActiveAssetController?.ActiveItem != null;
        string empty = Session?.ContentAsset.Kind == ContentAssetKind.FunctionLibrary
            ? "请先新建函数，再添加局部变量。" : "请先打开事件图或函数，再添加变量。";
        NewVariableButton.IsEnabled = hasGraph;
        VariableList.IsEnabled = hasGraph;
        NewVariableButton.ToolTip = hasGraph ? "新建变量 · 选择类型、作用域和初始值" : empty;
        VariablesHint.Text = hasGraph ? "单击编辑变量，拖动读取，Alt 拖动设置。" : empty;
        VariablesHint.Visibility = hasGraph && VariableList.Items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshVariables()
    {
        RefreshColors();
        if (_displayed is IterationNodeViewModel) ResetLoopPreview();
        if (Session is null) return;
        RefreshVariableSelection();
        // Structural edits can arrive while the parameter editor owns focus; the
        // main window intentionally skips reloading its controls in that case.
        if (_detailsGraph?.Kind == GraphAssetKind.Function)
            RefreshGraphDetails(Session.Nodes.FirstOrDefault(n => n.IsSelected));
        if (!IsLoaded || !GraphSidebar.IsVisible) return;
        var values = AvailableVariables().ToArray();
        CancelVariableDrag();
        // A pending edit can commit in PreviewMouseDown on another row.
        // Keep its hit target alive until the click/drag completes.
        if (VariableList.ItemsSource is List<VariableRow> rows && rows.Count == values.Length)
        {
            for (int i = 0; i < rows.Count; ++i) rows[i].Update(values[i]);
        }
        else VariableList.ItemsSource = values.Select(v => new VariableRow(v)).ToList();
        HighlightVariable();
        RefreshVariableEntry();
    }

    private void DisplayVariable(NodeBaseViewModel? node)
    {
        VariableColor.Pin = null;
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
            bool external = binding.Scope == VariableScope.Script && !IsMain;
            DefinitionAction.IsEnabled = !external || Session?.GraphListItems.Any(g => g.EntryRole == GraphEntryRole.MainEvent) == true;
            DefinitionAction.Content = external ? "前往主事件图" : defined ? "编辑定义" : "定义为变量";
            DefinitionAction.ToolTip = external ? "在主事件图中编辑共享变量。" : "在变量详情中管理名称和初始值";
            VariableTip.Text = defined ? "变量在左侧列表独立保存。修改初始值不会替换「设置变量」的写入值。"
                : "当前是节点内引用。同名同作用域共享运行值。定义后可独立保存和管理。";
            VariableScopeBox.SelectedIndex = (int)binding.Scope;
            VariableTypeBox.ItemsSource = Enum.GetValues<PinKind>()
                .Where(t => t != PinKind.Execution && (!variable.IsStep || t is PinKind.Integer or PinKind.Float || t == binding.Type))
                .Select(t => new TypeChoice(t, VariableBinding.TypeLabel(t))).ToList();
            VariableTypeBox.SelectedItem = VariableTypeBox.Items.OfType<TypeChoice>().First(t => t.Kind == binding.Type);
            VariableTypeBox.IsEnabled = !defined && variable.CanChangeType;
            VariableTypeBox.ToolTip = defined ? "已定义的变量请通过「编辑定义」管理。" :
                variable.CanChangeType ? null : "先断开数据线再切换类型";
            bool linked = variable.FindPin("input")?.HasConnection == true;
            bool assignment = variable.NodeKind == NodeKind.SetVariable;
            VariableLiteralLabel.Text = assignment ? "写入值" : defined ? "初始值 · 来自变量定义" : "未赋值时的默认值";
            VariableLiteral.IsEnabled = !linked;
            VariableLiteral.IsReadOnly = !assignment && defined;
            VariableLiteral.AcceptsReturn = ArrayKinds.IsArray(binding.Type) || binding.Type == PinKind.String;
            string literal = !assignment && defined ? definition!.Literal : binding.Literal;
            VariableLiteral.Text = linked ? "来自连线" : binding.Type == PinKind.Float &&
                double.TryParse(literal, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)
                ? NumberText.Float(d) : literal;
            EditVariableArray.Visibility = ArrayKinds.IsArray(binding.Type) && !linked ? Visibility.Visible : Visibility.Collapsed;
            EditVariableArray.IsEnabled = variable.IsWrite || !defined || DefinitionAction.IsEnabled;
            EditVariableArray.Content = !variable.IsWrite && defined ? external ? "前往主事件图" : "编辑数组初始值" : "编辑数组元素…";
            if (binding.Type == PinKind.Color)
                VariableColor.Pin = variable.FindPin(variable.IsWrite ? "input" : "value");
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
        if (VariableName.IsReadOnly && (variable.NodeKind != NodeKind.SetVariable || typeChanged ||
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

    private void AddVariable(VariableBinding binding, bool write, Point center, bool fromDrag = false, NodeKind? operation = null)
    {
        if (!CanEditVariables || SurfaceContext is not { } ctx || Session is null) return;
        var node = new VariableNodeViewModel(Session.NodeFactory.CreateNodeId(),
            operation ?? (write ? NodeKind.SetVariable : NodeKind.GetVariable), binding);
        node.CenterAt(center);
        // Only clicks lack a user-chosen point. Never nudge a drag after previewing it.
        if (!fromDrag) ctx.NodePaletteController.PlaceAutomatically(node);
        ctx.CommandService.Execute("添加变量节点", () => Session.EditorService.AddNode(node));
        ctx.SelectNode(node);
        // Opening the inspector can resize and refit the canvas under the pointer.
        if (!fromDrag && !InspectorOpen) SetPanel(false, true);
    }
}
