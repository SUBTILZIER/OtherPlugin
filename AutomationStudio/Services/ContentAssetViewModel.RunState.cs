using System.Text.Json.Serialization;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Services;

public sealed partial class ContentAssetViewModel
{
    // Raw text and its last validation result belong to the asset, not the visual.
    // Workspace drafts and trash serialize PendingRunEdit separately. RunSettings
    // remains the baseline for "还原参数" until the entire save succeeds.
    internal ScriptRunEdit? PendingRunEdit { get; private set; }
    internal string? RunEditError { get; private set; }
    private ScriptRunSettings? _proposed;
    internal ScriptRunSettings EditingSettings => _proposed ?? RunSettings;

    private string? _listeningKey;
    private string? _activeBindings;
    private string? _registrationError;
    private string? _blockedLabel;
    private string? _publishedMode;

    [JsonIgnore]
    public bool HasUnsavedChanges => IsDirty || PendingRunEdit != null;

    private bool _dirtyChildren;
    [JsonIgnore]
    public bool ShowDirtyMark => HasUnsavedChanges || _dirtyChildren;
    internal void MarkDescendants(bool value)
    {
        if (_dirtyChildren == value) return;
        _dirtyChildren = value;
        OnPropertyChanged(nameof(ShowDirtyMark));
    }

    internal void SetRunEdit(ScriptRunEdit? edit)
    {
        if (PendingRunEdit == edit) return;
        PendingRunEdit = edit;
        ValidateRunEdit();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(ShowDirtyMark));
        NotifyRunSettingsChanged();
    }

    private void ValidateRunEdit()
    {
        _proposed = null;
        RunEditError = null;
        if (PendingRunEdit == null) return;
        RunEditError = PendingRunEdit.Validate(RunSettings, out var value, IsScriptEnabled);
        if (RunEditError == null) _proposed = value;
    }

    internal ScriptRunSettings SettingsForTransfer()
    {
        if (RunEditError != null)
            throw new InvalidOperationException($"请先修正「{Name}」的运行设置：{RunEditError}");
        return EditingSettings.Clone();
    }

    // Only a successful registration supplies a live key. A draft or disabled
    // binding must never appear as an active keyboard shortcut.
    internal void UpdateResponse(ScriptRunSettings? listening, string? error = null, bool blocked = false,
        ScriptRunSettings? published = null, string? publishedInput = null, bool invalidGraph = false)
    {
        string? key = listening?.StartHotkey.ToString();
        string? summary = listening == null ? null : Shortcuts(listening);
        published ??= listening;
        string? mode = published == null ? null : ModeText(published, publishedInput != null);
        string? blockedLabel = !blocked ? null : invalidGraph ? "图表错误" :
            published != null && (ScriptRunEdit.ValidateKey(published.StartHotkey, true) != null ||
                                  ScriptRunEdit.ValidateKey(published.StopHotkey, false) != null) ? "热键无效" :
            published != null && (published.RequiresStopHotkey ||
                publishedInput != null && ContinuousInputs.NeedsStop(published)) ? "缺终止键" : "热键冲突";
        if ((_listeningKey, _activeBindings, _registrationError, _blockedLabel, _publishedMode) ==
            (key, summary, error, blockedLabel, mode)) return;
        (_listeningKey, _activeBindings, _registrationError, _blockedLabel, _publishedMode) =
            (key, summary, error, blockedLabel, mode);
        NotifyRunSettingsChanged();
    }

    private void NotifyRunSettingsChanged()
    {
        OnPropertyChanged(nameof(RunSummary));
        OnPropertyChanged(nameof(SavedRunSummary));
        OnPropertyChanged(nameof(AssetCaption));
        OnPropertyChanged(nameof(ResponseLabel));
        OnPropertyChanged(nameof(ResponseKey));
        OnPropertyChanged(nameof(TriggerSummary));
        OnPropertyChanged(nameof(ScriptEnabledToolTip));
    }

    private static string Shortcuts(ScriptRunSettings settings)
    {
        static string Binding(ScriptHotkeySettings hotkey) =>
            hotkey.PressCount > 1 ? $"{hotkey} / {hotkey.TriggerWindowMs} ms" : hotkey.DisplayKey();
        string start = settings.StartHotkey.IsConfigured ? $"启动 {Binding(settings.StartHotkey)}" : "未设启动键";
        return settings.StopHotkey.IsConfigured ? $"{start}  ·  终止 {Binding(settings.StopHotkey)}" : start;
    }

    private static string ModeText(ScriptRunSettings settings, bool continuous = false) =>
        (continuous ? "内部持续输入 · " : "") + (settings.LoopMode switch
    {
        ScriptLoopMode.UntilStopped => "持续运行",
        ScriptLoopMode.Duration => $"{settings.DurationHours:00}:{settings.DurationMinutes:00}:{settings.DurationSeconds:00}",
        _ => $"运行 {settings.LoopCount} 次",
    });

    internal ScriptActivation? PublishedCheck { get; init; }
    internal string? PublishedInput => PublishedCheck?.ContinuousInput;

    [JsonIgnore]
    public string RunSummary
    {
        get
        {
            if (!ShowScriptEnableToggle) return "";
            if (RunEditError != null) return "设置有误";
            // Only a published analysis can prove reachability. A disconnected
            // key or an unreachable branch is not evidence of continuous input.
            if (PublishedInput != null) return ModeText(EditingSettings, true);
            if (!HasUnsavedChanges && _publishedMode != null) return _publishedMode;
            // Do not mistake the outer repeat count for a limit on actions
            // inside the graph. Drafts have not passed reachability analysis.
            return ContinuousInputs.Candidate(this)
                ? "可能持续输入 · " + ModeText(EditingSettings)
                : ModeText(EditingSettings);
        }
    }

    [JsonIgnore]
    public string SavedRunSummary => !ShowScriptEnableToggle ? "" : _publishedMode ?? "未保存";

    private bool HasModeChange => _proposed != null && ModeText(RunSettings) != ModeText(_proposed);

    internal string LiveLine => string.Join("  ·  ", new[]
    {
        IsScriptEnabled ? _activeBindings : null, HasModeChange ? _publishedMode : null
    }.Where(s => !string.IsNullOrEmpty(s)));

    internal string? PendingLine
    {
        get
        {
            if (_proposed == null) return null;
            string? repeat = RunSettings.PreventDuplicateRun != _proposed.PreventDuplicateRun
                ? _proposed.PreventDuplicateRun ? "禁止重复运行" : "允许重启" : null;
            var parts = new[] { PendingShortcuts, HasModeChange ? RunSummary : null, repeat };
            string line = string.Join("  ·  ", parts.Where(s => !string.IsNullOrEmpty(s)));
            return line.Length == 0 ? null : line;
        }
    }

    [JsonIgnore]
    public string AssetCaption => !ShowScriptEnableToggle ? KindLabel : !IsScriptEnabled ? "禁止响应" :
        $"脚本  ·  {(ResponseKey.Length > 0 ? ResponseKey : RunSummary)}";

    [JsonIgnore]
    public string ResponseLabel => !IsScriptEnabled ? "禁止响应" :
        _blockedLabel != null ? _blockedLabel :
        _registrationError != null ? "监听失败" : _listeningKey != null ? "响应中" :
        EditingSettings.StartHotkey.IsConfigured ? "待生效" : "未设热键";

    [JsonIgnore]
    public string ResponseKey => IsScriptEnabled ? _listeningKey ?? "" : "";

    [JsonIgnore]
    public string TriggerSummary => !ShowScriptEnableToggle ? "" : !IsScriptEnabled ? "禁止响应" :
        _activeBindings ?? "未监听";

    internal string? PendingShortcuts
    {
        get
        {
            if (PendingRunEdit == null || RunEditError != null) return null;
            var baseline = RunSettings;
            var next = EditingSettings;
            return HotkeyEdit.From(baseline.StartHotkey) != HotkeyEdit.From(next.StartHotkey) ||
                   HotkeyEdit.From(baseline.StopHotkey) != HotkeyEdit.From(next.StopHotkey)
                ? Shortcuts(next) : null;
        }
    }

    internal string ResponseDescription =>
        !IsScriptEnabled ? "已禁止响应全局快捷键，仍可手动试跑或运行已保存版本。" :
        _registrationError != null ? _registrationError :
        _listeningKey != null ? $"当前生效：{_activeBindings}。触发时运行上次保存的版本。" :
        EditingSettings.StartHotkey.IsConfigured ? "尚未监听，保存全部后更新快捷键。" :
        "未设置启动热键。设置并保存后生效。";

    [JsonIgnore]
    public string ScriptEnabledToolTip => PendingLine is { } pending
        ? $"{ResponseDescription}\n待保存：{pending}" : ResponseDescription;
}
