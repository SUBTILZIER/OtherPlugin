using System.Windows;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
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
        if (!DrawerPinned && _drawer != Drawer.Trace) OpenDrawer(Drawer.Trace);
        if (_drawer == Drawer.Trace)
        {
            ResetDiagnosticFilters();
            if (DiagnosticsList.Items.OfType<ResultRow>().FirstOrDefault(r =>
                    r.Step?.State == StepState.Paused && r.NodeId == paused.NodeId && r.GraphId == paused.GraphId) is { } stopped)
            {
                DiagnosticsList.SelectedItem = stopped;
                DiagnosticsList.ScrollIntoView(stopped);
            }
        }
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
        if (reveal && errors && !DrawerPinned && !_scriptRunManager.IsAnyHotkeyRunActive) OpenDrawer(Drawer.Issues);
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
        if (_steps.Length == 0)
        {
            TraceTab.Content = "运行记录";
            if (_drawer == Drawer.Trace) RefreshDiagnostics();
            return;
        }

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
            var calculations = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var current in graphSteps)
                if (current.Values?.MathValues is { } numbers)
                    foreach (var (id, value) in numbers) calculations[id] = value;
            foreach (var node in session.Nodes)
            {
                var step = latest.GetValueOrDefault(node.Id);
                PaintStep(node, step, elapsed.GetValueOrDefault(node.Id), max);
                if (node is NumberNodeViewModel or ValueToolNodeViewModel && calculations.TryGetValue(node.Id, out var actual))
                {
                    var singleLine = actual.ReplaceLineEndings(" ↵ ");
                    node.ExecutionLabel = "= " + (singleLine.Length <= 18 ? singleLine : singleLine[..17] + "…");
                    node.ExecutionHint = "最近实际取值：" + actual;
                    if (node.OutputPins.Count == 1) node.OutputPins[0].RuntimeValue = actual;
                }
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

    private void Diagnostic_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ResultRow row }) LocateDiagnostic(row);
    }

    private void LocateDiagnostic(ResultRow row)
    {
        _pinnedRow = row.Id;
        DiagnosticsList.SelectedItem = row;
        ShowDiagnosticDetails(row);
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
