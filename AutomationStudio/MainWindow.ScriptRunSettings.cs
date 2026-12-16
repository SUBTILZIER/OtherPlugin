using System.Windows;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void RunOptions_Opened(object sender, RoutedEventArgs e)
    {
        var asset = _activeContentAsset;
        StepStartItem.InputGestureText = ShortcutText(EditorShortcutAction.StepDebug);
        RunSelectedItem.InputGestureText = ShortcutText(EditorShortcutAction.RunFromSelection);
        RunSelectedItem.IsEnabled = !IsExecuting && _activeAssetController?.ActiveItem is { Kind: GraphAssetKind.EventGraph, EntryRole: GraphEntryRole.MainEvent } &&
            _editorService.Nodes.Count(n => n.IsSelected && n.CanBreak && !n.Disabled) == 1;
        RunConfiguredItem.IsEnabled = !IsExecuting && asset is { Kind: ContentAssetKind.Script, IsScriptEnabled: true };
        RunConfiguredItem.Header = asset?.IsScriptEnabled == true
            ? $"按已保存配置运行 · {asset.RunSummary}" : "按配置运行（请先启用脚本）";
    }

    private void ActiveScriptSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecuting && _activeContentAsset is { Kind: ContentAssetKind.Script } asset)
            ShowScriptProperties(asset);
    }

    private async void RunConfigured_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _executionController.IsManualDebugRunning || _scriptRunManager.IsAnyHotkeyRunActive ||
            _activeContentAsset is not { Kind: ContentAssetKind.Script, IsScriptEnabled: true } asset)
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
        if (asset.Kind != ContentAssetKind.Script)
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
        asset.RunSettings = newSettings;
        asset.IsDirty = true;
        if (!TryCheckpointWorkspace(showPrompt: true))
        {
            asset.RunSettings = previous;
            asset.IsDirty = wasDirty;
            return false;
        }
        UpdateEditorSessionChrome();
        RememberRunEdit(asset, null);
        RefreshScriptPropertiesSummaries(asset);
        SetStatus($"已应用脚本属性：{asset.Name} · 保存全部后写入正式库");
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
            _recoveryPending || _restoredWorkspace ? [] : ContentBrowserItems,
            asset => _scriptRunManager.IsHotkeyRunActive(asset));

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

    private async Task<GraphWorkspaceReadModel?> CompileScriptAssetForRunAsync(ContentAssetViewModel asset, CancellationToken ct)
    {
        CommitInspectorAndSnapshotAllSessions();
        ct.ThrowIfCancellationRequested();
        var result = _assetCompileCoordinator.CompileAsset(asset, commitSessions: false);
        foreach (var item in ContentBrowserItems.Where(item => result.ChangedAssetIds.Contains(item.Id)))
            item.IsDirty = true;
        SyncAffectedEditorSessions(result);

        if (!HandleCompileResult(result, showPrompt: false))
            return null;

        if (!TryCheckpointWorkspace(showPrompt: false)) return null;
        UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
        await Task.CompletedTask;
        return result.ReadModel;
    }

}
