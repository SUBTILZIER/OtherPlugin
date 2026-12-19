using System.Windows;
using System.Linq;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    // A preview is not an edit session. Only the visible preview owns these commands;
    // selection in a hidden content browser must never start an unrelated script.
    private ContentAssetViewModel? PreviewScript =>
        _editorSessions.Count == 0 && EmptyEditorPanel is { Visibility: Visibility.Visible,
            Child: ScriptPropertiesSummaryControl { Asset: { } script } } &&
        ContentBrowserItems.Contains(script) ? script : null;

    private ScriptPropertiesSummaryControl CreateScriptPropertiesSummary(ContentAssetViewModel asset, bool overview = false) =>
        new(
            asset,
            _hotkeyCaptureCoordinator,
            enabled => SetScriptAssetEnabled(asset, enabled),
            overview ? () => OpenOrActivateAsset(asset) : null,
            overview ? () => CompileActiveAsset(showPrompt: false) : null,
            overview ? () => _ = RunActiveScriptFromToolbarAsync() : null,
            edit => RememberRunEdit(asset, edit),
            () => PublishedStatus(asset),
            () => !_restoredWorkspace && !_recoveryPending && _published.Find(asset.Id)?.IsScriptEnabled == true,
            () => SaveAndActivateHotkeys(asset), HotkeyShortcutHint,
            new HotkeyFeedback(asset, ContentBrowserItems, GetContentAssetPath, (target, _) => GoToHotkey(target)));

    private string PublishedStatus(ContentAssetViewModel asset)
    {
        if (_restoredWorkspace || _recoveryPending)
            return "恢复草稿未发布，快捷键已暂停。请核对脚本后再保存全部。";
        var saved = _published.Find(asset.Id);
        if (!asset.IsScriptEnabled)
            return saved?.IsScriptEnabled == true
                ? "本次已停止监听，请保存全部以保留设置。"
                : "不监听热键，仍可试跑或手动运行已保存版本。";
        if (saved?.PublishedCheck?.InvalidGraph != null) return asset.ResponseDescription;
        if (saved?.PublishedInput != null)
        {
            if (saved.RunSettings.StartHotkey.IsConfigured && ContinuousInputs.NeedsStop(saved.RunSettings))
                return asset.ResponseDescription;
            string stop = saved.RunSettings.LoopMode == ScriptLoopMode.Duration ? "到达时限自动停止" :
                saved.RunSettings.StopHotkey.IsConfigured ? $"终止键：{saved.RunSettings.StopHotkey}" : "可用工具栏停止";
            return $"已保存版本含持续输入「{saved.PublishedInput}」，{stop}。 " +
                HotkeyShortcutHint(ScriptRunEdit.From(saved.RunSettings)).Trim();
        }
        if (asset.ResponseKey.Length != 0 && saved != null)
            return HotkeyShortcutHint(ScriptRunEdit.From(saved.RunSettings)).Trim();
        if (asset.PendingShortcuts != null && saved?.IsScriptEnabled != true)
            return "保存全部后更新全局热键。";
        return asset.ResponseDescription;
    }

    private void ShowContentAssetPreviewIfIdle(ContentAssetViewModel? asset)
    {
        if (_activeEditorSession is not null || _editorSessions.Count > 0)
            return;

        if (asset is { Kind: ContentAssetKind.Script })
        {
            ShowScriptPropertiesInEmptyEditorPanel(asset);
            return;
        }

        RestoreEmptyEditorDefaultPanelIfIdle();
    }

    private void ShowScriptPropertiesInEmptyEditorPanel(ContentAssetViewModel asset)
    {
        EnsureEmptyEditorPanelDefaultChild();
        EmptyEditorPanel.Child = CreateScriptPropertiesSummary(asset, overview: true);
        EmptyEditorPanel.Visibility = Visibility.Visible;
    }

    private void RestoreEmptyEditorDefaultPanelIfIdle()
    {
        if (_activeEditorSession is not null || _editorSessions.Count > 0)
            return;

        RestoreMainEditorDefaultPanel();
        EmptyEditorPanel.Visibility = Visibility.Visible;
    }

    private void HideScriptPropertiesInInspector()
    {
        if (TryGetActiveEditorSurface() is not { } surface)
            return;

        HideScriptPropertiesInInspector(surface);
    }

    private bool TryShowActiveScriptPropertiesInInspector()
    {
        if (_activeContentAsset is not { Kind: ContentAssetKind.Script } asset ||
            TryGetActiveEditorSurface() is not { } surface ||
            _editorService.Nodes.Any(node => node.IsSelected))
        {
            return false;
        }

        return TryShowScriptPropertiesInInspector(_activeEditorSession, surface);
    }

    internal void HideScriptPropertiesInInspector(EditorSurfaceControl surface)
    {
        surface.ScriptPropertiesSummaryHost.Visibility = Visibility.Collapsed;
        surface.NodeBasicsSection.Visibility = Visibility.Visible;
        surface.NodeBasicsPanel.Visibility = Visibility.Visible;
    }

    internal bool TryShowScriptPropertiesInInspector(EditorSessionViewModel? session, EditorSurfaceControl surface)
    {
        if (surface.HasVariableSelection || surface.HasAuxiliaryDetails)
        {
            surface.NodeBasicsSection.Visibility = surface.ScriptPropertiesSummaryHost.Visibility = Visibility.Collapsed;
            return true;
        }
        if (session?.ContentAsset is not { Kind: ContentAssetKind.Script } asset ||
            session.EditorService.Nodes.Any(node => node.IsSelected))
        {
            return false;
        }

        if (surface.HasFrameSelection)
        {
            surface.ScriptPropertiesSummaryHost.Visibility = Visibility.Collapsed;
            surface.NodeBasicsSection.Visibility = Visibility.Collapsed;
            return true;
        }
        surface.InspectorHintTextBlock.Text = $"当前脚本：{asset.Name}";
        surface.NodeBasicsSection.Visibility = Visibility.Collapsed;
        surface.NodeBasicsPanel.Visibility = Visibility.Collapsed;
        if (asset.IsPractice)
        {
            var lesson = Help.Lessons.All.FirstOrDefault(l => l.Key == asset.PracticeKey);
            surface.ScriptPropertiesSummaryHost.Content = new System.Windows.Controls.TextBlock
            {
                Text = "临时练习\n\n可编辑并试跑，默认不保存、不监听热键。\n使用顶部「另存到我的资产」可保留当前改动。\n\n" +
                    (lesson is { Unit: > 0 } ? $"{lesson.Caption}\n{lesson.Goal}\n\n" +
                        string.Join("\n", lesson.Steps.Split('|').Select((s,i) => $"{i + 1}. {s}")) +
                        $"\n\n预期结果\n{lesson.Expected}\n\n自己改一改\n{lesson.Challenge}" : lesson?.Goal),
                TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 24, Margin = new Thickness(12)
            };
        }
        else if (surface.ScriptPropertiesSummaryHost.Content is not ScriptPropertiesSummaryControl current ||
            !ReferenceEquals(current.Asset, asset))
            surface.ScriptPropertiesSummaryHost.Content = CreateScriptPropertiesSummary(asset);
        surface.ScriptPropertiesSummaryHost.Visibility = Visibility.Visible;
        return true;
    }
}
