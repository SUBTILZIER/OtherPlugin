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
    private sealed record Entry(ContentAssetViewModel Script, string Path);
    private GraphWorkspaceReadModel? _model;
    private readonly System.Diagnostics.Stopwatch _watch = new();
    private readonly ExecutionJournal _journal = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private CancellationTokenSource? _cancel;
    private bool _closeAfterRun;
    private long _version;

    private readonly IReadOnlySet<string>? _allowedIds;

    internal RunnerWindow(IReadOnlySet<string>? allowedIds = null, string? preferredId = null)
    {
        _allowedIds = allowedIds;
        InitializeComponent();
        Icon = WindowIconHelper.AppIcon;
        _journal.Limit = new AppSettingsService().Load().TraceLimit;
        var ui = new WpfRuntimeUiAdapter(this);
        _python.SetNotificationSink(ui);
        _executor = new GraphRuntimeExecutor(new RuntimeAdapters(_python, ui), NodeRegistry.CreateDefault()) { Journal = _journal };
        LoadScripts(preferredId);
        _timer.Tick += (_, _) => RefreshTrace();
        Closed += (_, _) => { _timer.Stop(); _python.Dispose(); };
    }

    internal void EnableSwitchToEditor(Action open)
    {
        SwitchToEditor.Visibility = Visibility.Visible;
        SwitchToEditor.Click += (_, _) => { if (_cancel is null) open(); };
    }

    private void SetState(string text, string role)
    {
        Status.Text = text;
        StateMark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, role);
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_cancel is null) LoadScripts();
    }

    private void LoadScripts(string? preferredId = null)
    {
        string? selected = preferredId ?? (Scripts.SelectedItem as Entry)?.Script.Id;
        RunOnce.IsEnabled = false;
        Scripts.ItemsSource = null;
        _model = null;
        Elapsed.Text = "";
        _journal.Clear();
        try
        {
            var assets = new GraphLibraryService().LoadContentLibrary().ToArray();
            var index = new ContentBrowserIndex(assets);
            var entries = assets.Where(a => a.Kind == ContentAssetKind.Script && !a.IsPractice &&
                    (_allowedIds == null || _allowedIds.Contains(a.Id)))
                .Select(a => new Entry(a, index.GetContentAssetPath(a).Replace("/", "  /  ")))
                .OrderBy(a => a.Path, StringComparer.CurrentCultureIgnoreCase).ToArray();
            _model = GraphWorkspaceReadModel.Create(assets);
            ScriptCount.Text = $"可用脚本   {entries.Length}";
            Scripts.ItemsSource = entries;
            Scripts.IsEnabled = entries.Length > 0;
            if (entries.Length == 0)
            {
                SetState("暂无可运行的脚本", "EditorMutedTextBrush");
                Details.Text = "请在编辑器中保存脚本，然后刷新此列表。手动运行不要求开启快捷键响应。";
                Footer.Text = "不读取恢复草稿";
                return;
            }
            // Do not silently select a different action after a reload removes
            // the item a user was about to run.
            var target = entries.FirstOrDefault(x => x.Script.Id == selected);
            if (target == null && (selected != null || entries.Length != 1))
            {
                SetState(selected == null ? "请选择脚本" : "当前脚本未保存或已移除", "CompileDirtyBorderBrush");
                Details.Text = "从上方列表选择要运行的已保存版本。";
                Footer.Text = "等待选择";
                Scripts.SelectedIndex = -1;
                return;
            }
            Scripts.SelectedItem = target ?? entries[0];
        }
        catch (Exception ex)
        {
            SetState("读取脚本失败", "LogErrorBrush");
            Details.Text = ex.Message;
            Footer.Text = "检查资产库后刷新";
            ScriptCount.Text = "";
        }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_cancel is not null) return;
        if (Scripts.SelectedItem is not Entry entry)
        {
            RunOnce.IsEnabled = false;
            return;
        }
        var asset = entry.Script;
        SetState("准备就绪", "AccentBrush");
        Elapsed.Text = "";
        Footer.Text = "点击后将执行主事件图中的实际动作";
        Details.Text = $"{entry.Path}\n{asset.EventGraphs.Count} 个事件图  ·  {asset.Functions.Count} 个函数";
        Details.ScrollToHome();
        RunOnce.IsEnabled = true;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_cancel is not null || _model is null || Scripts.SelectedItem is not Entry entry) return;
        var asset = entry.Script;
        using var cts = new CancellationTokenSource();
        _cancel = cts;
        SwitchToEditor.IsEnabled = Scripts.IsEnabled = RefreshButton.IsEnabled = false;
        Stop.IsEnabled = true;
        _journal.Clear();
        _watch.Restart();
        Footer.Text = "Esc 停止运行";
        Elapsed.Text = "0.00 s";
        Stop.Visibility = Visibility.Visible;
        RunOnce.Visibility = Visibility.Collapsed;
        SetState("正在检查脚本…", "AccentBrush");
        Details.Text = "";
        try
        {
            var build = ScriptBuild.Prepare(_model, asset.Id);
            if (!build.Success || build.ReadModel is null)
            {
                SetState("依赖编译失败", "LogErrorBrush");
                Details.Text = string.Join("\n", build.Issues.Take(12).Select(i => i.Message));
                return;
            }
            var check = new GraphExecutionPreflightService().Prepare(build.ReadModel, asset.Id);
            if (!check.Success)
            {
                SetState("执行前检查失败", "LogErrorBrush");
                Details.Text = string.Join("\n", check.Issues.Take(12).Select(i => i.Message));
                return;
            }
            if (check.Reachability.RequiresPython &&
                !await _python.EnsureReadyAsync(new Progress<string>(m => { if (_cancel == cts) Status.Text = m; }), cts.Token))
            {
                SetState("识别环境未就绪", "LogErrorBrush");
                return;
            }
            SetState($"运行中  ·  {asset.Name}", "NodeActionBrush");
            _timer.Start();
            var result = await Task.Run(() => _executor.Execute(check.MainPlan!, Environment.CurrentDirectory,
                check.AssetLibrary!, cts.Token), cts.Token);
            SetState(result.Message, result.Success ? "NodeEntryBrush" : "LogErrorBrush");
        }
        catch (OperationCanceledException) { SetState("已停止。", "CompileDirtyBorderBrush"); }
        catch (Exception ex)
        {
            SetState("运行失败", "LogErrorBrush");
            RefreshTrace();
            Details.Text = ex.Message + Environment.NewLine + Details.Text;
        }
        finally
        {
            _timer.Stop();
            _watch.Stop();
            RefreshTrace();
            _cancel = null;
            SwitchToEditor.IsEnabled = Scripts.IsEnabled = RefreshButton.IsEnabled = true;
            int count = _journal.Snapshot().Length;
            Footer.Text = count == 0 ? "未执行任何步骤" : $"共 {count + _journal.Dropped} 步  ·  {(count > 20 ? "显示最近 20 步  ·  " : "")}按执行顺序";
            Stop.Visibility = Visibility.Collapsed;
            RunOnce.Visibility = Visibility.Visible;
            if (_closeAfterRun) _ = Dispatcher.BeginInvoke(Close);
        }
    }

    private void RefreshTrace()
    {
        Elapsed.Text = $"{_watch.Elapsed.TotalSeconds:0.00} s";
        var version = _journal.Version;
        if (_version == version) return;
        _version = version;
        var steps = _journal.Snapshot();
        if (steps.Length == 0) return;
        Details.Text = string.Join("\n", steps.TakeLast(20)
            .Select(s => $"{s.RunStep}.  {s.Number}  {s.Title}   ·   {(s.State == StepState.Running
                ? "执行中" : $"{s.Message}   [{s.Duration.TotalMilliseconds:0.##} ms]")}"));
        Details.ScrollToEnd();
        if (_watch.IsRunning) Footer.Text = $"已记录 {steps.Length + _journal.Dropped} 步  ·  Esc 停止";
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => RequestStop();

    private void RequestStop()
    {
        if (_cancel is null || _cancel.IsCancellationRequested) return;
        SetState("正在停止…", "CompileDirtyBorderBrush");
        Stop.IsEnabled = false;
        _cancel.Cancel();
    }

    private void OnKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _cancel is null) return;
        RequestStop();
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_cancel is null) return;
        e.Cancel = true;
        _closeAfterRun = true;
        RequestStop();
    }

    internal void EmergencyStop()
    {
        try { _cancel?.Cancel(); } catch (ObjectDisposedException) { }
        _python.TerminateAllProcessesImmediately();
        _executor.ReleaseInputsForShutdown();
    }
}
