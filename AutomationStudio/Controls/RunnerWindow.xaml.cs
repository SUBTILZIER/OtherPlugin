using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Controls;

/// <summary>Runs committed snapshots only. No editor sessions, hooks, tray
/// registration, implicit file imports or automatic execution on launch.</summary>
public partial class RunnerWindow : Window
{
    private readonly PythonEnvironmentService _python = new();
    private readonly GraphRuntimeExecutor _executor;
    private readonly GraphWorkspaceReadModel _model;
    private readonly ExecutionJournal _journal = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private CancellationTokenSource? _cancel;
    private bool _closeAfterRun;
    private long _version;

    internal RunnerWindow()
    {
        InitializeComponent();
        Icon = WindowIconHelper.AppIcon;
        var ui = new WpfRuntimeUiAdapter(this);
        _python.SetNotificationSink(ui);
        _executor = new GraphRuntimeExecutor(new RuntimeAdapters(_python, ui), NodeRegistry.CreateDefault()) { Journal = _journal };
        var assets = new GraphLibraryService().LoadContentLibrary();
        _model = GraphWorkspaceReadModel.Create(assets);
        var scripts = assets.Where(a => a.Kind == ContentAssetKind.Script && a.IsScriptEnabled)
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Scripts.ItemsSource = scripts;
        if (scripts.Count == 0)
        {
            RunOnce.IsEnabled = false;
            Status.Text = "暂无已启用的脚本";
            Details.Text = "先在编辑器中启用脚本并保存全部，再打开运行器。";
        }
        else Scripts.SelectedIndex = 0;
        _timer.Tick += (_, _) => RefreshTrace();
        Closed += (_, _) => { _timer.Stop(); _python.Dispose(); };
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Scripts.SelectedItem is not ContentAssetViewModel asset) return;
        Status.Text = asset.Name;
        Details.Text = $"{asset.EventGraphs.Count} 个事件图 · {asset.Functions.Count} 个函数\n点击运行一次将直接执行已保存的主事件图。";
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_cancel is not null || Scripts.SelectedItem is not ContentAssetViewModel asset) return;
        using var cts = new CancellationTokenSource();
        _cancel = cts;
        Scripts.IsEnabled = false;
        Stop.Visibility = Visibility.Visible;
        RunOnce.Visibility = Visibility.Collapsed;
        Status.Text = "正在检查脚本…";
        Details.Text = "";
        try
        {
            var check = new GraphExecutionPreflightService().Prepare(_model, asset.Id);
            if (!check.Success)
            {
                Status.Text = "执行前检查失败";
                Details.Text = string.Join("\n", check.Issues.Take(12).Select(i => i.Message));
                return;
            }
            if (check.Reachability.RequiresPython &&
                !await _python.EnsureReadyAsync(new Progress<string>(m => { if (_cancel == cts) Status.Text = m; }), cts.Token))
            {
                Status.Text = "识别环境未就绪";
                return;
            }
            Status.Text = $"运行中 · {asset.Name}";
            _timer.Start();
            var result = await Task.Run(() => _executor.Execute(check.MainPlan!, Environment.CurrentDirectory,
                check.AssetLibrary!, cts.Token), cts.Token);
            Status.Text = result.Message;
        }
        catch (OperationCanceledException) { Status.Text = "已停止。"; }
        catch (Exception ex) { Status.Text = "运行失败"; Details.Text = ex.Message; }
        finally
        {
            _timer.Stop();
            RefreshTrace();
            _cancel = null;
            Scripts.IsEnabled = true;
            Stop.Visibility = Visibility.Collapsed;
            RunOnce.Visibility = Visibility.Visible;
            if (_closeAfterRun) _ = Dispatcher.BeginInvoke(Close);
        }
    }

    private void RefreshTrace()
    {
        var version = _journal.Version;
        if (_version == version) return;
        _version = version;
        var steps = _journal.Snapshot();
        if (steps.Length == 0) return;
        Details.Text = string.Join("\n", steps.Reverse().TakeWhile(s => s.RunId == steps[^1].RunId).Take(20)
            .Select(s => $"{s.Number}  {s.Title}  ·  {(s.State == StepState.Running ? "执行中" : s.Message)}"));
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cancel?.Cancel();

    private void OnKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _cancel is null) return;
        _cancel.Cancel();
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_cancel is null) return;
        e.Cancel = true;
        _closeAfterRun = true;
        _cancel.Cancel();
    }

    internal void EmergencyStop()
    {
        try { _cancel?.Cancel(); } catch (ObjectDisposedException) { }
        _python.TerminateAllProcessesImmediately();
        _executor.ReleaseAllInputs();
    }
}
