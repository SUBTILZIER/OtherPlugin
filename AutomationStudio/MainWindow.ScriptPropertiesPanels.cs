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
            ApplyScriptRunSettings,
            _hotkeyCaptureCoordinator,
            enabled => SetScriptAssetEnabled(asset, enabled),
            overview ? () => OpenOrActivateAsset(asset) : null,
            overview ? () => CompileActiveAsset(showPrompt: false) : null,
            overview ? () => _ = RunActiveScriptFromToolbarAsync() : null,
            RunEditFor(asset),
            edit => RememberRunEdit(asset, edit),
            () => PublishedStatus(asset),
            () => !_restoredWorkspace && !_recoveryPending && _published.Find(asset.Id)?.IsScriptEnabled == true);

    private string PublishedStatus(ContentAssetViewModel asset)
    {
        if (!asset.IsScriptEnabled)
            return asset.ScriptEnabledToolTip + (_published.Find(asset.Id)?.IsScriptEnabled == true ? "保存全部后保留此设置。" : "");
        if (_restoredWorkspace || _recoveryPending) return "恢复工作区中 · 快捷键响应已暂停，保存全部后生效。";
        if (_published.Find(asset.Id) is not { IsScriptEnabled: true } saved)
            return "开启响应后需保存全部才会生效。试跑使用当前编辑内容。";
        return asset.ScriptEnabledToolTip + (saved.TriggerSummary == asset.TriggerSummary ? "" : "修改快捷键后需保存全部才会生效。");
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
            surface.ScriptPropertiesSummaryHost.Content = new System.Windows.Controls.TextBlock
            {
                Text = "临时练习\n\n可编辑并试跑，默认不保存、不监听热键。\n使用顶部「另存到我的资产」可保留当前改动。\n\n" +
                    Help.Lessons.All.FirstOrDefault(l => l.Key == asset.PracticeKey)?.Goal,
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
