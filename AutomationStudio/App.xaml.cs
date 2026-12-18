using System.Windows;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class App : System.Windows.Application
{
    private SingleInstanceCoordinator? _singleInstanceCoordinator;
    private CrashReporter? _crashReporter;
    private bool _activationPending;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!ReleaseTestOptions.TryParse(e.Args, out ReleaseTestOptions releaseOptions, out string optionError))
        {
            Console.Error.WriteLine(optionError);
            Shutdown(64);
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(releaseOptions.TestRoot))
                ApplicationPaths.ConfigureReleaseTestRoot(releaseOptions.TestRoot);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Shutdown(65);
            return;
        }

        if (releaseOptions.IsSelfTest)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                int exitCode = await ReleaseSelfTestRunner.RunAsync(releaseOptions, CancellationToken.None);
                Shutdown(exitCode);
            });
            return;
        }

        bool shutdownForUpdate = e.Args.Any(argument =>
            string.Equals(argument, "--shutdown-for-update", StringComparison.OrdinalIgnoreCase));
        bool openRunner = e.Args.Any(arg => arg.Equals("--runner", StringComparison.OrdinalIgnoreCase));
        _singleInstanceCoordinator = new SingleInstanceCoordinator();
        if (!_singleInstanceCoordinator.TryBecomePrimary())
        {
            bool signaled = _singleInstanceCoordinator.SignalPrimary(
                shutdownForUpdate ? SingleInstanceCommand.ShutdownForUpdate :
                openRunner ? SingleInstanceCommand.OpenRunner : SingleInstanceCommand.Activate);
            _singleInstanceCoordinator.Dispose();
            _singleInstanceCoordinator = null;
            Shutdown(signaled ? 0 : 2);
            return;
        }

        if (shutdownForUpdate)
        {
            _singleInstanceCoordinator.Dispose();
            _singleInstanceCoordinator = null;
            Shutdown(0);
            return;
        }

        _singleInstanceCoordinator.ActivationRequested += OnActivationRequested;
        _singleInstanceCoordinator.RunnerRequested += OnRunnerRequested;
        _singleInstanceCoordinator.ShutdownForUpdateRequested += OnShutdownForUpdateRequested;
        base.OnStartup(e);
        _crashReporter = new CrashReporter(this, HandleFatalDispatcherException);
        RuntimeFileMaintenance.Start();

        if (openRunner)
        {
            AppThemeService.Apply(new AppSettingsService().Load());
            var runner = new Controls.RunnerWindow();
            runner.EnableSwitchToEditor(() =>
            {
                if (MainWindow != runner || RuntimeShutdownGate.IsShutdownStarted) return;
                var editor = new MainWindow();
                MainWindow = editor;
                RuntimeEmergencyCleanup.Register(editor.EmergencyStopRuntimeWithoutUi);
                editor.Show();
                runner.Close();
            });
            MainWindow = runner;
            RuntimeEmergencyCleanup.Register(runner.EmergencyStop);
            runner.Show();
            return;
        }

        if (MainWindow == null)
        {
            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            RuntimeEmergencyCleanup.Register(mainWindow.EmergencyStopRuntimeWithoutUi);
            mainWindow.Show();
        }

        if (_activationPending)
        {
            _activationPending = false;
            ActivatePrimaryWindow();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        RuntimeShutdownGate.BeginShutdown();
        if (MainWindow is MainWindow mainWindow)
            mainWindow.EmergencyStopRuntimeForApplicationExit();
        if (MainWindow is Controls.RunnerWindow runner) runner.EmergencyStop();
        PythonEnvironmentService.Shared.Dispose();

        _crashReporter?.Dispose();
        _crashReporter = null;

        if (_singleInstanceCoordinator is not null)
        {
            _singleInstanceCoordinator.ActivationRequested -= OnActivationRequested;
            _singleInstanceCoordinator.RunnerRequested -= OnRunnerRequested;
            _singleInstanceCoordinator.ShutdownForUpdateRequested -= OnShutdownForUpdateRequested;
            _singleInstanceCoordinator.Dispose();
            _singleInstanceCoordinator = null;
        }

        Logging.Logger.FinishFileWrites(TimeSpan.FromSeconds(1));
        base.OnExit(e);
    }

    private void HandleFatalDispatcherException(Exception exception, string? reportPath)
    {
        RuntimeShutdownGate.BeginShutdown();
        if (MainWindow is MainWindow mainWindow)
            mainWindow.EmergencyStopRuntimeForApplicationExit();
        else
            PythonEnvironmentService.Shared.TerminateAllProcessesImmediately();

        string reportHint = string.IsNullOrWhiteSpace(reportPath)
            ? "崩溃报告写入失败。"
            : $"崩溃报告：{reportPath}";
        try
        {
            ThemedDialog.Show(
                MainWindow,
                $"程序遇到无法恢复的错误，即将退出。\n\n{exception.Message}\n\n{reportHint}",
                $"{AppBrand.Name} 已停止运行",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            Shutdown(-1);
        }
    }

    private void OnActivationRequested()
    {
        Dispatcher.BeginInvoke(ActivatePrimaryWindow);
    }

    private void OnRunnerRequested()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (RuntimeShutdownGate.IsShutdownStarted) return;
            if (MainWindow is MainWindow editor) editor.ShowSavedRunner();
            else ActivatePrimaryWindow();
        });
    }

    private void OnShutdownForUpdateRequested()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (MainWindow is MainWindow mainWindow)
                mainWindow.RequestShutdownForUpdate();
            else
                Shutdown(0);
        });
    }

    private void ActivatePrimaryWindow()
    {
        if (MainWindow is MainWindow mainWindow)
        {
            mainWindow.ActivateFromSecondInstance();
            return;
        }

        if (MainWindow is Controls.RunnerWindow runner)
        {
            if (runner.WindowState == WindowState.Minimized) runner.WindowState = WindowState.Normal;
            runner.Activate();
            return;
        }
        _activationPending = true;
    }
}
