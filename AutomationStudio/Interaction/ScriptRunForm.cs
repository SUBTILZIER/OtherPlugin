using System.Windows;
using System.Windows.Controls;
using AutomationStudioWpf.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Interaction;

// Order of the first eight fields matches the shared form's text inputs.
internal enum RunField { Count, Hours, Minutes, Seconds, StartCount, StartWindow, StopCount, StopWindow, Start, Stop, Mode }
internal sealed record RunProblem(RunField Field, string Message);

/// <summary>Unpublished UI edits. Retain the literal text (including an invalid
/// partial edit) across a panel swap, without changing the running configuration.</summary>
internal sealed record HotkeyEdit(ScriptHotkeyInputKind Kind, string Key, string Count, string Milliseconds)
{
    public static HotkeyEdit From(ScriptHotkeySettings hotkey) =>
        new(hotkey.InputKind, hotkey.Key, hotkey.PressCount.ToString(), hotkey.TriggerWindowMs.ToString());

    internal ScriptHotkeySettings Read()
    {
        var key = new ScriptHotkeySettings
        {
            InputKind = Kind, Key = Key,
            PressCount = int.TryParse(Count, out int count) ? count : 0,
            TriggerWindowMs = int.TryParse(Milliseconds, out int ms) ? ms : 0
        };
        key.NormalizeUnused();
        return key;
    }

    public void CopyKey(ScriptHotkeySettings target)
    {
        target.Key = Key;
        target.InputKind = Kind;
    }
}

internal sealed record ScriptRunEdit(ScriptLoopMode Mode, string Count, string Hours, string Minutes, string Seconds,
    bool PreventDuplicate, HotkeyEdit Start, HotkeyEdit Stop)
{
    public static ScriptRunEdit From(ScriptRunSettings settings) => new(
        settings.LoopMode, settings.LoopCount.ToString(), settings.DurationHours.ToString(),
        settings.DurationMinutes.ToString(), settings.DurationSeconds.ToString(), settings.PreventDuplicateRun,
        HotkeyEdit.From(settings.StartHotkey), HotkeyEdit.From(settings.StopHotkey));

    // Validate before normalizing. Empty, fractional or out-of-bounds values
    // must not silently turn into a different repeat count or time window.
    public string? Validate(ScriptRunSettings current, out ScriptRunSettings proposed, bool hotkeysEnabled = true) =>
        Inspect(current, out proposed, hotkeysEnabled)?.Message;

    internal RunProblem? Inspect(ScriptRunSettings current, out ScriptRunSettings proposed, bool hotkeysEnabled)
    {
        proposed = current.Clone();
        if (!Enum.IsDefined(Mode)) return new(RunField.Mode, "请选择有效的运行方式。");
        proposed.LoopMode = Mode;
        proposed.PreventDuplicateRun = PreventDuplicate;
        if (Mode == ScriptLoopMode.Count)
        {
            if (!int.TryParse(Count, out int count) || count <= 0) return new(RunField.Count, "循环次数需为正整数。");
            proposed.LoopCount = count;
        }
        if (Mode == ScriptLoopMode.Duration)
        {
            if (!int.TryParse(Hours, out int hours) || hours is < 0 or > 999) return new(RunField.Hours, "小时需为 0～999 的整数。");
            if (!int.TryParse(Minutes, out int minutes) || minutes is < 0 or > 59) return new(RunField.Minutes, "分钟需为 0～59 的整数。");
            if (!int.TryParse(Seconds, out int seconds) || seconds is < 0 or > 59) return new(RunField.Seconds, "秒数需为 0～59 的整数。");
            if (hours + minutes + seconds == 0) return new(RunField.Seconds, "运行时长需大于 0 秒。");
            proposed.DurationHours = hours;
            proposed.DurationMinutes = minutes;
            proposed.DurationSeconds = seconds;
        }
        if (CheckHotkeys(proposed, hotkeysEnabled) is { } issue) return issue;
        proposed.Normalize();
        return null;
    }

    internal RunProblem? CheckHotkeys(ScriptRunSettings proposed, bool hotkeysEnabled)
    {
        proposed.LoopMode = Mode;
        proposed.StartHotkey = Start.Read();
        proposed.StopHotkey = Stop.Read();
        return CheckBindings(proposed, hotkeysEnabled);
    }

    internal static RunProblem? CheckBindings(ScriptRunSettings proposed, bool hotkeysEnabled)
    {
        if (ValidateKey(proposed.StartHotkey, true) is { } startError) return startError;
        if (ValidateKey(proposed.StopHotkey, false) is { } stopError) return stopError;
        if (hotkeysEnabled && proposed.RequiresStopHotkey) return new(RunField.Stop, "持续运行并绑定启动热键时，还需设置终止热键。");
        if (hotkeysEnabled && ScriptHotkeyService.SameHotkey(proposed.StartHotkey, proposed.StopHotkey))
            return new(RunField.Stop, "终止键须独占，与启动键不能共用，即使连按次数不同。");
        return null;
    }

    internal static RunProblem? ValidateKey(ScriptHotkeySettings key, bool start) => ValidateKey(key, start, out _);

    internal static RunProblem? ValidateKey(ScriptHotkeySettings key, bool start, out HotkeyAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(key.Key)) return null;
        string label = start ? "启动" : "终止";
        if (!key.ValidCount)
            return new(start ? RunField.StartCount : RunField.StopCount,
                $"{label}热键的按下次数需为 1～{ScriptHotkeySettings.MaximumPressCount} 次。");
        if (!key.ValidWindow)
            return new(start ? RunField.StartWindow : RunField.StopWindow,
                $"{label}热键的时间窗需为 {ScriptHotkeySettings.MinimumWindowMs}～{ScriptHotkeySettings.MaximumWindowMs} 毫秒的整数。");
        address = HotkeyAddress.Resolve(key);
        if (address == null)
            return new(start ? RunField.Start : RunField.Stop, $"{label}热键「{key.Key}」无效，请重新设置。");
        return null;
    }
}

/// <summary>Shared by the docked inspector, asset overview and modal window.</summary>
internal sealed class ScriptRunForm
{
    private readonly ScriptRunSettings _keys;
    private readonly RadioButton _count, _untilStop, _duration;
    private readonly CheckBox _prevent;
    private readonly TextBox[] _inputs;
    private readonly TextBlock _startLabel, _stopLabel;
    private bool _loading;
    public event Action<ScriptRunEdit>? Edited;

    internal static UIElement KeyHeader(TextBlock caption, Action? test)
    {
        if (test == null) return caption;
        var header = new System.Windows.Controls.DockPanel { Margin = caption.Margin };
        caption.Margin = new Thickness(0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var button = new System.Windows.Controls.Button
        {
            Content = "试按", MinWidth = 52, Padding = new Thickness(7, 3, 7, 3),
            ToolTip = "在本窗口检查按键和连按次数，不保存、不运行脚本"
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "PlainAction");
        System.Windows.Automation.AutomationProperties.SetName(button, "试按快捷键");
        button.Click += (_, _) => test();
        System.Windows.Controls.DockPanel.SetDock(button, System.Windows.Controls.Dock.Right);
        header.Children.Add(button);
        header.Children.Add(caption);
        return header;
    }

    internal ScriptRunForm(ScriptRunSettings keys, RadioButton count, RadioButton untilStop, RadioButton duration,
        CheckBox prevent, TextBlock startLabel, TextBlock stopLabel, TextBox countInput, TextBox hours, TextBox minutes,
        TextBox seconds, TextBox startCount, TextBox startMs, TextBox stopCount, TextBox stopMs)
    {
        (_keys, _count, _untilStop, _duration, _prevent, _startLabel, _stopLabel) =
            (keys, count, untilStop, duration, prevent, startLabel, stopLabel);
        _inputs = [countInput, hours, minutes, seconds, startCount, startMs, stopCount, stopMs];
        string[] labels = ["循环次数", "小时", "分钟", "秒", "启动按下次数", "启动时间窗", "终止按下次数", "终止时间窗"];
        for (int i = 0; i < _inputs.Length; i++)
        {
            System.Windows.Automation.AutomationProperties.SetName(_inputs[i], labels[i]);
            _inputs[i].TextChanged += (_, _) => NotifyChanged();
        }

        // Each row owns a different StackPanel, so WPF's default grouping is
        // insufficient. Never group controls in different tabs/windows together.
        string group = "run_" + Guid.NewGuid().ToString("N");
        foreach (var radio in new[] { count, untilStop, duration })
        {
            radio.GroupName = group;
            radio.Checked += (_, _) =>
            {
                countInput.IsEnabled = count.IsChecked == true;
                hours.IsEnabled = minutes.IsEnabled = seconds.IsEnabled = duration.IsChecked == true;
                NotifyChanged();
            };
        }
        prevent.Checked += (_, _) => NotifyChanged();
        prevent.Unchecked += (_, _) => NotifyChanged();
    }

    public ScriptRunEdit Read() => new(_untilStop.IsChecked == true ? ScriptLoopMode.UntilStopped :
            _duration.IsChecked == true ? ScriptLoopMode.Duration : ScriptLoopMode.Count,
        _inputs[0].Text, _inputs[1].Text, _inputs[2].Text, _inputs[3].Text, _prevent.IsChecked == true,
        new(_keys.StartHotkey.InputKind, _keys.StartHotkey.Key, _inputs[4].Text, _inputs[5].Text),
        new(_keys.StopHotkey.InputKind, _keys.StopHotkey.Key, _inputs[6].Text, _inputs[7].Text));

    private TextBox? _errorInput;

    internal void Highlight(RunProblem? problem, bool reveal = false)
    {
        int index = problem == null ? -1 : (int)problem.Field;
        var box = index >= 0 && index < _inputs.Length ? _inputs[index] : null;
        if (box != _errorInput)
        {
            _errorInput?.ClearValue(System.Windows.Controls.Control.BorderBrushProperty);
            box?.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "ValidationErrorBrush");
            _errorInput = box;
        }
        if (!reveal || box == null) return;
        for (DependencyObject? p = box; p != null; p = LogicalTreeHelper.GetParent(p))
            if (p is Expander section) section.IsExpanded = true;
        box.BringIntoView();
        box.Focus();
        box.SelectAll();
    }

    public void NotifyChanged()
    {
        if (!_loading) Edited?.Invoke(Read());
    }

    public void Load(ScriptRunEdit data)
    {
        _loading = true;
        try
        {
            _count.IsChecked = data.Mode == ScriptLoopMode.Count;
            _untilStop.IsChecked = data.Mode == ScriptLoopMode.UntilStopped;
            _duration.IsChecked = data.Mode == ScriptLoopMode.Duration;
            _prevent.IsChecked = data.PreventDuplicate;
            string[] values = [data.Count, data.Hours, data.Minutes, data.Seconds,
                data.Start.Count, data.Start.Milliseconds, data.Stop.Count, data.Stop.Milliseconds];
            for (int i = 0; i < values.Length; i++) _inputs[i].Text = values[i];

            // Buttons have captured these exact settings objects. Mutate their
            // contents rather than replacing the instances on refresh/reset.
            data.Start.CopyKey(_keys.StartHotkey);
            data.Stop.CopyKey(_keys.StopHotkey);
            _startLabel.Text = _keys.StartHotkey.DisplayKey();
            _stopLabel.Text = _keys.StopHotkey.DisplayKey();
        }
        finally { _loading = false; }
    }
}
