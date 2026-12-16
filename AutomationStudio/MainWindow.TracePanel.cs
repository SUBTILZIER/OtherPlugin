using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private sealed record ResultRow(object Id, string Status, string Location, string Message, string Detail,
        Brush Color, string? AssetId, string? GraphId, string? NodeId, ExecutionStep? Step = null)
    {
        public double DurationWidth { get; init; }
        public long? Order => Step?.RunStep;
        public string Title => Step is null ? Status : $"第 {Step.RunStep} 步   ·   {Step.Number}  {Step.Title}   ·   {Status}";
        public string Path => Step is null ? Location :
            $"{Location}   ·   +{Step.Offset.TotalMilliseconds:0.##} ms   ·   {Detail}";
        public string Description => Step is null ? Message :
            string.Join(Environment.NewLine, new[] { Step.Message, Step.Values?.Describe() }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        public string Hint => $"{Title}\n{Path}\n{Description}".Trim();
        public bool Matches(string word) => string.IsNullOrEmpty(word) ||
            Message.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Location.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            (Step is not null && ($"#{Step.RunId}".Contains(word, StringComparison.Ordinal) ||
                $"第 {Step.RunStep} 步".Contains(word, StringComparison.Ordinal))) ||
            Status.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Step?.Values?.Describe().Contains(word, StringComparison.OrdinalIgnoreCase) == true;
    }

    private sealed record RunChoice(long Id, string Label);

    private const long LatestRun = -1, EveryRun = 0;
    private long _chosenRun = LatestRun;
    private object? _pinnedRow;
    private Drawer _diagnosticMode;
    private bool _refreshingResults;

    private void RefreshDiagnostics()
    {
        if (_refreshingResults || _drawer is not (Drawer.Trace or Drawer.Issues)) return;
        _refreshingResults = true;
        try
        {
            bool trace = _drawer == Drawer.Trace;
            if (_diagnosticMode != _drawer)
            {
                _diagnosticMode = _drawer;
                _pinnedRow = null;
                DiagnosticSearch.Clear();
                DiagnosticOnlyAlerts.IsChecked = false;
            }
            string filter = DiagnosticSearch.Text.Trim();
            bool onlyAlerts = DiagnosticOnlyAlerts.IsChecked == true;
            DiagnosticSearchHint.Visibility = DiagnosticSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearDiagnosticSearch.Visibility = DiagnosticSearch.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            DiagnosticTitle.Text = trace ? "运行记录" : "问题";
            DiagnosticGlyph.SetResourceReference(System.Windows.Shapes.Path.DataProperty, trace ? "Glyph.Trace" : "Glyph.Issues");
            DiagnosticOnlyAlerts.Content = trace ? "仅异常" : "仅错误";
            DiagnosticOnlyAlerts.ToolTip = trace ? "仅看失败、警告、已处理或被停止的步骤" : "隐藏提醒和信息";
            DiagnosticSearchHint.Text = trace ? "筛选节点、消息或值" : "筛选图表或问题";
            ClearTraceButton.Visibility = TraceRunPicker.Visibility = trace ? Visibility.Visible : Visibility.Collapsed;
            ClearTraceButton.IsEnabled = !IsExecuting && _steps.Length != 0;

            var graphs = ContentBrowserItems.SelectMany(asset => asset.EventGraphs.Concat(asset.Functions)
                .Select(graph => (asset, graph))).GroupBy(p => p.graph.Id)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            Brush Color(string key) => (Brush)FindResource(key);
            string Location(string? graphId)
            {
                if (string.IsNullOrEmpty(graphId)) return "工作区";
                return graphs.TryGetValue(graphId, out var pair) ? $"{pair.asset.Name} / {pair.graph.Name}" : "图表已移除";
            }

            List<ResultRow> rows;
            if (!trace)
            {
                rows = _issues.Where(i => !onlyAlerts || i.Severity == GraphValidationSeverity.Error)
                    .OrderByDescending(i => i.Severity).Select(issue =>
                    {
                        graphs.TryGetValue(issue.GraphId ?? "", out var entry);
                        var (title, color) = issue.Severity switch
                        {
                            GraphValidationSeverity.Error => ("错误", "LogErrorBrush"),
                            GraphValidationSeverity.Warning => ("提醒", "CompileDirtyBorderBrush"),
                            _ => ("信息", "EditorSelectedAccentBrush"),
                        };
                        string message = issue.Message;
                        int prefix = message.IndexOf(": ", StringComparison.Ordinal);
                        if (entry.graph is not null && prefix > 0) message = message[(prefix + 2)..];
                        return new ResultRow(issue, title, Location(issue.GraphId), message,
                            issue.NodeId is not null ? "定位节点  →" : "", Color(color),
                            issue.AssetId ?? entry.asset?.Id, issue.GraphId, issue.NodeId);
                    }).Where(r => r.Matches(filter)).ToList();
                DiagnosticsHeading.Text = $"{_issueSource}   ·   {rows.Count} / {_issues.Count} 项";
            }
            else
            {
                long latest = RefreshRunChoices();
                long run = _chosenRun == LatestRun ? latest : _chosenRun;
                var batch = _steps.Where(s => run == EveryRun || s.RunId == run).ToArray();
                double longest = Math.Max(1, batch.Select(s => s.Duration.TotalMilliseconds).DefaultIfEmpty().Max());
                rows = batch.Where(step => !onlyAlerts ||
                    step.State is StepState.Failed or StepState.Warning or StepState.Handled or StepState.Cancelled)
                    .Select(step =>
                    {
                        graphs.TryGetValue(step.GraphId, out var entry);
                        string color = step.State switch
                        {
                            StepState.Failed => "LogErrorBrush",
                            StepState.Warning or StepState.Handled or StepState.Paused => "CompileDirtyBorderBrush",
                            StepState.Running => "EditorSelectedAccentBrush",
                            StepState.Skipped or StepState.Cancelled => "EditorMutedTextBrush",
                            _ => "NodeEntryBrush",
                        };
                        string summary = step.Title == step.Message ? "" : step.Message.ReplaceLineEndings(" ");
                        string location = Location(step.GraphId);
                        if (run == EveryRun) location = $"#{step.RunId}  {location}";
                        return new ResultRow(step.Sequence, StepLabel(step), location,
                            $"{step.Number}  {step.Title}    {summary}".Trim(),
                            step.State is StepState.Running or StepState.Paused ? "…" : $"{step.Duration.TotalMilliseconds:0.##} ms",
                            Color(color), entry.asset?.Id, step.GraphId, step.NodeId, step)
                        {
                            DurationWidth = Math.Clamp(83 * step.Duration.TotalMilliseconds / longest, 0, 83),
                        };
                    }).Where(row => row.Matches(filter)).ToList();
                DiagnosticsHeading.Text = (filter.Length > 0 || onlyAlerts ? $"{rows.Count} / {batch.Length}" : $"{rows.Count}") +
                    " 步   ·   按执行顺序" + (_steps.Length == ExecutionJournal.Capacity ? $"   ·   保留最近 {ExecutionJournal.Capacity} 步" : "");
            }

            bool filtered = filter.Length > 0 || onlyAlerts;
            var pinned = rows.FirstOrDefault(row => Equals(row.Id, _pinnedRow));
            if (pinned is null) _pinnedRow = null;
            var selected = pinned ?? (trace ? rows.LastOrDefault() : rows.FirstOrDefault());
            DiagnosticsList.ItemsSource = rows;
            DiagnosticsList.SelectedItem = selected;
            if (selected is not null && (trace || pinned is not null || IsExecuting))
                DiagnosticsList.ScrollIntoView(selected);
            DiagnosticEmpty.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            DiagnosticEmptyText.Text = filtered ? "没有与当前筛选匹配的记录" : trace
                ? "试跑脚本后，在这里查看步骤、实际取值和耗时。"
                : _issues.Count == 0 && _issueSource == "尚未编译" ? "编译后在这里查看检查结果。" :
                    _issueSource == "已修改，请重新检查" ? "图表已修改，请重新编译。" : "本次检查没有发现问题。";
            ResetDiagnosticsButton.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
            ShowDiagnosticDetails(selected);
        }
        finally { _refreshingResults = false; }
    }

    private long RefreshRunChoices()
    {
        var ids = _steps.Select(s => s.RunId).Distinct().OrderDescending().ToList();
        long latest = ids.FirstOrDefault();
        if (_chosenRun > 0 && !ids.Contains(_chosenRun)) _chosenRun = LatestRun;
        if (TraceRunPicker.ItemsSource is not RunChoice[] existing ||
            !existing.Skip(2).Select(x => x.Id).SequenceEqual(ids))
        {
            TraceRunPicker.ItemsSource = new RunChoice[]
            {
                new(LatestRun, latest == 0 ? "最近一次" : $"最近一次   #{latest}"),
                new(EveryRun, "全部运行"),
            }.Concat(ids.Select(id => new RunChoice(id, $"运行   #{id}"))).ToArray();
        }
        TraceRunPicker.SelectedValue = _chosenRun;
        TraceRunPicker.IsEnabled = ids.Count > 0;
        return latest;
    }

    private void ShowDiagnosticDetails(ResultRow? row)
    {
        DiagnosticDetailPanel.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        LatestTraceButton.Visibility = _drawer == Drawer.Trace &&
            (_pinnedRow is not null || _chosenRun != LatestRun || DiagnosticOnlyAlerts.IsChecked == true || DiagnosticSearch.Text.Length > 0)
            ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticDetailTitle.Text = row?.Title ?? "";
        DiagnosticDetailPath.Text = row?.Path ?? "";
        string detail = row?.Description ?? "";
        if (row?.Step is { State: StepState.Paused })
            detail = ((row.Step.Values?.Inputs.Values.Contains("待求值") == true
                ? "暂停在执行前，连线输入尚未求值。\n" : "暂停在执行前。\n") + detail).TrimEnd();
        if (DiagnosticDetails.Text != detail)
        {
            DiagnosticDetails.Text = detail;
            DiagnosticDetails.ScrollToHome();
        }
    }

    private void DiagnosticFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_refreshingResults && IsLoaded)
        {
            _pinnedRow = null;
            RefreshDiagnostics();
        }
    }

    private void TraceRunPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingResults || TraceRunPicker.SelectedItem is not RunChoice choice) return;
        _chosenRun = choice.Id;
        _pinnedRow = null;
        RefreshDiagnostics();
    }

    private void DiagnosticList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingResults || DiagnosticsList.SelectedItem is not ResultRow selected) return;
        _pinnedRow = selected.Id;
        ShowDiagnosticDetails(selected);
    }

    private void ClearDiagnosticSearch_Click(object sender, RoutedEventArgs e)
    {
        DiagnosticSearch.Clear();
        DiagnosticSearch.Focus();
    }

    private void DiagnosticSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) ClearDiagnosticSearch_Click(sender, e);
        else if (e.Key == Key.Enter && DiagnosticsList.SelectedItem is ResultRow row) LocateDiagnostic(row);
        else return;
        e.Handled = true;
    }

    private void DiagnosticsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DiagnosticsList.SelectedItem is not ResultRow selected) return;
        LocateDiagnostic(selected);
        e.Handled = true;
    }

    private void LatestTrace_Click(object sender, RoutedEventArgs e) => ResetDiagnosticFilters();

    private void ResetDiagnosticFilters()
    {
        _refreshingResults = true;
        try
        {
            _chosenRun = LatestRun;
            _pinnedRow = null;
            DiagnosticSearch.Clear();
            DiagnosticOnlyAlerts.IsChecked = false;
        }
        finally { _refreshingResults = false; }
        RefreshDiagnostics();
        if (DiagnosticsList.SelectedItem is ResultRow first) DiagnosticsList.ScrollIntoView(first);
    }

    private void ClearTrace_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting) return;
        _journal.Clear();
        _paintedRuns.Clear();
        foreach (var session in _editorSessions)
        {
            foreach (var node in session.Nodes) PaintStep(node, null);
            foreach (var path in session.ConnectionPaths) path.WasExecuted = false;
        }
        PumpJournal();
        ResetDiagnosticFilters();
        SetStatus("已清空运行记录和画布标记。日志已保留。");
    }
}
