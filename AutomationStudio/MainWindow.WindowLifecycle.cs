using System.ComponentModel;
using System.Windows;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using WpfApplication = System.Windows.Application;
using WinFormsCursor = System.Windows.Forms.Cursor;
using WinFormsMouseButtons = System.Windows.Forms.MouseButtons;
using WinFormsNotifyIcon = System.Windows.Forms.NotifyIcon;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private bool _isReallyClosing;
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        InstallWindowPlacementHook();
        EachBank(InstallContentBrowserEnhancedInteractions);
    }

    private WinFormsNotifyIcon? _notifyIcon;
    private TrayMenuWindow? _trayMenuWindow;
    private int _exitCleanupStarted;

    private void SetupNotifyIcon()
    {
        _notifyIcon = new WinFormsNotifyIcon
        {
            Icon = WindowIconHelper.TrayIcon,
            Text = AppBrand.Name,
            Visible = true,
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinFormsMouseButtons.Left)
                RestoreFromTray();
            else if (e.Button == WinFormsMouseButtons.Right)
                ShowTrayMenu();
        };
    }

    private void ShowTrayMenu()
    {
        _trayMenuWindow?.Close();
        _trayMenuWindow = new TrayMenuWindow(RestoreFromTray, ExitApplication);
        _trayMenuWindow.Closed += (_, _) => _trayMenuWindow = null;
        _trayMenuWindow.ShowNear(WinFormsCursor.Position, this);
    }

    private void RestoreFromTray() => ActivatePrimaryWindow();

    internal void ActivateFromSecondInstance() => ActivatePrimaryWindow();

    internal void RequestShutdownForUpdate()
    {
        _isReallyClosing = true;
        Close();
        if (!_isClosing)
            _isReallyClosing = false;
    }

    private void ActivatePrimaryWindow()
    {
        _trayMenuWindow?.Close();
        _trayMenuWindow = null;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplication()
    {
        _isReallyClosing = true;
        _trayMenuWindow?.Close();
        _trayMenuWindow = null;
        Close();
        if (_isClosing)
            WpfApplication.Current.Shutdown();

        _isReallyClosing = false;
        if (_notifyIcon is not null)
            _notifyIcon.Visible = true;
    }

    private void MinimizeToTray()
    {
        _mousePickController.Stop();
        if (_notifyIcon is not null)
            _notifyIcon.Visible = true;
        Hide();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isClosing)
            return;

        if (!_isReallyClosing && _appSettings.WindowCloseAction == AppWindowCloseAction.MinimizeToTray)
        {
            e.Cancel = true;
            MinimizeToTray();
            return;
        }

        if (!CommitEditorInputs())
        {
            e.Cancel = true;
            return;
        }
        CommitInspectorAndSnapshotAllSessions();
        if (_activeEditorSession?.SurfaceContext?.Surface is { } layoutSurface)
            NotifyLayoutChanged(layoutSurface);
        LayoutSaveTimer_Tick(null, EventArgs.Empty);
        if (!HasUnsavedAssets() && !EditedPractices().Any()) ClearUnneededDraft();
        else
        {
            bool resumeMousePickOnCancel = _mousePickController.IsActive;
            if (resumeMousePickOnCancel)
                _mousePickController.Stop();

            MessageBoxResult result = ThemedDialog.ShowCustom(
                this,
                "当前工作区有未保存的修改。保存包含已关闭的编辑页和待应用的脚本设置。\n" +
                (EditedPractices().Any() ? "临时练习未另存的改动将在退出时丢失。\n" : "") +
                "选择「不保存」会放弃草稿，保留上次保存的版本。",
                "是否保存",
                MessageBoxImage.Question,
                new ThemedDialogButton("保存", MessageBoxResult.Yes, true),
                new ThemedDialogButton("不保存", MessageBoxResult.No),
                new ThemedDialogButton("取消", MessageBoxResult.Cancel));
            if (!ApplyExitDecision(result))
            {
                e.Cancel = true;
                if (resumeMousePickOnCancel) _mousePickController.Start();
                return;
            }
        }

        if (e.Cancel)
            return;

        _isReallyClosing = true;
        _isClosing = true;
        CleanupForApplicationExit();
    }

    private bool ApplyExitDecision(MessageBoxResult decision)
    {
        if (decision == MessageBoxResult.Yes) return SaveAllAssets();
        if (decision != MessageBoxResult.No) return false;
        try
        {
            _draftTimer.Stop();
            _workspacePersistenceService.Recovery.Discard();
            ShowDraftStatus("");
            return true;
        }
        catch (Exception ex)
        {
            ThemedDialog.Show(this, ex.Message, "清理草稿失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void CleanupForApplicationExit()
    {
        if (Interlocked.Exchange(ref _exitCleanupStarted, 1) != 0)
            return;

        _draftTimer.Stop();
        RuntimeShutdownGate.BeginShutdown();
        _mousePickController.Stop();
        _scriptRunManager.BeginShutdown();
        _executionController.Cancel(ExecutionStopReason.ApplicationExit);
        _pythonEnvironmentService.TerminateAllProcessesImmediately();
        _executionController.ReleaseAllInputs();
        DisposeWindowSubscriptions();
        _finalCodePreviewWindow?.Close();
        _finalCodePreviewWindow = null;
        foreach (EditorSessionViewModel session in _editorSessions.ToList())
        {
            session.DetachedWindow?.CloseFromOwner();
            session.DetachedWindow = null;
            session.Dispose();
        }
        _editorSessions.Clear();
        _mainEditorSessions.Clear();

        _mousePickController.Dispose();
        _scriptRunManager.Dispose();
        _scriptHotkeyService.Dispose();
        _pythonEnvironmentService.Dispose();
        _trayMenuWindow?.Close();
        _trayMenuWindow = null;
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            var trayIcon = _notifyIcon.Icon;
            _notifyIcon.Dispose();
            trayIcon?.Dispose();
            _notifyIcon = null;
        }
    }

    internal void EmergencyStopRuntimeForApplicationExit()
    {
        _isReallyClosing = true;
        _isClosing = true;
        CleanupForApplicationExit();
    }

    internal void EmergencyStopRuntimeWithoutUi()
    {
        RuntimeShutdownGate.BeginShutdown();
        try { _scriptRunManager.BeginShutdown(); } catch { }
        try { _executionController.CancelWithoutUi(); } catch { }
        try { _pythonEnvironmentService.TerminateAllProcessesImmediately(); } catch { }
        try { _executionController.ReleaseAllInputs(); } catch { }
        try { _mousePickController.EmergencyStopWithoutUi(); } catch { }
        try { _scriptHotkeyService.EmergencyStopWithoutUi(); } catch { }
    }
}
