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
            edit => RememberRunEdit(asset, edit));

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
        if (surface.ScriptPropertiesSummaryHost.Content is not ScriptPropertiesSummaryControl current ||
            !ReferenceEquals(current.Asset, asset))
            surface.ScriptPropertiesSummaryHost.Content = CreateScriptPropertiesSummary(asset);
        surface.ScriptPropertiesSummaryHost.Visibility = Visibility.Visible;
        return true;
    }
}
