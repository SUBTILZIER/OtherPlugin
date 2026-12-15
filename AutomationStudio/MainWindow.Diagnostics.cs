using System.Windows;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private sealed record ResultRow(string Status, string Location, string Message, string Detail,
        Brush Color, string? AssetId, string? GraphId, string? NodeId)
    {
        public string Hint { get; init; } = Message;
        public double DurationWidth { get; init; }
    }

    private DebugLocation? _lastPause;

    private void RefreshDebugControls()
    {
        var debug = _executionController?.DebugSession;
        DebugRunTools.Visibility = debug is null ? Visibility.Collapsed : Visibility.Visible;
        if (debug is null) { _lastPause = null; return; }
        var paused = debug.Current;
        DebugPauseButton.Content = debug.PausePending ? "继续" : "暂停";
        DebugPauseButton.ToolTip = $"切换暂停或继续    {ShortcutText(Interaction.EditorShortcutAction.PauseDebug)}";
        DebugStepButton.ToolTip = $"执行当前步骤并停在下一步    {ShortcutText(Interaction.EditorShortcutAction.StepDebug)}";
        string message = paused is null
            ? (debug.PausePending ? "完成当前节点后暂停 · Esc 停止" : "试跑中 · Esc 停止")
            : $"已暂停 · {paused.Number} {paused.Title}    继续 / 单步 / Esc 停止";
        foreach (var session in _editorSessions)
            if (session.Surface is { } surface) surface.ExecutionFreezeMessage = message;
        if (ReferenceEquals(paused, _lastPause)) return;
        _lastPause = paused;
        if (paused is null) { SetStatus(message); return; }
        if (_drawer != Drawer.Trace) OpenDrawer(Drawer.Trace);
        SetStatus(message);
        if (_activeAssetController?.ActiveItem?.Id == paused.GraphId &&
            _editorService.Nodes.FirstOrDefault(n => n.Id == paused.NodeId) is { } target)
            TryGetActiveEditorSurface()?.RevealNode(target);
    }

    private static void PaintStep(NodeBaseViewModel node, ExecutionStep? step, double elapsed = 0, double max = 0)
    {
        node.ExecutionLabel = step is null ? "" : StepLabel(step);
        node.CostWidth = max <= 0 || elapsed < 0.25 ? 0 : Math.Clamp(elapsed / max, 0, 1) * (node.Width - 4);
        string? details = step?.Values?.Describe();
        node.ExecutionHint = step is null ? null : $"本次累计 {elapsed:0.##} ms · 最近 {step.Duration.TotalMilliseconds:0.##} ms"
            + (string.IsNullOrWhiteSpace(details) ? "" : "\n" + details);
        foreach (var pin in node.InputPins.Concat(node.OutputPins).Where(p => p.IsData))
            pin.RuntimeValue = (pin.IsInput ? step?.Values?.Inputs : step?.Values?.Outputs)?.GetValueOrDefault(pin.Name);
    }

    private readonly ExecutionJournal _journal = new();
    private readonly DispatcherTimer _journalTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private long _journalVersion;
    private ExecutionStep[] _steps = [];
    private IReadOnlyList<GraphValidationIssue> _issues = [];
    private string _issueSource = "尚未编译";
    private readonly Dictionary<string, long> _paintedRuns = new(StringComparer.Ordinal);

    private void InvalidateGraphFeedback(Interaction.EditorSessionViewModel session, string graphId)
    {
        if (_paintedRuns.TryGetValue(graphId, out long last) && last > 0)
        {
            foreach (var node in session.Nodes) PaintStep(node, null);
            foreach (var path in session.ConnectionPaths) path.WasExecuted = false;
            _paintedRuns[graphId] = -last;
        }
        if (_issues.Any(i => i.GraphId == graphId))
            ShowIssues(_issues.Where(i => i.GraphId != graphId).ToArray(), "已修改，请重新检查", reveal: false);
    }

    private void CapturePreflight(IReadOnlyList<GraphValidationIssue> issues) =>
        ShowIssues(issues, "运行前检查");

    private void ShowIssues(IReadOnlyList<GraphValidationIssue> issues, string source, bool reveal = true)
    {
        _issues = issues;
        _issueSource = source;
        IssuesTab.Content = issues.Count == 0 ? "问题" : $"问题 {issues.Count}";
        bool errors = issues.Any(i => i.Severity == GraphValidationSeverity.Error);
        IssuesTab.SetResourceReference(ForegroundProperty, errors ? "LogErrorBrush" :
            issues.Count > 0 ? "CompileDirtyBorderBrush" : "EditorTextBrightBrush");
        if (reveal && errors && !_scriptRunManager.IsAnyHotkeyRunActive) OpenDrawer(Drawer.Issues);
        else if (_drawer == Drawer.Issues) RefreshDiagnostics();
    }

    private void JournalTimer_Tick(object? sender, EventArgs e)
    {
        PumpJournal();
        if (_executionController?.DebugSession is not null) RefreshDebugControls();
    }

    private void PumpJournal()
    {
        long version = _journal.Version;
        if (version == _journalVersion) return;
        _journalVersion = version;
        _steps = _journal.Snapshot();
        if (_steps.Length == 0) return;

        TraceTab.Content = $"运行记录 {_steps.Length}";
        foreach (var session in _editorSessions)
        {
            if (GetSessionActiveAssetController(session)?.ActiveItem is not { } item) continue;
            var recent = _steps.LastOrDefault(s => s.GraphId == item.Id);
            if (recent is null || _paintedRuns.GetValueOrDefault(item.Id) == -recent.RunId) continue;
            _paintedRuns[item.Id] = recent.RunId;
            var graphSteps = _steps.Where(s => s.GraphId == item.Id && s.RunId == recent.RunId).ToArray();
            var latest = graphSteps.GroupBy(s => s.NodeId).ToDictionary(g => g.Key, g => g.Last());
            var elapsed = graphSteps.GroupBy(s => s.NodeId).ToDictionary(g => g.Key, g => g.Sum(s => s.Duration.TotalMilliseconds));
            double max = elapsed.Values.DefaultIfEmpty().Max();
            foreach (var node in session.Nodes)
            {
                var step = latest.GetValueOrDefault(node.Id);
                PaintStep(node, step, elapsed.GetValueOrDefault(node.Id), max);
            }
            var outlets = graphSteps.Where(s => s.NextPin is not null)
                .Select(s => (s.NodeId, s.NextPin)).ToHashSet();
            foreach (var path in session.ConnectionPaths)
            {
                var source = path.Connections.FirstOrDefault()?.SourcePin;
                path.WasExecuted = source is { IsExecution: true } && outlets.Contains((source.Owner.Id, source.Name));
            }
        }

        if (_drawer == Drawer.Trace) RefreshDiagnostics();
    }

    private static string StepLabel(ExecutionStep step) => step.State switch
    {
        StepState.Running => "执行中",
        StepState.Paused => "已暂停",
        StepState.Skipped => "已跳过",
        StepState.Warning => "警告",
        StepState.Cancelled => "已停止",
        StepState.Handled => "已处理",
        StepState.Failed => "失败",
        _ => step.NextPin switch { "exec_true" => "True", "exec_false" => "False", _ => "完成" },
    };

    private void RefreshDiagnostics()
    {
        var graphs = ContentBrowserItems.SelectMany(asset => asset.EventGraphs.Concat(asset.Functions)
            .Select(graph => (asset, graph))).GroupBy(p => p.graph.Id)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        Brush Color(string key) => (Brush)FindResource(key);
        if (_drawer == Drawer.Issues)
        {
            DiagnosticsHeading.Text = _issues.Count == 0 ? $"{_issueSource}  ·  暂无问题" :
                $"{_issueSource}  ·  {_issues.Count} 项  ·  单击定位";
            DiagnosticsList.ItemsSource = _issues.Select(issue =>
            {
                graphs.TryGetValue(issue.GraphId ?? "", out var entry);
                string location = entry.graph is null ? "工作区" : $"{entry.asset.Name} / {entry.graph.Name}";
                bool error = issue.Severity == GraphValidationSeverity.Error;
                string message = issue.Message;
                int separator = message.IndexOf(": ", StringComparison.Ordinal);
                if (entry.graph is not null && separator > 0) message = message[(separator + 2)..];
                return new ResultRow(error ? "错误" : "提醒", location, message,
                    issue.NodeId is not null ? "定位节点 →" : "", Color(error ? "LogErrorBrush" : "CompileDirtyBorderBrush"),
                    issue.AssetId ?? entry.asset?.Id, issue.GraphId, issue.NodeId);
            }).ToList();
        }
        else if (_drawer == Drawer.Trace)
        {
            DiagnosticsHeading.Text = _steps.Length == 0 ? "尚未运行  ·  试跑后可在这里定位节点" :
                $"最近 {_steps.Length} 步  ·  最新在前  ·  悬停查看输入、输出和变量  ·  色条表示相对耗时";
            var longest = Math.Max(1, _steps.Select(s => s.Duration.TotalMilliseconds).DefaultIfEmpty().Max());
            DiagnosticsList.ItemsSource = _steps.Reverse().Select(step =>
            {
                graphs.TryGetValue(step.GraphId, out var entry);
                string color = step.State switch
                {
                    StepState.Failed => "LogErrorBrush",
                    StepState.Warning or StepState.Handled or StepState.Paused => "CompileDirtyBorderBrush",
                    StepState.Running => "AccentBrush",
                    _ => "EditorTextBrush",
                };
                return new ResultRow(StepLabel(step), $"#{step.RunId}  {entry.asset?.Name} / {entry.graph?.Name}",
                    step.Title == step.Message ? $"{step.Number}  {step.Title}" :
                        $"{step.Number}  {step.Title}    {step.Message.ReplaceLineEndings(" ")}",
                    step.State is StepState.Running or StepState.Paused ? "…" : $"{step.Duration.TotalMilliseconds:0.##} ms",
                    Color(color), entry.asset?.Id, step.GraphId, step.NodeId)
                {
                    Hint = $"+{step.Offset.TotalMilliseconds:0.##} ms  ·  {step.Title}  {step.Message}\n{step.Values?.Describe()}".Trim(),
                    DurationWidth = Math.Clamp(80 * step.Duration.TotalMilliseconds / longest, 0, 80),
                };
            }).ToList();
        }
    }

    private void Diagnostic_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ResultRow row }) return;
        var asset = ContentBrowserItems.FirstOrDefault(a => a.Id == row.AssetId);
        var graph = asset?.EventGraphs.Concat(asset.Functions).FirstOrDefault(g => g.Id == row.GraphId);
        if (asset is null || graph is null)
        {
            SetStatus(row.Message);
            return;
        }

        if (_activeContentAsset != asset || _activeAssetController?.ActiveItem?.Id != graph.Id)
        {
            if (IsExecuting)
            {
                SetStatus("停止执行后可切换到目标图表。");
                return;
            }
            OpenOrActivateAsset(asset, graph, graph.Kind);
        }
        if (TryGetActiveEditorSurface() is not { } surface) return;
        if (row.NodeId is null) { SetStatus(row.Message); return; }
        var node = _editorService.Nodes.FirstOrDefault(n => n.Id == row.NodeId);
        if (node is null) { SetStatus("节点已删除或不在当前图中。"); return; }
        if (!IsExecuting && !surface.InspectorOpen) SetSideVisibility(surface, false, true);
        Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(surface, TryGetActiveEditorSurface()) || !_editorService.Nodes.Contains(node)) return;
            surface.RevealNode(node);
            surface.GraphViewport.Focus();
            SetStatus(row.Message);
        }, DispatcherPriority.ContextIdle);
    }
}
