using System.Windows;
using System.Windows.Controls;
using AutomationStudioWpf.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Interaction;

/// <summary>Unapplied UI edits. Retain the literal text (including an invalid
/// partial edit) across a panel swap, without changing the running configuration.</summary>
internal sealed record HotkeyEdit(ScriptHotkeyInputKind Kind, string Key, string Count, string Milliseconds)
{
    public static HotkeyEdit From(ScriptHotkeySettings hotkey) =>
        new(hotkey.InputKind, hotkey.Key, hotkey.PressCount.ToString(), hotkey.TriggerWindowMs.ToString());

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
    public string? Validate(ScriptRunSettings current, out ScriptRunSettings proposed)
    {
        proposed = current.Clone();
        if (!Enum.IsDefined(Mode)) return "请选择有效的运行方式。";
        proposed.LoopMode = Mode;
        proposed.PreventDuplicateRun = PreventDuplicate;
        if (Mode == ScriptLoopMode.Count)
        {
            if (!int.TryParse(Count, out int count) || count <= 0) return "循环次数需为正整数。";
            proposed.LoopCount = count;
        }
        if (Mode == ScriptLoopMode.Duration)
        {
            if (!int.TryParse(Hours, out int hours) || hours is < 0 or > 999) return "小时需为 0～999 的整数。";
            if (!int.TryParse(Minutes, out int minutes) || minutes is < 0 or > 59) return "分钟需为 0～59 的整数。";
            if (!int.TryParse(Seconds, out int seconds) || seconds is < 0 or > 59) return "秒数需为 0～59 的整数。";
            if (hours + minutes + seconds == 0) return "运行时长需大于 0 秒。";
            proposed.DurationHours = hours;
            proposed.DurationMinutes = minutes;
            proposed.DurationSeconds = seconds;
        }
        if (ValidateKey(Start, proposed.StartHotkey, "启动") is { } startError) return startError;
        if (ValidateKey(Stop, proposed.StopHotkey, "终止") is { } stopError) return stopError;
        if (proposed.RequiresStopHotkey) return "持续运行并绑定启动热键时，还需设置终止热键。";
        if (ScriptHotkeyService.SameHotkey(proposed.StartHotkey, proposed.StopHotkey))
            return "启动和终止请使用不同的热键。";
        proposed.Normalize();
        return null;
    }

    private static string? ValidateKey(HotkeyEdit edit, ScriptHotkeySettings key, string label)
    {
        edit.CopyKey(key);
        if (!int.TryParse(edit.Count, out int count) || count < 1) return $"{label}热键的按下次数需为正整数。";
        if (!int.TryParse(edit.Milliseconds, out int ms) || ms is < 100 or > 10000)
            return $"{label}热键的时间窗需为 100～10000 毫秒的整数。";
        key.PressCount = count;
        key.TriggerWindowMs = ms;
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
            _startLabel.Text = string.IsNullOrWhiteSpace(data.Start.Key) ? "无" : data.Start.Key;
            _stopLabel.Text = string.IsNullOrWhiteSpace(data.Stop.Key) ? "无" : data.Stop.Key;
        }
        finally { _loading = false; }
    }
}
