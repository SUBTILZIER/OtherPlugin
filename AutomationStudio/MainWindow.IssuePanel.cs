using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{

    private void RefreshIssues()
    {
        if (_refreshingIssues) return;
        _refreshingIssues = true;
        try
        {
            var filter = IssueSearch.Text.Trim();
            bool onlyAlerts = IssueOnlyErrors.IsChecked == true;
            IssueHint.Visibility = VisibleIf(filter.Length == 0);
            ClearIssueSearch.Visibility = VisibleIf(filter.Length != 0);
            var graphs = DiagnosticLocations();
            Brush Color(string key) => (Brush)FindResource(key);
            var rows = _issues.Where(i => !onlyAlerts || i.Severity == GraphValidationSeverity.Error)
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
                        return new ResultRow(issue, title, ResultLocation(issue.GraphId, entry), message,
                            issue.NodeId is not null ? "定位节点  →" : "", Color(color),
                            issue.AssetId ?? entry.asset?.Id, issue.GraphId, issue.NodeId);
                    }).Where(r => r.Matches(filter)).ToList();
            IssueCount.Text = $"{_issueSource} · {rows.Count} / {_issues.Count} 项";
            IssueCount.ToolTip = Bank(Drawer.Issues).Part<System.Windows.Controls.Button>("OutputIssues").ToolTip = IssueCount.Text;
            var previous = (IssueList.SelectedItem as ResultRow)?.Id;
            var selected = rows.FirstOrDefault(row => Equals(row.Id, previous)) ?? rows.FirstOrDefault();
            IssueList.ItemsSource = rows;
            IssueList.SelectedItem = selected;
            if (selected != null) IssueList.ScrollIntoView(selected);
            IssueEmpty.Visibility = VisibleIf(rows.Count == 0);
            bool filtered = onlyAlerts || filter.Length > 0;
            IssueEmptyText.Text = filtered ? "没有与当前筛选匹配的问题" :
                _issueSource == "尚未编译" ? "编译后在这里查看检查结果。" :
                _issueSource == "已修改，请重新检查" ? "图表已修改，请重新编译。" : "本次检查没有发现问题。";
            ResetIssues.Visibility = VisibleIf(filtered);
            ShowIssueDetails(selected);
        }
        finally { _refreshingIssues = false; }
    }

    private void IssuesPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Issues));
        IssueQuery.Width = e.NewSize.Width < 480 ? 106 : 158;
        IssueCount.Visibility = VisibleIf(e.NewSize.Width >= 435);
        SetResultLayout(false);
    }

    // Narrow panes display the details in place, so even a minimum-width
    // split leaves enough room for step number, title, message and duration.
    private void SetResultLayout(bool trace)
    {
        var width = trace ? DiagnosticsPanel.ActualWidth : IssuesPanel.ActualWidth;
        var list = trace ? DiagnosticsList : IssueList;
        var detail = trace ? DiagnosticDetailPanel : IssueDetailPanel;
        var toggle = trace ? TraceDetailToggle : IssueDetailToggle;
        bool small = width < 850;
        bool chosen = list.SelectedItem is ResultRow;
        bool replace = small && chosen && (trace ? _showTraceDetails : _showIssueDetails);
        toggle.Visibility = VisibleIf(chosen && small);
        toggle.Content = replace ? "列表" : "详情";
        list.Tag = small ? "Narrow" : null;
        list.Visibility = VisibleIf(!replace);
        Grid.SetColumn(detail, small ? 0 : 1);
        detail.Width = small ? double.NaN : Math.Clamp(width * .29, 246, 420);
        detail.Visibility = VisibleIf(chosen && (!small || replace));
        if (trace)
            LatestTraceButton.Visibility = VisibleIf(width >= 640 && (_pinnedRow != null ||
                _chosenRun != LatestRun || DiagnosticOnlyAlerts.IsChecked == true || DiagnosticSearch.Text.Length > 0));
    }

    private void ToggleDetails_Click(object sender, RoutedEventArgs e)
    {
        bool trace = sender == TraceDetailToggle;
        if (trace) _showTraceDetails = !_showTraceDetails;
        else _showIssueDetails = !_showIssueDetails;
        SetResultLayout(trace);
    }

    private void ShowIssueDetails(ResultRow? row)
    {
        IssueLocation.Text = row?.Location ?? "";
        IssueDetails.Text = row?.Message ?? "";
        LocateIssueButton.Visibility = VisibleIf(row?.GraphId != null);
        SetResultLayout(false);
    }

    private void IssueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Issues));
        if (!_refreshingIssues) ShowIssueDetails(IssueList.SelectedItem as ResultRow);
    }

    private void IssueFilter_Changed(object sender, RoutedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Issues));
        if (!_refreshingIssues && IsLoaded) { RefreshIssues(); QueueLayoutSave(); }
    }

    private void ResetIssueFilters()
    {
        _refreshingIssues = true;
        try
        {
            IssueOnlyErrors.IsChecked = false;
            IssueSearch.Clear();
            IssueList.UnselectAll();
            _showIssueDetails = false;
        }
        finally { _refreshingIssues = false; }
        RefreshIssues();
    }

    private void CopyIssue() => CopyResult(IssueList.SelectedItem as ResultRow);
    private void CopyIssue_Click(object sender, RoutedEventArgs e) => CopyIssue();
    private void ResetIssues_Click(object sender, RoutedEventArgs e) => ResetIssueFilters();
    private void ClearIssueSearch_Click(object sender, RoutedEventArgs e) { IssueSearch.Clear(); IssueSearch.Focus(); }
    private void LocateIssueButtonAction()
    {
        if (IssueList.SelectedItem is ResultRow row) LocateDiagnostic(row);
    }
    private void LocateIssue_Click(object sender, RoutedEventArgs e) => LocateIssueButtonAction();
    private void IssueSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) ClearIssueSearch_Click(sender, e);
        else if (e.Key == Key.Enter) LocateIssueButtonAction();
        else return;
        e.Handled = true;
    }
    private void IssueList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        LocateIssueButtonAction();
        e.Handled = true;
    }
}
