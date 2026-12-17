using System.Windows;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private enum NoticeKind { None, Issues, Paused, Failed }
    private NoticeKind _notice;
    private ExecutionStep? _noticeStep;
    private long _lastFailedSequence;

    private void Notice(NoticeKind kind, string message, string action, ExecutionStep? step = null)
    {
        _notice = kind;
        _noticeStep = step;
        DiagnosticNoticeText.Text = message.ReplaceLineEndings(" ");
        DiagnosticNoticeText.SetResourceReference(ForegroundProperty,
            kind == NoticeKind.Paused ? "CompileDirtyBorderBrush" : "LogErrorBrush");
        ViewDiagnosticNotice.Content = action;
        DiagnosticNotice.Visibility = Visibility.Visible;
    }

    private void ClearNotice(NoticeKind kind)
    {
        if (_notice != kind) return;
        _notice = NoticeKind.None;
        _noticeStep = null;
        DiagnosticNotice.Visibility = Visibility.Collapsed;
    }

    private void OfferIssueDetails()
    {
        var errors = _issues.Where(i => i.Severity == GraphValidationSeverity.Error).ToArray();
        if (errors.Length == 0) { ClearNotice(NoticeKind.Issues); return; }
        Notice(NoticeKind.Issues, $"{_issueSource} · {errors.Length} 个错误    {errors[0].Message}", "查看问题");
    }

    private void ReportTraceFailures()
    {
        var step = _steps.LastOrDefault(s => s.State == StepState.Failed && s.Sequence > _lastFailedSequence);
        if (step is null) return;
        _lastFailedSequence = step.Sequence;
        if (_notice == NoticeKind.Paused) return;
        Notice(NoticeKind.Failed, $"运行 #{step.RunId} · 第 {step.RunStep} 步失败    {step.Number} {step.Title}    {step.Message}",
            "查看失败步骤", step);
    }

    private void DismissNotice_Click(object sender, RoutedEventArgs e) => ClearNotice(_notice);

    private void ViewNotice_Click(object sender, RoutedEventArgs e)
    {
        var kind = _notice;
        var step = _noticeStep;
        ClearNotice(kind);
        if (kind == NoticeKind.Issues)
        {
            OpenDrawer(Drawer.Issues, peek: true);
            ResetIssueFilters();
            if (IssueList.SelectedItem is ResultRow first) LocateDiagnostic(first);
        }
        else
        {
            OpenDrawer(Drawer.Trace, peek: true);
            PumpJournal();
            if (kind == NoticeKind.Paused && _lastPause is { } paused) SelectPausedStep(paused);
            else if (step is not null)
            {
                _chosenRun = step.RunId;
                ResetDiagnosticFilters(keepRun: true);
                if (DiagnosticsList.Items.OfType<ResultRow>().FirstOrDefault(r => r.Step?.Sequence == step.Sequence) is { } row)
                    SelectTraceRow(row);
                else SetStatus("这一步已超出记录上限，可在日志中查看错误。");
            }
        }
    }

    private void SelectPausedStep(DebugLocation paused)
    {
        var step = _steps.LastOrDefault(s => s.State == StepState.Paused &&
            s.NodeId == paused.NodeId && s.GraphId == paused.GraphId);
        if (step is null) return;
        _chosenRun = step.RunId == _steps.Max(s => s.RunId) ? LatestRun : step.RunId;
        ResetDiagnosticFilters(keepRun: true);
        if (DiagnosticsList.Items.OfType<ResultRow>().FirstOrDefault(r => r.Step?.Sequence == step.Sequence) is { } row)
            SelectTraceRow(row);
    }
}
