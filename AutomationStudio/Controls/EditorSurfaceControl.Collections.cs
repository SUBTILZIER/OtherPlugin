using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private bool _syncCollection;

    private IEnumerable<VariableBinding> OtherVariables(bool definitionsOnly = false)
    {
        if (Session is null) yield break;
        foreach (var graph in Session.GraphListItems.Concat(Session.FunctionListItems))
        {
            if (graph.Id == SurfaceContext?.ActiveAssetController?.ActiveItem?.Id) continue;
            foreach (var value in graph.Graph.Variables ?? [])
                if (value.Scope == VariableScope.Script) yield return value;
            if (definitionsOnly) continue;
            foreach (var node in graph.Graph.Nodes)
                if (node.Variable is { Scope: VariableScope.Script } binding) yield return binding;
        }
    }

    private VariableBinding? DefinitionFor(VariableBinding binding)
    {
        if (Session is null) return null;
        var declaration = VariableDefinitions.Find(Session.EditorService.Variables, binding) ??
            VariableDefinitions.Find(OtherVariables(true), binding);
        return declaration?.Type == binding.Type ? declaration : null;
    }

    private GraphExecutionPlan PreviewPlan()
    {
        var plan = Session!.EditorService.BuildExecutionPlan();
        if (IsMain) return plan;
        var shared = OtherVariables(true).ToArray();
        return shared.Length == 0 ? plan : plan with { Variables = [.. plan.Variables, .. shared] };
    }

    private bool IsMain => Session?.EditorService is
    {
        CurrentAssetKind: GraphAssetKind.EventGraph,
        CurrentEntryRole: not GraphEntryRole.AuxiliaryEvent
    };

    private bool CanEditVariables => !IsExecutionFrozen && Session is not null &&
        SurfaceContext?.ActiveAssetController?.ActiveItem is not null;

    private void NewDefinition_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditVariables) return;
        PinKind kind = sender is FrameworkElement { Tag: string tag } && Enum.TryParse(tag, out PinKind type)
            ? type : PinKind.String;
        string prefix = ArrayKinds.IsTyped(kind) ? "数组" : kind == PinKind.String ? "变量" : VariableBinding.TypeLabel(kind);
        var used = Variables().Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int i = 1;
        while (used.Contains(prefix + i)) i++;
        EditDefinition(new(prefix + i, Type: kind, Literal: VariableBinding.Default(kind)), false);
    }

    private void EditDefinition(VariableBinding source, bool existing)
    {
        if (!CanEditVariables || Session is null || SurfaceContext is not { } ctx) return;
        ctx.ApplyInspectorChanges();
        var graph = Session.EditorService;
        var active = ctx.ActiveAssetController?.ActiveItem;
        var previous = existing ? VariableDefinitions.Find(graph.Variables, source) : null;
        if (previous is null && source.Scope == VariableScope.Script && !IsMain)
        {
            ctx.ShowStatus("请在主事件图中编辑脚本变量的定义。");
            return;
        }
        var outside = OtherVariables().ToArray();
        var window = new VariableEditorWindow(previous ?? source, previous is null ? "新建变量" : "编辑变量",
            candidate => VariableDefinitions.Check(graph, previous, candidate, outside), allowScript: IsMain,
            lockType: existing && (VariableDefinitions.References(graph, source).Any() ||
                outside.Any(d => VariableDefinitions.Same(source, d))), creating: previous is null)
        {
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
        if (window.Result is not { } result || !CanEditVariables || ctx != SurfaceContext ||
            active != ctx.ActiveAssetController?.ActiveItem) return;
        string operation = previous is null ? "新建变量" : "修改变量";
        try
        {
            ctx.CommandService.Execute(operation, () => VariableDefinitions.Save(graph, previous, result, OtherVariables().ToArray()));
            RefreshVariables();
            if (_displayed is VariableNodeViewModel { IsSelected: true } variable) ctx.LoadInspector(variable);
            ctx.ShowStatus($"{operation}「{result.Name}」 · {VariableBinding.TypeLabel(result.Type)}。点左侧的读、写或更多操作。");
        }
        catch (FormatException ex) { ctx.ShowStatus(ex.Message); }
    }

    internal void PromotePin(PinViewModel pin, System.Windows.Point graphPoint)
    {
        if (!CanEditVariables || SurfaceContext is not { } ctx || !pin.IsData ||
            pin.IsInput && pin.HasConnection) return;
        var graph = ctx.Session.EditorService;
        string stem = string.IsNullOrWhiteSpace(pin.DisplayName) ? "变量" : pin.DisplayName;
        var names = Variables().Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name = stem;
        for (int i = 1; names.Contains(name); i++) name = stem + i;
        var initial = new VariableBinding(name, Type: ArrayKinds.Hint(pin), Literal: VariableDefinitions.DefaultFor(pin));
        var outside = OtherVariables().ToArray();
        var window = new VariableEditorWindow(initial, "提升为变量 · " + pin.Owner.Title,
            candidate => VariableDefinitions.Check(graph, null, candidate, outside), allowScript: IsMain, lockType: true, creating: true)
        {
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
        if (!CanEditVariables || ctx != SurfaceContext || window.Result is not { } binding) return;
        VariableNodeViewModel? created = null;
        try
        {
            ctx.CommandService.Execute("提升为变量", () => created = VariableDefinitions.Promote(graph, ctx.Session.NodeFactory,
                pin, binding, graphPoint.X, graphPoint.Y, OtherVariables().ToArray()));
        }
        catch (FormatException error) { ctx.ShowStatus(error.Message); return; }
        if (created is null) return;
        ctx.SelectNode(created);
        if (!SidebarOpen) SetPanel(true, true);
        ctx.FitGraphToView();
        ctx.ShowStatus(created.IsWrite && !created.FindPin("exec_in")!.HasConnection
            ? $"已连接「{binding.Name}」的值。请将「设置变量」接入执行线。"
            : $"已创建变量「{binding.Name}」并连接。");
    }

    private void DefinitionAction_Click(object sender, RoutedEventArgs e)
    {
        if (_displayed is VariableNodeViewModel variable)
            EditDefinition(DefinitionFor(variable.Binding) ?? variable.Binding, true);
    }

    private ContextMenu NewMenu(FrameworkElement target) => new()
    {
        PlacementTarget = target,
        Placement = PlacementMode.Bottom,
        MinWidth = 198,
        Style = (Style)FindResource("DarkContextMenuStyle")
    };

    private static MenuItem Option(ContextMenu menu, string title, Action action, bool enabled = true, string? help = null)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled, ToolTip = help };
        if (help is not null) ToolTipService.SetShowOnDisabled(item, true);
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    private void VariablePicker_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditVariables || sender is not FrameworkElement button ||
            _displayed is not VariableNodeViewModel current || SurfaceContext is not { } ctx) return;
        var menu = NewMenu(button);
        foreach (var b in AvailableVariables())
        {
            bool compatible = current.CanChangeType || b.Type == current.Binding.Type;
            var option = Option(menu, $"{b.Name}    ·    {b.ScopeLabel} / {VariableBinding.TypeLabel(b.Type)}", () =>
            {
                if (!CanEditVariables || ctx != SurfaceContext || _displayed != current ||
                    (current.Binding.Type != b.Type && !current.CanChangeType)) return;
                var next = current.IsWrite && current.Binding.Type == b.Type ? b with { Literal = current.Binding.Literal } : b;
                ctx.CommandService.Execute("切换变量引用", () =>
                {
                    current.Binding = next;
                    ctx.Session.EditorService.NotifyMetadataChanged();
                });
                ctx.LoadInspector(current);
            }, compatible, compatible ? null : "类型不同，请先断开数据线。");
            option.IsChecked = VariableDefinitions.Same(current.Binding, b) && current.Binding.Type == b.Type;
        }
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }

    private void VariableMenu_Click(object sender, RoutedEventArgs e)
    {
        if (CanEditVariables && sender is FrameworkElement { DataContext: VariableRow row } button)
            VariableMenu(button, row.Binding).IsOpen = true;
    }

    internal ContextMenu VariableMenu(FrameworkElement button, VariableBinding binding)
    {
        var menu = NewMenu(button);
        if (Session is null || SurfaceContext is not { } ctx) return menu;
        var graph = Session.EditorService;
        var definition = DefinitionFor(binding);
        var current = definition ?? binding;
        bool canManage = current.Scope != VariableScope.Script || IsMain;
        Option(menu, definition is null ? "将此引用定义为变量…" : "编辑变量与初始值…",
            () => EditDefinition(current, true), canManage, canManage ? null : "请在主事件图编辑脚本变量。");
        var references = VariableDefinitions.References(graph, current).ToArray();
        if (ArrayKinds.IsTyped(current.Type))
        {
            menu.Items.Add(new Separator());
            foreach (var (key, label) in new[]
            {
                ("each", "遍历并打印"), ("range", "按范围取值并打印"), ("get","按索引取值"),
                ("add","添加元素并写回"), ("set","替换元素并写回"), ("remove","移除元素并写回")
            })
            {
                Option(menu, label, () =>
                {
                    if (!CanEditVariables || SurfaceContext != ctx) return;
                    NodeBaseViewModel? primary = null;
                    ctx.CommandService.Execute(label, () => graph.RunBatchedEdit(() =>
                        primary = ArrayBlueprints.FromVariable(graph, ctx.Session.NodeFactory, current, key)));
                    if (primary is not null) RevealExpansion(primary, key == "get");
                }).Tag = key;
            }
        }
        if (references.Length > 0)
        {
            menu.Items.Add(new Separator());
            var links = new MenuItem { Header = $"定位本图引用    ·    {references.Length}" };
            foreach (var n in references)
            {
                var link = new MenuItem { Header = $"{(n.IsWrite ? "写" : "读")}   {n.Title}    ({n.X:0}, {n.Y:0})" };
                link.Click += (_, _) => { if (graph.Nodes.Contains(n)) RevealNode(n); };
                links.Items.Add(link);
            }
            menu.Items.Add(links);
        }
        if (definition is not null && canManage)
        {
            bool used = references.Length != 0 || OtherVariables().Any(b => VariableDefinitions.Same(b, current));
            menu.Items.Add(new Separator());
            Option(menu, "删除变量", () =>
            {
                if (!CanEditVariables || ctx != SurfaceContext) return;
                ctx.CommandService.Execute("删除变量", () => VariableDefinitions.Remove(graph, current, OtherVariables().ToArray()));
                RefreshVariables();
            }, !used, used ? "请先移除引用此变量的读写节点。" : "删除后可用 Ctrl+Z 撤销。").Tag = "delete";
        }
        return menu;
    }

    private void RevealExpansion(NodeBaseViewModel node, bool pure)
    {
        if (SurfaceContext is not { } ctx) return;
        ctx.SelectNode(node);
        if (!InspectorOpen) SetPanel(false, true);
        ctx.FitGraphToView();
        var execution = node as IterationNodeViewModel ??
            (NodeBaseViewModel?)ctx.Session.EditorService.Connections.FirstOrDefault(w =>
                w.SourcePin.Owner == node && w.TargetPin.Owner is VariableNodeViewModel { IsWrite: true })?.TargetPin.Owner;
        bool linked = execution?.FindPin("exec_in")?.HasConnection == true;
        ctx.ShowStatus(pure ? "已连接数组，请设置索引并使用输出。" :
            linked ? "已连接执行入口。可先修改参数，再按 F5 试跑。" : "保留了已有执行线。请把新节点的执行输入接到流程中。");
    }

    private void ConvertLoop_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditVariables || SurfaceContext is not { } ctx || _displayed is not ForLoopNodeViewModel count) return;
        ctx.ApplyInspectorChanges();
        IterationNodeViewModel? result = null;
        ctx.CommandService.Execute("转为范围循环", () =>
            result = ArrayBlueprints.ConvertCount(ctx.Session.EditorService, ctx.Session.NodeFactory, count));
        if (result is null) return;
        ctx.SelectNode(result);
        ctx.FitGraphToView();
        ctx.ShowStatus("已保留原连线，范围为 0 到次数减 1。可用 Ctrl+Z 撤销。");
    }

    private void ExpandLoop_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditVariables || SurfaceContext is not { } ctx || _displayed is not { } node ||
            ArrayBlueprints.Output(node) is not { } output) return;
        bool range = ReferenceEquals(sender, RangeAction);
        IterationNodeViewModel? loop = null;
        ctx.CommandService.Execute(range ? "按范围遍历数组" : "逐项遍历数组", () =>
            loop = ArrayBlueprints.Loop(ctx.Session.EditorService, ctx.Session.NodeFactory, output, range));
        if (loop is not null) RevealExpansion(loop, false);
    }

    private async void LoopSample_Click(object sender, RoutedEventArgs args)
    {
        if (IsExecutionFrozen || _displayed is not IterationNodeViewModel { IsLoop: true } node ||
            SurfaceContext is not { } ctx) return;
        ctx.ApplyInspectorChanges();
        var plan = PreviewPlan();
        LoopSample.IsEnabled = false;
        try
        {
            string summary = await Task.Run(() => GraphRuntimeExecutor.PreviewLoop(plan, node.Id, default));
            if (_displayed == node && !IsExecutionFrozen)
            {
                LoopEstimate.SetResourceReference(ForegroundProperty, "EditorSelectedAccentBrush");
                LoopEstimate.Text = summary;
            }
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException or PureNodeEvaluationException)
        {
            if (_displayed != node) return;
            LoopEstimate.SetResourceReference(ForegroundProperty, "ValidationErrorBrush");
            LoopEstimate.Text = error.Message;
        }
        finally { LoopSample.IsEnabled = true; }
    }

    private void ResetLoopPreview()
    {
        LoopEstimate.SetResourceReference(ForegroundProperty, "EditorMutedTextBrush");
        LoopEstimate.Text = "不运行循环体，可先查看索引。";
    }

    private void ShowCollections(NodeBaseViewModel? node)
    {
        _syncCollection = true;
        try
        {
            var type = ArrayPinInference.Kind(node);
            bool loop = node is IterationNodeViewModel { IsLoop: true } or ForLoopNodeViewModel;
            ConvertLoop.Visibility = node is ForLoopNodeViewModel ? Visibility.Visible : Visibility.Collapsed;
            LoopSampleBar.Visibility = node is IterationNodeViewModel { IsLoop: true } ? Visibility.Visible : Visibility.Collapsed;
            ResetLoopPreview();
            bool output = node is not null && ArrayBlueprints.Output(node) is { } pin &&
                (ArrayKinds.IsTyped(pin.Kind) || ArrayKinds.IsTyped(ArrayKinds.Hint(pin)));
            ArrayFields.Children.Clear();
            KindPanel.Visibility = type.HasValue ? Visibility.Visible : Visibility.Collapsed;
            ArrayActions.Visibility = output ? Visibility.Visible : Visibility.Collapsed;
            CollectionPanel.Visibility = type.HasValue || loop || output ? Visibility.Visible : Visibility.Collapsed;
            IterationHint.Text = "";
            if (node is null) return;
            if (type is { } current)
            {
                ElementTypeBox.SelectedItem = ElementTypeBox.Items.OfType<TypeChoice>().Single(v => v.Kind == current);
                ElementTypeBox.IsEnabled = ArrayPinInference.Editable(node);
                ElementTypeBox.ToolTip = ElementTypeBox.IsEnabled ? "修改数组和元素引脚类型" : "先断开相关数据线，再切换类型。";
                if (node is IterationNodeViewModel { IsEach: true } each)
                    AddArrayField(node, "items", "编辑元素", current, each.Items, text => each.Items = text);
                if (node is ValueToolNodeViewModel t)
                {
                    foreach (var field in t.Fields.Where(f => ArrayKinds.IsTyped(f.Kind)))
                        AddArrayField(node, field.Name, t.NodeKind == NodeKind.ArrayAppend ? "编辑" + field.Label : "编辑元素",
                            field.Kind, t.Default(field.Name), text => t.SetDefault(field.Name, text));
                }
            }
            IterationHint.Visibility = Visibility.Collapsed;
            if (loop || output)
            {
                IterationHint.Visibility = Visibility.Visible;
                IterationHint.Text = loop ? GraphCore.IterationCatalog.Description(node.NodeKind) :
                    "生成可编辑的循环与日志，保留已有执行连线。";
            }
        }
        finally { _syncCollection = false; }
    }

    private void ElementType_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncCollection || !CanEditVariables || _displayed is not { } node ||
            SurfaceContext is not { } ctx || ElementTypeBox.SelectedItem is not TypeChoice choice ||
            ArrayPinInference.Kind(node) == choice.Kind) return;
        if (!ArrayPinInference.Editable(node)) { ShowCollections(node); return; }
        if (ArrayPinInference.HasDefaults(node) &&
            ThemedDialog.Show(Window.GetWindow(this), "切换元素类型会重置当前数组及元素默认值。索引、数量等其他参数会保留。",
                "切换元素类型", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            ShowCollections(node);
            return;
        }
        if (!CanEditVariables || _displayed != node || !ArrayPinInference.Editable(node)) return;
        ctx.CommandService.Execute("切换元素类型", () =>
        {
            ArrayPinInference.Apply(node, choice.Kind);
            ctx.Session.EditorService.NotifyMetadataChanged();
        });
        ctx.LoadInspector(node);
    }

    private void AddArrayField(NodeBaseViewModel node, string key, string label, PinKind kind, string literal, Action<string> update)
    {
        if (node.FindPin(key)?.HasConnection == true) return;
        var button = new Button
        {
            Content = label + "…",
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(10, 4, 10, 4),
            ToolTip = $"逐项编辑{VariableBinding.TypeLabel(kind)}，也可批量粘贴。"
        };
        button.Click += (_, _) =>
        {
            if (SurfaceContext is not { } ctx || !CanEditVariables || _displayed != node) return;
            ctx.ApplyInspectorChanges();
            string current = node switch
            {
                IterationNodeViewModel n => n.Items,
                ValueToolNodeViewModel t => t.Default(key),
                _ => literal
            };
            var result = EditArray(Window.GetWindow(this), kind, current, label);
            if (result is null || !CanEditVariables || _displayed != node || node.FindPin(key)?.HasConnection == true) return;
            ctx.InspectorController.ApplyExternal(node, () => update(result));
        };
        ArrayFields.Children.Add(button);
    }

    internal static string? EditArray(Window? owner, PinKind kind, string literal, string title)
    {
        var draft = new VariableEditorWindow(new("数组", Type: kind, Literal: literal), title, literalOnly: true) { Owner = owner };
        draft.ShowDialog();
        return draft.Result?.Literal;
    }

    private void EditVariableArray_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditVariables || SurfaceContext is not { } ctx || _displayed is not VariableNodeViewModel node) return;
        var binding = node.Binding;
        if (!node.IsWrite && DefinitionFor(binding) is { } definition) { EditDefinition(definition, true); return; }
        var text = EditArray(Window.GetWindow(this), binding.Type, binding.Literal, "编辑数组 · " + binding.Name);
        if (text is null || !CanEditVariables || _displayed != node || node.Binding != binding ||
            node.FindPin("input")?.HasConnection == true) return;
        ctx.InspectorController.ApplyExternal(node, () => node.Binding = binding with { Literal = text });
    }
}
