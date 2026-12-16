using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private NumberNodeViewModel? _number;
    private CancellationTokenSource? _sampleRequest;
    private string? _editArgument;
    private Interaction.NumberSamples? _samples;
    private bool _showFrequency;

    private void ShowNumberTools(NodeBaseViewModel? node)
    {
        if (_number is not null) _number.PropertyChanged -= NumberChanged;
        _number = node as NumberNodeViewModel;
        NumberTools.Visibility = _number is null ? Visibility.Collapsed : Visibility.Visible;
        if (_number is not null)
        {
            _number.PropertyChanged += NumberChanged;
            NumberHint.Text = _number.Spec.Hint;
            bool random = _number.Spec.Randomized;
            SampleOne.Content = random ? "抽取一次" : "测试计算";
            SampleMany.Visibility = random || _number.InputPins.Any(p => p.HasConnection)
                ? Visibility.Visible : Visibility.Collapsed;
            SamplingHint.Text = random
                ? "下游动作每次执行时重新抽取。同一步内的多条引用共用这个值。要跨步骤复用，请先写入变量。"
                : "只计算当前节点及其上游数学表达式，不执行脚本。";
        }
        ResetSample();
        NumericSourceRow.Visibility = Visibility.Collapsed;
        if (Session is null || node is null || NumericSourceBuilder.Suggest(node) is not { } suggestion ||
            NumericSourceBuilder.Source(Session.EditorService, node, suggestion.Pin) is not null) return;
        NumericSourceRow.Visibility = Visibility.Visible;
        NumericSourceButton.Content = "＋ 连接随机整数";
        NumericSourceButton.ToolTip = $"创建 {suggestion.Lower} ～ {suggestion.Upper} 范围的随机节点并连线，保留原默认值。";
    }

    private void NumberChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NumberNodeViewModel.ValidationError)) ResetSample();
    }

    private void ResetSample()
    {
        _sampleRequest?.Cancel();
        _samples = null;
        _showFrequency = false;
        SampleMode.Visibility = FrequencyAxis.Visibility = Visibility.Collapsed;
        SampleSummary.Text = "";
        SamplePlot.Children.Clear();
        SampleResult.Visibility = Visibility.Collapsed;
        string? error = _number?.ValidationError;
        NumberError.Text = error ?? "";
        NumberError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        SampleOne.IsEnabled = SampleMany.IsEnabled = error is null;
    }

    private void LinkedValue_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is null ||
            sender is not FrameworkElement { DataContext: Interaction.InspectorFieldViewModel { SourceKey: { } key } } control ||
            _displayed is not { IsSelected: true } target) return;
        if (control.Tag is "Disconnect")
        {
            var input = target.InputPins.FirstOrDefault(p => p.Name == key);
            if (input is not null) SurfaceContext.PinConnectionController.DisconnectPin(input);
        }
        else if (NumericSourceBuilder.Source(Session.EditorService, target, key) is { } source) RevealNode(source);
        e.Handled = true;
    }

    private void NumericSource_Click(object sender, RoutedEventArgs e) => AddRandomSource(_displayed, NodeKind.RandomInteger);

    private void NumericSourceOptions_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecutionFrozen && _displayed is { IsSelected: true } node)
            BuildSourceOptions(node).IsOpen = true;
    }

    internal ContextMenu BuildSourceOptions(NodeBaseViewModel target)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = NumericSourceOptions,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Style = (Style)FindResource("DarkContextMenuStyle"),
        };
        void Add(NodeKind kind)
        {
            var spec = GraphCore.NumericCatalog.Find(kind)!;
            var option = new MenuItem { Header = spec.Title, ToolTip = spec.Hint, Tag = kind };
            option.Click += (_, _) => AddRandomSource(target, kind);
            menu.Items.Add(option);
        }
        Add(NodeKind.RandomInteger);
        if (NumericSourceBuilder.Suggest(target) is { } input && target.FindPin(input.Pin)?.Kind == PinKind.Float)
            Add(NodeKind.RandomFloat);
        Add(NodeKind.RandomSteppedInteger);
        return menu;
    }

    private void AddRandomSource(NodeBaseViewModel? target, NodeKind kind)
    {
        if (IsExecutionFrozen || SurfaceContext is not { } ctx || Session is not { } session ||
            target is not { IsSelected: true } || _displayed != target ||
            NumericSourceBuilder.Suggest(target) is not { } suggestion) return;
        ctx.ApplyInspectorChanges();
        if (NumericSourceBuilder.Source(session.EditorService, target, suggestion.Pin) is { } source)
        {
            RevealNode(source);
            return;
        }
        NumberNodeViewModel? created = null;
        ctx.CommandService.Execute("连接随机值", () =>
            created = NumericSourceBuilder.Attach(session.EditorService, session.NodeFactory, target, kind));
        if (created is null) return;
        ctx.SelectNode(created);
        ctx.FitGraphToView();
    }

    private async void SampleNumber_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _number is not { } node || Session is null || SurfaceContext is null) return;
        SurfaceContext.ApplyInspectorChanges();
        if (node.ValidationError is not null) { ResetSample(); return; }
        _sampleRequest?.Cancel();
        using var cts = new CancellationTokenSource();
        _sampleRequest = cts;
        int count = sender == SampleMany ? 64 : 1;
        SampleOne.IsEnabled = SampleMany.IsEnabled = false;
        try
        {
            var plan = PreviewPlan();
            bool initial = false;
            var values = await Task.Run(() => GraphRuntimeExecutor.PreviewNumbers(plan, node.Id, count, cts.Token, out initial), cts.Token);
            if (_number != node || cts.IsCancellationRequested) return;
            SamplePlot.Children.Clear();
            var latest = values[^1];
            SampleValue.ToolTip = RuntimeContext.FormatValue(latest);
            SampleValue.Text = latest is double number ? number.ToString("G8") : RuntimeContext.FormatValue(latest);
            SampleSummary.Text = "";
            _samples = count > 1 && values.All(v => v is int or double or bool)
                ? new Interaction.NumberSamples(values) : null;
            SampleCaption.Text = initial ? "变量初始值" : count > 1 ? "末次值" : "预览";
            SampleMode.Visibility = _samples is null ? Visibility.Collapsed : Visibility.Visible;
            DrawSample();
            SampleResult.Visibility = Visibility.Visible;
            NumberError.Visibility = Visibility.Collapsed;
            SampleResult.BringIntoView();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_number != node || cts.IsCancellationRequested) return;
            SampleResult.Visibility = Visibility.Collapsed;
            NumberError.Text = ex.Message;
            NumberError.Visibility = Visibility.Visible;
        }
        finally
        {
            if (ReferenceEquals(_sampleRequest, cts))
            {
                _sampleRequest = null;
                SampleOne.IsEnabled = SampleMany.IsEnabled = _number?.ValidationError is null;
            }
        }
    }

    private void SampleMode_Click(object sender, RoutedEventArgs e)
    {
        if (_samples is null) return;
        _showFrequency = !_showFrequency;
        DrawSample();
        SampleResult.BringIntoView();
    }

    private void DrawSample()
    {
        SamplePlot.Children.Clear();
        FrequencyAxis.Visibility = _showFrequency && _samples is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_samples is null) return;
        SampleMode.Content = _showFrequency ? "查看顺序" : "查看分布";
        SampleLow.Text = _samples.Low;
        SampleHigh.Text = _samples.High;
        SampleSummary.Text = _samples.Summary;
        foreach (var bar in _showFrequency ? _samples.Frequency : _samples.Sequence)
        {
            double gap = _showFrequency ? 2 : .5;
            var item = new Border
            {
                Height = 3 + bar.Fraction * 35, CornerRadius = new CornerRadius(_showFrequency ? 3 : 1),
                Margin = new Thickness(gap, 0, gap, 0), VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = bar.Hint,
            };
            item.SetResourceReference(BackgroundProperty, _showFrequency ? "NodeActionBrush" : "EditorSelectedAccentBrush");
            SamplePlot.Children.Add(item);
        }
    }

    private void PinLiteral_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsExecutionFrozen && SurfaceContext is not null &&
            sender is FrameworkElement { DataContext: PinViewModel { Owner: IterationNodeViewModel range, ShowsLiteral: true } bound } target)
        {
            e.Handled = true;
            SurfaceContext.SelectNode(range);
            ShowQuickEdit(range, target, bound.LiteralText, bound.Name);
            return;
        }
        if (!IsExecutionFrozen && SurfaceContext is not null &&
            sender is FrameworkElement { DataContext: PinViewModel { Owner: ValueToolNodeViewModel tool, ShowsLiteral: true } input } chip)
        {
            e.Handled = true;
            SurfaceContext.SelectNode(tool);
            if (ArrayKinds.IsTyped(input.Kind))
            {
                var changed = EditArray(Window.GetWindow(this), input.Kind, tool.Default(input.Name), "编辑数组元素");
                if (changed is not null && SurfaceContext is not null && !IsExecutionFrozen && !input.HasConnection)
                    SurfaceContext.InspectorController.ApplyExternal(tool, () => tool.SetDefault(input.Name,changed));
            }
            else if (input.Kind == PinKind.Boolean)
                SurfaceContext.InspectorController.ApplyExternal(tool,
                    () => tool.SetDefault(input.Name, (tool.Default(input.Name) != "True").ToString()));
            else ShowQuickEdit(tool, chip, tool.Default(input.Name), input.Name);
            return;
        }
        if (IsExecutionFrozen || SurfaceContext is null ||
            sender is not FrameworkElement { DataContext: PinViewModel { Owner: NumberNodeViewModel node, ShowsLiteral: true } pin } label)
            return;
        e.Handled = true;
        SurfaceContext.SelectNode(node);
        if (pin.Kind == PinKind.Boolean)
        {
            SurfaceContext.InspectorController.ApplyExternal(node,
                () => node.TrySetDefault(pin.Name, node.Default(pin.Name) == 1 ? 0 : 1));
            return;
        }
        ShowQuickEdit(node, label, pin.LiteralText, pin.Name);
    }

    private bool CommitQuickArgument(NumberNodeViewModel number, string argument)
    {
        if (SurfaceContext is null || !NumericUpDown.TryParseFinite(QuickValueBox.Text, out double value)) return false;
        var definition = number.Spec.Arguments.FirstOrDefault(a => a.Name == argument);
        if (definition is null || definition.Check(value) is not null || number.Connected(argument)) return false;
        return SurfaceContext.InspectorController.ApplyExternal(number, () => number.TrySetDefault(argument, value));
    }
}
