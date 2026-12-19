using System.Windows;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Interaction;

internal sealed class HotkeyCaptureCoordinator
{
    private readonly Window _defaultOwner;
    private readonly ScriptHotkeyService _hotkeyService;
    private readonly Func<bool> _isExecutionActive;
    private readonly Action<string> _setStatus;

    public HotkeyCaptureCoordinator(
        Window defaultOwner,
        ScriptHotkeyService hotkeyService,
        Func<bool> isExecutionActive,
        Action<string> setStatus)
    {
        _defaultOwner = defaultOwner;
        _hotkeyService = hotkeyService;
        _isExecutionActive = isExecutionActive;
        _setStatus = setStatus;
    }

    public ScriptHotkeySettings? Capture(Window? owner, bool keyboardOnly = false)
    {
        owner ??= _defaultOwner;
        if (_isExecutionActive())
        {
            const string message = "脚本运行期间不能捕获热键。请先停止全部运行任务。";
            _setStatus(message);
            ThemedDialog.Show(owner, message, "无法修改热键", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        using var suspension = _hotkeyService.SuspendTriggers();
        var window = new ScriptHotkeyCaptureWindow(owner, keyboardOnly);
        var result = window.ShowDialog() == true ? window.Result : null;
        if (!keyboardOnly)
            _setStatus(result == null ? "已取消热键录入。" : $"已录入 {result.DisplayKey()}，请保存全部后使用。");
        return result;
    }

    internal string? Test(Window? owner, ScriptRunEdit draft)
    {
        if (_isExecutionActive()) return "请先停止运行再试按。";
        var settings = new ScriptRunSettings();
        if (draft.CheckHotkeys(settings, true) is { } issue) return issue.Message;
        if (!settings.StartHotkey.IsConfigured && !settings.StopHotkey.IsConfigured) return "请先设置启动键或终止键。";
        using var suspension = _hotkeyService.SuspendTriggers();
        new ScriptHotkeyCaptureWindow(owner ?? _defaultOwner, test: settings).ShowDialog();
        return null;
    }
}
