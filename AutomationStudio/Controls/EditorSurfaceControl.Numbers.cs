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
        }
        ResetSample();
    }

    private void NumberChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NumberNodeViewModel.ValidationError) or nameof(NodeBaseViewModel.ExecutionHint)) ResetSample();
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
        if (_number is not { } n || Session is null) return;
        var (random, requiresRun) = NumericSourceBuilder.PreviewSources(Session.EditorService,n);
        SampleOne.Content = n.Spec.Randomized ? "抽取一次" : "测试计算";
        SampleOne.Visibility = requiresRun == null ? Visibility.Visible : Visibility.Collapsed;
        SampleMany.Visibility = requiresRun == null && random ? Visibility.Visible : Visibility.Collapsed;
        SamplingHint.Text = requiresRun != null
            ? $"输入来自「{requiresRun}」，请试跑后查看实际取值。"
            : random ? "参数不变时，同一轮判断和执行共用一次抽样。要独立抽取请用不同节点；跨轮复用请写入变量。"
            : "只计算当前节点及其上游数据，不执行脚本。";
        const string prefix = "最近实际取值：";
        if (n.ExecutionHint?.StartsWith(prefix, StringComparison.Ordinal) == true)
        {
            SampleCaption.Text = "上次运行";
            SampleValue.Text = n.ExecutionHint[prefix.Length..];
            SampleValue.ToolTip = SampleValue.Text;
            SampleResult.Visibility = Visibility.Visible;
        }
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
            SampleValue.Text = latest is double number ? NumberText.Float(number, "G8") : RuntimeContext.FormatValue(latest);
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
            sender is FrameworkElement { DataContext: PinViewModel { Owner: FlowNodeViewModel flow, ShowsLiteral: true } entry } host)
        {
            e.Handled = true;
            SurfaceContext.SelectNode(flow);
            if (entry.Kind == PinKind.Boolean)
                SurfaceContext.InspectorController.ApplyExternal(flow,
                    () => flow.SetDefault(entry.Name, (!bool.TryParse(flow.Default(entry.Name), out var b) || !b).ToString()));
            else ShowQuickEdit(flow, host, flow.Default(entry.Name), entry.Name);
            return;
        }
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

    private string? CommitQuickArgument(NumberNodeViewModel number, string argument)
    {
        var definition = number.Spec.Arguments.FirstOrDefault(a => a.Name == argument);
        if (SurfaceContext is null || definition == null || number.Connected(argument)) return NotEditable;
        if (!NumericUpDown.TryParseFinite(QuickValueBox.Text, out double value)) return "请输入有效数字。";
        if (definition.Check(value) is { } error) return error;
        return SurfaceContext.InspectorController.ApplyExternal(number, () => number.TrySetDefault(argument, value))
            ? null : NotEditable;
    }
}
