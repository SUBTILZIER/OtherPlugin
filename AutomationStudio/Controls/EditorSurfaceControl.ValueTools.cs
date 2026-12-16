using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private ValueToolNodeViewModel? _valueTool;
    private bool _syncPattern;
    private CancellationTokenSource? _previewRequest;

    private void ShowValueTools(NodeBaseViewModel? node)
    {
        if (_valueTool is not null) _valueTool.PropertyChanged -= ValueToolChanged;
        _previewRequest?.Cancel();
        _valueTool = node as ValueToolNodeViewModel;
        string? shortcut = node switch
        {
            CommonNodeViewModel { NodeKind: NodeKind.StringConcat, VariadicInputCount: <= TextPattern.MaxArguments }
                => "转为格式化文本",
            PrintLogNodeViewModel log when !log.FindPin("message")!.HasConnection &&
                log.Message.Length <= TextPattern.MaxLength => "＋ 连接格式化文本",
            { NodeKind: NodeKind.FindImage or NodeKind.WaitImage } when Session is not null =>
                FormatActions.CanLog(Session.EditorService, node) ? "＋ 添加格式化日志" : "＋ 格式化结果与坐标",
            _ => null
        };
        FormatActionPanel.Visibility = shortcut is null ? Visibility.Collapsed : Visibility.Visible;
        FormatShortcut.Content = shortcut;
        FormatShortcut.ToolTip = node?.NodeKind switch
        {
            NodeKind.StringConcat => "保留输入值、连线和拼接顺序。转换后可选择「找图示例」。",
            NodeKind.PrintLog => "将日志原文用作模板，断开连线后保留原文。",
            _ => "自动连接结果和中心点。已有执行连线时只创建文本，不改动执行顺序。"
        };

        FormatPanel.Visibility = _valueTool?.IsFormat == true ? Visibility.Visible : Visibility.Collapsed;
        ValueTools.Visibility = _valueTool is null ? Visibility.Collapsed : Visibility.Visible;
        if (_valueTool is not { } tool) return;
        _syncPattern = true;
        try
        {
            if (tool.IsFormat && FormatTemplateBox.Text.ReplaceLineEndings("\n") != tool.Pattern.ReplaceLineEndings("\n"))
                FormatTemplateBox.Text = tool.Pattern;
        }
        finally { _syncPattern = false; }
        tool.PropertyChanged += ValueToolChanged;
        ToolDescription.Text = tool.Spec.Hint;
        ToolDescription.Visibility = tool.IsFormat ? Visibility.Collapsed : Visibility.Visible;
        RefreshToolPreview(tool);
    }

    private void ValueToolChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender != _valueTool || _valueTool is not { } tool) return;
        if (e.PropertyName is nameof(ValueToolNodeViewModel.Parsed) or nameof(NodeBaseViewModel.ExecutionHint))
            RefreshToolPreview(tool);
    }

    private void RefreshToolPreview(ValueToolNodeViewModel tool)
    {
        _previewRequest?.Cancel();
        FormatError.Text = tool.Parsed?.Error ?? "";
        FormatError.Visibility = tool.Parsed?.Error is null ? Visibility.Collapsed : Visibility.Visible;
        ValueTools.Visibility = tool.Parsed?.Error is null ? Visibility.Visible : Visibility.Collapsed;
        ToolTestButton.IsEnabled = tool.Parsed?.Error is null;
        if (tool.Parsed is not { } pattern)
        {
            if (!ShowLastToolResult(tool)) ShowToolResult("计算预览", "只计算当前节点及相连的数据输入，不执行脚本。");
            return;
        }
        FormatInsert.IsEnabled = tool.CanAddDynamicPin;
        string[] names = tool.Unused.Select(x => "{" + x.Label + "}").ToArray();
        UnusedBox.Visibility = names.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UnusedText.Text = names.Length > 0 ? "已保留未使用的参数：" + string.Join("、", names) + "。重新输入同名占位符即可复用。" : "";
        if (pattern.Error is not null) return;
        if (ShowLastToolResult(tool)) return;
        try
        {
            bool linked = false;
            var value = pattern.Render((name, format) =>
            {
                string pin = TextPattern.Pin(name);
                if (tool.Connected(pin))
                {
                    linked = true;
                    var source = Session is null ? null : NumericSourceBuilder.SourcePin(Session.EditorService, tool, pin);
                    return source is null ? "〈" + name + "〉" : $"〈{source.Owner.Title} · {source.DisplayName}〉";
                }
                return TextFormatter.Format(name, tool.Default(pin), format);
            });
            ShowToolResult(linked ? "模板预览 · 尖括号表示来源" : "文本预览", value);
        }
        catch (FormatException ex) { ShowToolResult("检查参数", ex.Message, true); }
    }

    private bool ShowLastToolResult(ValueToolNodeViewModel tool)
    {
        const string prefix = "最近实际取值：";
        if (tool.ExecutionHint?.StartsWith(prefix, StringComparison.Ordinal) != true) return false;
        ShowToolResult("上次运行结果", tool.ExecutionHint[prefix.Length..]);
        return true;
    }

    private void ShowToolResult(string label, string value, bool error = false)
    {
        ToolPreviewLabel.Text = label;
        ToolPreview.SetResourceReference(ForegroundProperty, error ? "ValidationErrorBrush" : "EditorTextBrush");
        ToolPreview.Text = value.Length == 0 ? "（空文本）" : value.Length > 4096 ? value[..4096] + "…" : value;
    }

    private void FormatTemplateBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncPattern || IsExecutionFrozen || _valueTool is not { IsFormat: true, IsSelected: true } tool ||
            SurfaceContext is not { } ctx || Session is null) return;
        string pattern = FormatTemplateBox.Text.ReplaceLineEndings("\n");
        if (tool.Pattern.ReplaceLineEndings("\n") == pattern) return;
        var oldFields = tool.Fields;
        bool changed = false;
        if (!ctx.InspectorController.ApplyExternal(tool, () => changed = tool.ChangePattern(pattern), reload: false)) return;
        if (!changed)
        {
            ShowValueTools(tool);
            ShowToolResult("参数过多", "请先移除未用参数。", true);
        }
        else if (!ReferenceEquals(oldFields, tool.Fields))
        {
            // Keep the template TextBox outside the regenerated field list so IME,
            // selection and caret aren't reset while adding/removing parameters.
            ctx.LoadInspector(tool);
        }
    }

    private void FormatInsert_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _valueTool is not { IsFormat: true } tool) return;
        string name = TextPattern.NextName(tool.Fields.Select(f => f.Label));
        int start = FormatTemplateBox.SelectionStart + FormatTemplateBox.SelectionLength;
        FormatTemplateBox.Select(start, 0);
        FormatTemplateBox.SelectedText = "{" + name + "}";
        FormatTemplateBox.Focus();
        FormatTemplateBox.Select(start + 1, name.Length);
    }

    private void FormatExample_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _valueTool is not { IsFormat: true }) return;
        FormatTemplateBox.Text = TextPattern.ImageExample;
        FocusPattern();
    }

    private void FocusPattern()
    {
        if (!InspectorOpen) SetPanel(false, true);
        Dispatcher.BeginInvoke(() =>
        {
            if (_valueTool is not { IsFormat: true } || !FormatTemplateBox.IsVisible || IsExecutionFrozen) return;
            FormatTemplateBox.Focus();
            FormatTemplateBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void DropUnused_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _valueTool is not { IsSelected: true } tool ||
            SurfaceContext is not { } ctx || Session is not { } session) return;
        ctx.CommandService.Execute("移除未用参数", () => FormatActions.DropUnused(session.EditorService, tool));
        ctx.LoadInspector(tool);
    }

    private bool CommitToolArgument(ValueToolNodeViewModel node, string key)
    {
        if (SurfaceContext is null || node.Connected(key) ||
            node.Fields.FirstOrDefault(f => f.Name == key) is not { } field) return false;
        string value = QuickValueBox.Text;
        if (field.Number is { } number)
        {
            if (!NumericUpDown.TryParseFinite(value, out var numeric) || number.Check(numeric) is not null) return false;
            value = numeric.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (field.Kind != PinKind.String)
        {
            try { RuntimeVariables.Parse(new(field.Label, VariableScope.Local, field.Kind, value)); }
            catch (FormatException) { return false; }
        }
        return SurfaceContext.InspectorController.ApplyExternal(node, () => node.SetDefault(key, value));
    }

    private void FormatShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _displayed is not { IsSelected: true } target ||
            SurfaceContext is not { } ctx || Session is not { } session) return;
        ctx.ApplyInspectorChanges();
        ValueToolNodeViewModel? result = null;
        var graph = session.EditorService;
        ctx.CommandService.Execute("创建格式化文本", () => result = target switch
        {
            CommonNodeViewModel { NodeKind: NodeKind.StringConcat } concat => FormatActions.ConvertConcat(graph, concat),
            PrintLogNodeViewModel log => FormatActions.ForLog(graph, session.NodeFactory, log),
            _ => FormatActions.FromImage(graph, session.NodeFactory, target),
        });
        if (result is null) return;
        ctx.SelectNode(result);
        ctx.FitGraphToView();
        FocusPattern();
    }

    private async void ToolTest_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _valueTool is not { IsSelected: true } node || Session is null || SurfaceContext is null) return;
        SurfaceContext.ApplyInspectorChanges();
        _previewRequest?.Cancel();
        using var cts = new CancellationTokenSource();
        _previewRequest = cts;
        ToolTestButton.IsEnabled = false;
        try
        {
            var plan = PreviewPlan();
            bool initial = false;
            var values = await Task.Run(() => GraphRuntimeExecutor.PreviewTool(plan, node.Id, cts.Token, out initial), cts.Token);
            if (node != _valueTool || cts.IsCancellationRequested) return;
            var lines = node.Spec.Outputs.Select(pin =>
            {
                string output = values.TryGetValue(pin.Name, out var result) ? RuntimeContext.FormatValue(result) : "无值";
                return node.Spec.Outputs.Length == 1 ? output : $"{pin.Label}：{output}";
            });
            ShowToolResult(initial ? "试算 · 使用变量初始值" : "试算结果", string.Join("\n", lines));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (node == _valueTool && !cts.IsCancellationRequested)
                ShowToolResult("试算提示", ex.Message, true);
        }
        finally
        {
            if (_previewRequest == cts)
            {
                _previewRequest = null;
                ToolTestButton.IsEnabled = node.Parsed?.Error is null;
            }
        }
    }
}
