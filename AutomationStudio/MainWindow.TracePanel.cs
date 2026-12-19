using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private static string IterationLabel(ExecutionStep step) =>
        step.Iteration is { } i ? $"第 {i} 轮 · " : "";

    private sealed record ResultRow(object Id, string Status, string Location, string Message, string Detail,
        Brush Color, string? AssetId, string? GraphId, string? NodeId, ExecutionStep? Step = null)
    {
        public double DurationWidth { get; init; }
        public long? Order => Step?.RunStep;
        public string Title => Step is null ? Status : $"第 {Step.RunStep} 步   ·   {IterationLabel(Step)}{Step.Number}  {Step.Title}   ·   {Status}";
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

    // ExecutionStep is immutable. Reuse the presentation until Exit/Update replaces
    // that step, or its palette, graph path or relative timing scale changes.


    private void SizeDiagnosticSummary()
    {
        DiagnosticsHeading.Text = DiagnosticsPanel.ActualWidth < 1030 ? _shortSummary : _longSummary;
        DiagnosticTitle.ToolTip = DiagnosticsHeading.ToolTip = _longSummary;
    }

    private void DiagnosticsPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Trace));
        double width = e.NewSize.Width;
        DiagnosticGlyph.Visibility = VisibleIf(width >= 1030);
        DockPanel.SetDock(TraceFilters, width < 890 ? Dock.Bottom : Dock.Right);
        TraceRunPicker.Width = width < 460 ? 119 : width < 1030 ? 135 : 162;
        DiagnosticQueryBox.Width = width < 890 ? Math.Clamp(width - 104, 126, 360) : 174;
        PinRunButton.Visibility = VisibleIf(width >= 530);
        ClearTraceButton.Visibility = VisibleIf(width >= 450);
        SizeDiagnosticSummary();
        SetResultLayout(true);
    }

    private void RefreshDiagnostics()
    {
        if (_refreshingResults || !Showing(Drawer.Trace)) return;
        _refreshingResults = true;
        try
        {
            string filter = DiagnosticSearch.Text.Trim();
            bool onlyAlerts = DiagnosticOnlyAlerts.IsChecked == true;
            DiagnosticSearchHint.Visibility = VisibleIf(filter.Length == 0);
            ClearDiagnosticSearch.Visibility = VisibleIf(filter.Length > 0);
            DiagnosticTitle.Text = "运行记录";
            DiagnosticOnlyAlerts.ToolTip = "仅看失败、警告、已处理或被停止的步骤";
            DiagnosticSearchHint.Text = "筛选节点、消息或值";
            ClearTraceButton.IsEnabled = !IsExecuting && (_steps.Length != 0 || _fixedTrace.Length != 0);

            var graphs = DiagnosticLocations();
            Brush Color(string key) => (Brush)FindResource(key);

            long latest = RefreshRunChoices();
            long run = _chosenRun == LatestRun ? latest : _chosenRun;
            var batch = ShowingSnapshot ? _fixedTrace : run == EveryRun ? _steps :
                _steps.Where(s => s.RunId == run).ToArray();
            UpdateTraceActions(run, batch);
            double longest = Math.Max(1, batch.Select(s => s.Duration.TotalMilliseconds).DefaultIfEmpty().Max());
            var palette = new Dictionary<StepState, Brush>();
            var locations = new Dictionary<(string, long), (string Name, string? AssetId)>();
            int slots = Math.Max(_journal.Limit, batch.Length);
            if (_traceRows.Length != slots) _traceRows = new ResultRow?[slots];
            var rows = new List<ResultRow>(batch.Length);
            foreach (var step in batch)
            {
                if (onlyAlerts && step.State is not (StepState.Failed or StepState.Warning or
                    StepState.Handled or StepState.Cancelled)) continue;
                if (!palette.TryGetValue(step.State, out var brush))
                {
                    brush = Color(step.State switch
                    {
                        StepState.Failed => "LogErrorBrush",
                        StepState.Warning or StepState.Handled or StepState.Paused => "CompileDirtyBorderBrush",
                        StepState.Running => "EditorSelectedAccentBrush",
                        StepState.Skipped or StepState.Cancelled => "EditorMutedTextBrush",
                        _ => "NodeEntryBrush",
                    });
                    palette.Add(step.State, brush);
                }
                var key = (step.GraphId, run == EveryRun ? step.RunId : 0L);
                if (!locations.TryGetValue(key, out var place))
                {
                    graphs.TryGetValue(step.GraphId, out var entry);
                    place = (ResultLocation(step.GraphId, entry), entry.asset?.Id);
                    if (ShowingSnapshot && _fixedLocations.TryGetValue(step.GraphId, out var saved)) place = saved;
                    if (run == EveryRun) place.Name = $"#{step.RunId}  {place.Name}";
                    locations.Add(key, place);
                }
                int slot = (int)(step.Sequence % slots);
                double width = Math.Clamp(83 * step.Duration.TotalMilliseconds / longest, 0, 83);
                var row = _traceRows[slot];
                if (row == null || !ReferenceEquals(row.Step, step) || row.Location != place.Name ||
                    row.AssetId != place.AssetId || !ReferenceEquals(brush, row.Color) || row.DurationWidth != width)
                {
                    var summary = step.Title == step.Message ? "" : step.Message.ReplaceLineEndings(" ");
                    row = _traceRows[slot] = new ResultRow(step.Sequence, StepLabel(step), place.Name,
                        $"{step.Number}  {step.Title}    {IterationLabel(step)}{summary}".Trim(),
                        step.State is StepState.Running or StepState.Paused ? "…" : $"{step.Duration.TotalMilliseconds:0.##} ms",
                        brush, place.AssetId, step.GraphId, step.NodeId, step) { DurationWidth = width };
                }
                if (row.Matches(filter)) rows.Add(row);
            }
            long dropped = ShowingSnapshot ? _fixedDropped : run == EveryRun ? _journal.Dropped :
                batch.Length == 0 ? 0 : batch[0].RunStep - 1;
            string count = filter.Length > 0 || onlyAlerts ? $"{rows.Count} / {batch.Length} 步" : $"{rows.Count} 步";
            _shortSummary = count + (dropped > 0 ? $" · 已移出 {dropped}" : "");
            _longSummary = count + "   ·   " + (dropped > 0 ? $"已移出最早 {dropped} 步" : "按执行顺序") +
                (ShowingSnapshot ? "   ·   已固定快照" : $"   ·   上限 {_journal.Limit}");


            SizeDiagnosticSummary();
            bool filtered = filter.Length > 0 || onlyAlerts;
            var pinned = rows.FirstOrDefault(row => Equals(row.Id, _pinnedRow));
            if (pinned is null) _pinnedRow = null;
            var selected = pinned ?? rows.LastOrDefault();
            DiagnosticsList.ItemsSource = rows;
            DiagnosticsList.SelectedItem = selected;
            if (selected is not null)
                DiagnosticsList.ScrollIntoView(selected);
            DiagnosticEmpty.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            bool expired = _chosenRun > 0 && !_steps.Any(s => s.RunId == _chosenRun);
            DiagnosticEmptyText.Text = expired ? $"批次 #{_chosenRun} 已超出记录上限，选择其他批次或回到最新。" :
                filtered ? "没有与当前筛选匹配的记录" : "试跑脚本后，在这里查看步骤、实际取值和耗时。";
            ResetDiagnosticsButton.Content = expired ? "回到最新" : "清除筛选";
            ResetDiagnosticsButton.Visibility = filtered || expired ? Visibility.Visible : Visibility.Collapsed;
            ShowDiagnosticDetails(selected);
        }
        finally { _refreshingResults = false; }
    }

    private long RefreshRunChoices()
    {
        var ids = _steps.Select(s => s.RunId).Distinct().OrderDescending().ToList();
        long latest = ids.FirstOrDefault();
        var choices = new List<RunChoice>
        {
            new(LatestRun, latest == 0 ? "最近一次" : $"最近一次   #{latest}"),
            new(EveryRun, "全部运行"),
        };
        if (_fixedTrace.Length > 0) choices.Add(new(FixedRun, $"固定快照   #{_fixedTrace[0].RunId}"));
        if (_chosenRun > 0 && !ids.Contains(_chosenRun)) choices.Add(new(_chosenRun, $"已过期   #{_chosenRun}"));
        choices.AddRange(ids.Select(id => new RunChoice(id, $"运行   #{id}")));
        if (TraceRunPicker.ItemsSource is not List<RunChoice> existing || !existing.SequenceEqual(choices))
            TraceRunPicker.ItemsSource = choices;
        TraceRunPicker.SelectedValue = _chosenRun;
        TraceRunPicker.IsEnabled = ids.Count > 0;
        return latest;
    }

    private void ShowDiagnosticDetails(ResultRow? row)
    {
        SetResultLayout(true);
        LocateStepButton.Visibility = row?.GraphId is null ? Visibility.Collapsed : Visibility.Visible;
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
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Trace));
        if (!_refreshingResults && IsLoaded)
        {
            QueueLayoutSave();
            _pinnedRow = null;
            RefreshDiagnostics();
        }
    }

    private void TraceRunPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Trace));
        if (_refreshingResults || TraceRunPicker.SelectedItem is not RunChoice choice) return;
        _chosenRun = choice.Id;
        _pinnedRow = null;
        RefreshDiagnostics();
    }

    private void DiagnosticList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Trace));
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
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopyDiagnostic();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter || DiagnosticsList.SelectedItem is not ResultRow selected) return;
        LocateDiagnostic(selected);
        e.Handled = true;
    }

    private void LatestTrace_Click(object sender, RoutedEventArgs e)
    {
        bool filterOnly = sender == ResetDiagnosticsButton && (_chosenRun <= 0 || _steps.Any(s => s.RunId == _chosenRun));
        ResetDiagnosticFilters(keepRun: filterOnly);
    }

    private void ResetDiagnosticFilters(bool keepRun = false)
    {
        _refreshingResults = true;
        try
        {
            if (!keepRun && Showing(Drawer.Trace)) _chosenRun = LatestRun;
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
        ClearNotice(NoticeKind.Failed);
        ForgetSnapshot();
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
