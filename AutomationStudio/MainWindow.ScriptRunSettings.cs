using System.Windows;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private readonly PublishedWorkspace _published = new();

    private ContentAssetViewModel? SavedFor(ContentAssetViewModel? asset) =>
        _restoredWorkspace || _recoveryPending ? null : _published.Saved(asset);

    private ContentAssetViewModel? ListeningVersion(ContentAssetViewModel? asset) =>
        _restoredWorkspace || _recoveryPending ? null : _published.Enabled(asset);

    private void RunOptions_Opened(object sender, RoutedEventArgs e)
    {
        var asset = _activeContentAsset;
        EditRunSettingsItem.IsEnabled = asset is { IsPractice: false };
        StepStartItem.InputGestureText = ShortcutText(EditorShortcutAction.StepDebug);
        RunSelectedItem.InputGestureText = ShortcutText(EditorShortcutAction.RunFromSelection);
        RunSelectedItem.IsEnabled = !IsExecuting && _activeAssetController?.ActiveItem is { Kind: GraphAssetKind.EventGraph, EntryRole: GraphEntryRole.MainEvent } &&
            _editorService.Nodes.Count(n => n.IsSelected && n.CanBreak && !n.Disabled) == 1;
        var saved = SavedFor(asset);
        RunConfiguredItem.IsEnabled = !IsExecuting && saved is not null;
        RunConfiguredItem.Header = saved is not null
            ? $"运行正式版本 · {saved.RunSummary}" : "运行正式版本（请先保存全部）";
        RunConfiguredItem.ToolTip = saved == null
            ? "请先将脚本保存到个人资产。临时练习可用试跑。"
            : $"手动运行「{saved.Name}」上次保存的图表和循环配置，不使用草稿。可用顶部「停止全部」结束。";
    }

    private void ActiveScriptSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecuting && _activeContentAsset is { Kind: ContentAssetKind.Script, IsPractice: false } asset)
            ShowScriptProperties(asset);
    }

    private async void RunConfigured_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || !CommitEditorInputs() || _executionController.IsManualDebugRunning || _scriptRunManager.IsAnyHotkeyRunActive ||
            SavedFor(_activeContentAsset) is not { } asset)
            return;

        await _scriptRunManager.StartConfiguredAsync(asset);
    }

    internal string? CaptureNodeKey(Window? owner) =>
        _hotkeyCaptureCoordinator.Capture(owner, keyboardOnly: true)?.Key;

    private void ShowSelectedScriptProperties()
    {
        if ((_contentBrowserContextTargetAsset ?? GetSelectedContentAsset()) is not { Kind: ContentAssetKind.Script } asset)
            return;

        _contentBrowserContextTargetAsset = null;
        ShowScriptProperties(asset);
    }

    private bool ShowScriptProperties(ContentAssetViewModel asset)
    {
        if (IsExecuting || asset.Kind != ContentAssetKind.Script || asset.IsPractice)
            return false;

        using var suspension = _scriptHotkeyService.SuspendTriggers();
        asset.RunSettings.Normalize();
        var dialog = new ScriptPropertiesWindow(this, asset.Name, asset.RunSettings, _hotkeyCaptureCoordinator,
            asset.PendingRunEdit, asset.IsScriptEnabled, HotkeyShortcutHint,
            navigate => new HotkeyFeedback(asset, ContentBrowserItems, GetContentAssetPath, navigate));
        if (dialog.ShowDialog() != true || !ContentBrowserItems.Contains(asset)) return false;
        var edit = dialog.Jump?.Draft ?? ScriptRunEdit.From(dialog.Result);
        RememberRunEdit(asset, edit == ScriptRunEdit.From(asset.RunSettings) ? null : edit);
        RefreshScriptPropertiesSummaries(asset);
        if (dialog.Jump is { } jump)
        {
            GoToHotkey(jump.Target);
            return true;
        }
        if (dialog.SaveAllRequested) return SaveAndActivateHotkeys(asset);
        if (asset.PendingRunEdit != null) SetStatus($"「{asset.Name}」的设置已暂存，保存全部后更新正式版本。");
        return true;
    }

    private bool SaveAndActivateHotkeys(ContentAssetViewModel asset)
    {
        if (IsExecuting || !ContentBrowserItems.Contains(asset)) return false;
        if (!SaveAllAssets()) return false;
        SetStatus($"已保存全部。「{asset.Name}」{asset.ScriptEnabledToolTip}");
        return true;
    }

    private string HotkeyShortcutHint(ScriptRunEdit edit)
    {
        var keys = new[] { edit.Start, edit.Stop }
            .Where(k => k.Kind == ScriptHotkeyInputKind.Keyboard &&
                Enum.TryParse<System.Windows.Input.Key>(k.Key, out var key) &&
                key is >= System.Windows.Input.Key.F1 and <= System.Windows.Input.Key.F24 &&
                _editorCommandRouter.Resolve(key, System.Windows.Input.ModifierKeys.None, false) is
                    EditorShortcutAction.TrialRun or EditorShortcutAction.PauseDebug or EditorShortcutAction.StepDebug or EditorShortcutAction.Compile)
            .Select(k => k.Key).Distinct().ToArray();
        var hints = new List<string>();
        if (keys.Length > 0) hints.Add($"{string.Join("、", keys)} 与编辑器快捷键重叠。画布中优先响应脚本，手动操作请用工具栏。");
        foreach (var binding in new[] { edit.Start, edit.Stop })
        {
            if (binding.Kind != ScriptHotkeyInputKind.Keyboard ||
                !Enum.TryParse<System.Windows.Input.Key>(binding.Key, out var key) ||
                key is >= System.Windows.Input.Key.F1 and <= System.Windows.Input.Key.F24) continue;
            if (LocalKeyLabel(key) is not { } label) continue;
            hints.Add($"{key} 与编辑器「{label}」重叠。" + (binding == edit.Start
                ? "编辑器前台优先编辑，切到其他程序后可启动脚本。" : "脚本运行期间终止键优先。"));
        }
        return hints.Count == 0 ? "" : " " + string.Join(" ", hints);
    }

    private void RefreshScriptPropertiesSummaries(ContentAssetViewModel asset)
    {
        if (EmptyEditorPanel.Child is ScriptPropertiesSummaryControl emptySummary &&
            ReferenceEquals(emptySummary.Asset, asset))
        {
            emptySummary.Refresh();
        }

        foreach (var session in _editorSessions)
        {
            if (!ReferenceEquals(session.ContentAsset, asset) ||
                session.Surface?.ScriptPropertiesSummaryHost.Content is not ScriptPropertiesSummaryControl inspectorSummary ||
                !ReferenceEquals(inspectorSummary.Asset, asset))
            {
                continue;
            }

            inspectorSummary.Refresh();
        }
    }

    private void RefreshVisibleConflicts(ContentAssetViewModel? except = null)
    {
        // A second visible inspector can belong to a detached editor. Do not reload
        // its form: doing so would reset the caret and partially entered counts.
        if (EmptyEditorPanel.Child is ScriptPropertiesSummaryControl { IsVisible: true } overview && overview.Asset != except)
            overview.RefreshConflicts();
        foreach (var session in _editorSessions)
            if (session.ContentAsset != except &&
                session.Surface?.ScriptPropertiesSummaryHost.Content is ScriptPropertiesSummaryControl { IsVisible: true } view)
                view.RefreshConflicts();
    }

    private void RefreshScriptHotkeys(bool runningChange = false)
    {
        var refreshResult = _scriptHotkeyService.Refresh(
            _recoveryPending || _restoredWorkspace ? [] : _published.Bindings(ContentBrowserItems),
            asset => _scriptRunManager.IsHotkeyRunActive(asset), runningChange);

        foreach (var asset in ContentBrowserItems.Where(a => a.Kind == ContentAssetKind.Script))
        {
            var saved = ListeningVersion(asset);
            bool configured = saved?.RunSettings.StartHotkey.IsConfigured == true;
            bool listening = configured && _scriptHotkeyService.IsListeningForStart(saved!);
            var reason = refreshResult.Plan?.BlockedReason(asset);
            asset.UpdateResponse(listening ? saved!.RunSettings : null,
                reason ?? (configured && !listening ? "全局快捷键监听失败，请检查设备和日志。" : null),
                blocked: reason != null, published: SavedFor(asset)?.RunSettings,
                publishedInput: SavedFor(asset)?.PublishedInput,
                invalidGraph: refreshResult.Plan?.HasGraphError(asset) == true);
        }

        if (AssetsMaximized) RefreshAssetDetails();
        if (!runningChange) RefreshVisibleConflicts();

        if (!runningChange)
            foreach (string conflict in refreshResult.Conflicts)
                Logging.Logger.Warn(conflict);

        var hookFailures = new List<string>();
        if (refreshResult.Hooks.Keyboard.Failed)
            hookFailures.Add(refreshResult.Hooks.Keyboard.FormatFailure("键盘全局热键监听"));
        if (refreshResult.Hooks.Mouse.Failed)
            hookFailures.Add(refreshResult.Hooks.Mouse.FormatFailure("鼠标全局热键监听"));

        var newFailures = hookFailures
            .Where(message => _reportedHookFailures.Add(message))
            .ToArray();
        foreach (string failure in newFailures)
            Logging.Logger.Error(failure);

        if (newFailures.Length > 0)
        {
            string message = string.Join(Environment.NewLine, newFailures);
            SetStatus("部分全局热键监听安装失败。");
            ThemedDialog.Show(this, message, "全局热键不可用", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else if (!runningChange && refreshResult.Conflicts.Count > 0)
            SetStatus($"部分热键未启用：{refreshResult.Conflicts[0]}");
    }

    private void HandleScriptHotkey(ScriptHotkeyTrigger trigger)
    {
        if (_isClosing)
            return;

        if (trigger.Action == ScriptHotkeyAction.Stop)
        {
            if (_scriptRunManager.StopFromHotkey(trigger.Asset))
                PlayHotkeyTone(400, 300);
            return;
        }

        var working = ContentBrowserItems.FirstOrDefault(a => a.Id == trigger.Asset.Id);
        if (!ReferenceEquals(ListeningVersion(working), trigger.Asset) || _projectBusy || _executionController.IsManualDebugRunning) return;
        PlayHotkeyTone(800, 150);
        _ = _scriptRunManager.StartFromHotkeyAsync(trigger.Asset);
    }

    private static void PlayHotkeyTone(int frequency, int durationMs)
    {
        if (ApplicationPaths.IsReleaseTestMode) return;
        _ = Task.Run(() =>
        {
            try
            {
                Console.Beep(frequency, durationMs);
            }
            catch (Exception)
            {
            }
        });
    }

    private Task<GraphWorkspaceReadModel?> CompileScriptAssetForRunAsync(ContentAssetViewModel asset, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var build = _published.Prepare(asset);
        if (build is null)
        {
            SetStatus("正式版本已变化，请重新启动脚本。");
            return Task.FromResult<GraphWorkspaceReadModel?>(null);
        }
        var preflight = build.Success ? build.ReadModel?.ConfiguredPlan(asset.Id) : null;
        var issues = build.Issues.Concat(preflight?.Issues ?? []).Distinct().ToArray();
        if (preflight?.Success != true || issues.Length != 0)
        {
            ShowIssues(issues, "正式版本 · 运行前检查");
            foreach (var issue in issues)
            {
                if (issue.Severity == GraphValidationSeverity.Error) Logging.Logger.Error(issue.Message);
                else Logging.Logger.Warn(issue.Message);
            }
        }
        if (preflight?.Success != true) SetStatus("正式版本检查失败，详情见「问题」。");
        return Task.FromResult(preflight?.Success == true ? build.ReadModel : null);
    }
}
