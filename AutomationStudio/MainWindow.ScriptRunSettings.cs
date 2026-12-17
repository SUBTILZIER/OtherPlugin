using System.Windows;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private readonly PublishedWorkspace _published = new();

    private ContentAssetViewModel? PublishedFor(ContentAssetViewModel? asset) =>
        _restoredWorkspace || _recoveryPending ? null : _published.Enabled(asset);

    private void RunOptions_Opened(object sender, RoutedEventArgs e)
    {
        var asset = _activeContentAsset;
        EditRunSettingsItem.IsEnabled = asset is { IsPractice: false };
        StepStartItem.InputGestureText = ShortcutText(EditorShortcutAction.StepDebug);
        RunSelectedItem.InputGestureText = ShortcutText(EditorShortcutAction.RunFromSelection);
        RunSelectedItem.IsEnabled = !IsExecuting && _activeAssetController?.ActiveItem is { Kind: GraphAssetKind.EventGraph, EntryRole: GraphEntryRole.MainEvent } &&
            _editorService.Nodes.Count(n => n.IsSelected && n.CanBreak && !n.Disabled) == 1;
        var saved = PublishedFor(asset);
        RunConfiguredItem.IsEnabled = !IsExecuting && saved is not null;
        RunConfiguredItem.Header = saved is not null
            ? $"运行正式版本 · {saved.RunSummary}" : "运行正式版本（需开启快捷键响应并保存）";
        RunConfiguredItem.ToolTip = "执行上次保存的图表和循环配置，不使用未保存改动。";
    }

    private void ActiveScriptSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecuting && _activeContentAsset is { Kind: ContentAssetKind.Script, IsPractice: false } asset)
            ShowScriptProperties(asset);
    }

    private async void RunConfigured_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _executionController.IsManualDebugRunning || _scriptRunManager.IsAnyHotkeyRunActive ||
            PublishedFor(_activeContentAsset) is not { } asset)
            return;

        await _scriptRunManager.StartConfiguredAsync(asset);
    }

    private void ShowSelectedScriptProperties()
    {
        if ((_contentBrowserContextTargetAsset ?? GetSelectedContentAsset()) is not { Kind: ContentAssetKind.Script } asset)
            return;

        _contentBrowserContextTargetAsset = null;
        ShowScriptProperties(asset);
    }

    private bool ShowScriptProperties(ContentAssetViewModel asset)
    {
        if (asset.Kind != ContentAssetKind.Script || asset.IsPractice)
            return false;

        asset.RunSettings.Normalize();
        var dialog = new ScriptPropertiesWindow(this, asset.Name, asset.RunSettings, _hotkeyCaptureCoordinator,
            RunEditFor(asset), proposed => ApplyScriptRunSettings(asset, proposed));
        return dialog.ShowDialog() == true;
    }

    private bool ApplyScriptRunSettings(ContentAssetViewModel asset, ScriptRunSettings newSettings)
    {
        if (_scriptRunManager.IsHotkeyRunActive(asset))
        {
            ThemedDialog.Show(
                this,
                "脚本运行期间不能修改热键或循环设置。请先使用终止热键或顶部停止按钮结束脚本。",
                "脚本正在运行",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return false;
        }

        newSettings.Normalize();
        var conflicts = _scriptHotkeyService.Validate(ContentBrowserItems, asset, newSettings);
        if (conflicts.Count > 0)
        {
            ThemedDialog.Show(this, string.Join(Environment.NewLine, conflicts), "热键冲突", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var previous = asset.RunSettings;
        bool wasDirty = asset.IsDirty;
        var existingDraft = RunEditFor(asset);
        _pendingRunSettings.Remove(asset);
        asset.RunSettings = newSettings;
        asset.IsDirty = true;
        if (!TryCheckpointWorkspace(showPrompt: true))
        {
            if (existingDraft != null) _pendingRunSettings.AddOrUpdate(asset, existingDraft);
            asset.RunSettings = previous;
            asset.IsDirty = wasDirty;
            return false;
        }
        UpdateEditorSessionChrome();
        RefreshRunEditBadge();
        RefreshScriptPropertiesSummaries(asset);
        SetStatus($"已应用「{asset.Name}」的编辑设置，保存全部后更新热键和正式版本。");
        return true;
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

    private void RefreshScriptHotkeys()
    {
        var refreshResult = _scriptHotkeyService.Refresh(
            _recoveryPending || _restoredWorkspace ? [] : _published.Bindings(ContentBrowserItems),
            asset => _scriptRunManager.IsHotkeyRunActive(asset));

        foreach (var asset in ContentBrowserItems.Where(a => a.Kind == ContentAssetKind.Script))
        {
            var saved = PublishedFor(asset);
            bool configured = saved?.RunSettings.StartHotkey.IsConfigured == true;
            bool listening = configured && _scriptHotkeyService.IsListeningForStart(saved!);
            asset.UpdateResponse(listening ? saved!.RunSettings.StartHotkey.ToString() : null, configured && !listening);
        }

        if (AssetsMaximized) RefreshAssetDetails();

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
        else if (refreshResult.Conflicts.Count > 0)
        {
            SetStatus("存在热键冲突；冲突项未注册。请修改脚本属性。");
        }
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
        if (!ReferenceEquals(PublishedFor(working), trigger.Asset) || _projectBusy || _executionController.IsManualDebugRunning) return;
        PlayHotkeyTone(800, 150);
        _ = _scriptRunManager.StartFromHotkeyAsync(trigger.Asset);
    }

    private static void PlayHotkeyTone(int frequency, int durationMs)
    {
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
