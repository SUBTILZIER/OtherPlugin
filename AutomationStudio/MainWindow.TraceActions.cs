using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private const long FixedRun = -2;
    private ExecutionStep[] _fixedTrace = [];
    private Dictionary<string, (string Name, string AssetId)> _fixedLocations = [];
    private long _fixedDropped;
    private bool _exportBusy;
    private bool ShowingSnapshot => _chosenRun == FixedRun && _fixedTrace.Length != 0;

    private void PinRun_Click(object sender, RoutedEventArgs e)
    {
        if (ShowingSnapshot)
        {
            ForgetSnapshot();
            ResetDiagnosticFilters();
            SetStatus("已取消固定快照，恢复跟随最新一次运行。");
            return;
        }

        long id = _chosenRun == LatestRun ? _steps.MaxBy(s => s.RunId)?.RunId ?? 0 : _chosenRun;
        if (id <= 0) return;
        // Snapshot only the rows present now, not subsequent mutations or the current filter.
        var snapshot = _steps.Where(s => s.RunId == id).ToArray();
        if (snapshot.Length == 0) return;
        _fixedTrace = snapshot;
        _fixedDropped = snapshot[0].RunStep - 1;
        _fixedLocations = DiagnosticAssets().SelectMany(a => a.EventGraphs.Concat(a.Functions)
                .Select(g => (g.Id, Name: a.Name + " / " + g.Name, aId: a.Id)))
            .GroupBy(p => p.Id).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => (g.First().Name, g.First().aId));
        _chosenRun = FixedRun;
        RefreshDiagnostics();
        SetStatus($"已固定 #{id} 的 {_fixedTrace.Length} 步。回到最新后可在批次列表中重新查看快照。");
    }

    private void ForgetSnapshot()
    {
        _fixedTrace = [];
        _traceRows = [];
        _fixedLocations.Clear();
        _fixedDropped = 0;
    }

    private void UpdateTraceActions(long run, ExecutionStep[] batch)
    {
        bool frozen = ShowingSnapshot;
        PinRunButton.Content = frozen ? "取消固定" : _fixedTrace.Length == 0 ? "固定本次" : "替换快照";
        PinRunButton.CommandParameter = FindResource(frozen ? "Glyph.Pin" : "Glyph.PinTilted");
        Selector.SetIsSelected(PinRunButton, frozen);
        PinRunButton.IsEnabled = run != EveryRun && batch.Length > 0;
        PinRunButton.ToolTip = frozen ? "取消快照，跟随最新一次运行"
            : run == EveryRun ? "先选择一个运行批次"
            : "固定当前批次已有的全部步骤，不受筛选或后续执行影响。仅本次会话保留一份快照。";
    }

    private void TraceActions_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            Style = (Style)FindResource("DarkContextMenuStyle"),
            PlacementTarget = TraceActionsButton, Placement = PlacementMode.Bottom,
        };
        void Add(string text, Action action, bool enabled, string key = "")
        {
            var item = new MenuItem { Header = text, InputGestureText = key, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("复制当前详情", CopyDiagnostic, DiagnosticsList.SelectedItem is ResultRow, "Ctrl+C");
        if (Showing(Drawer.Trace))
        {
            if (!PinRunButton.IsVisible)
                Add(PinRunButton.Content.ToString()!, () => PinRun_Click(this, new RoutedEventArgs()), PinRunButton.IsEnabled);
            if (!LatestTraceButton.IsVisible)
                Add("回到最新", () => ResetDiagnosticFilters(), true);
            if (!ClearTraceButton.IsVisible)
                Add("清空运行记录", () => ClearTrace_Click(this, new RoutedEventArgs()), ClearTraceButton.IsEnabled);
            Add("跳到本批首个异常", JumpToAlert, DiagnosticsList.Items.Count > 0 || DiagnosticSearch.Text.Length > 0);
            menu.Items.Add(new Separator());
            bool canExport = !_exportBusy && DiagnosticsList.Items.Count > 0;
            Add("导出筛选结果为 CSV…", () => ExportTrace(true), canExport);
            Add("导出筛选结果为 JSON…", () => ExportTrace(false), canExport);
        }
        menu.IsOpen = true;
    }

    private void CopyDiagnostic()
    {
        CopyResult(DiagnosticsList.SelectedItem as ResultRow);
    }

    private void CopyResult(ResultRow? row)
    {
        if (row is null) return;
        try
        {
            System.Windows.Clipboard.SetText(row.Hint);
            SetStatus("已复制所选记录的详情。");
        }
        catch (Exception ex) { SetStatus("写入剪贴板失败：" + ex.Message); }
    }

    private void JumpToAlert()
    {
        DiagnosticSearch.Clear();
        var first = DiagnosticsList.Items.OfType<ResultRow>().FirstOrDefault(row => row.Step?.State is
            StepState.Failed or StepState.Cancelled or StepState.Handled or StepState.Warning);
        if (first is null) { SetStatus("当前批次保留的步骤中没有异常。"); return; }
        SelectTraceRow(first);
    }

    private void SelectTraceRow(ResultRow row)
    {
        _pinnedRow = row.Id;
        DiagnosticsList.SelectedItem = row;
        DiagnosticsList.ScrollIntoView(row);
        ShowDiagnosticDetails(row);
    }

    private async void ExportTrace(bool csv)
    {
        if (_exportBusy || !Showing(Drawer.Trace)) return;
        // Freeze what the user sees before opening a modal file picker (the journal can still advance).
        var rows = DiagnosticsList.Items.OfType<ResultRow>().Where(r => r.Step is not null).ToArray();
        if (rows.Length == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"导出当前筛选结果 · {rows.Length} 步",
            Filter = csv ? "CSV 表格|*.csv" : "JSON 记录|*.json",
            DefaultExt = csv ? ".csv" : ".json",
            FileName = $"节点喵-运行记录-{DateTime.Now:yyyyMMdd-HHmmss}",
        };
        _exportBusy = true;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            string path = dialog.FileName;
            await Task.Run(() => TraceExport.Write(path, csv, rows.Select(r =>
                TraceEntry.From(r.Step!, r.Location, r.Status)).ToArray()));
            SetStatus($"已导出 {rows.Length} 步：{path}");
        }
        catch (Exception ex) { SetStatus("导出运行记录失败：" + ex.Message); }
        finally { _exportBusy = false; }
    }
}
