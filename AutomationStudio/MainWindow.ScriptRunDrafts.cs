using System.Runtime.CompilerServices;
using System.Windows;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    // A form can be replaced by the canvas, another tab or an asset preview.
    // Keep text, not controls. Deleted assets must not be retained by this cache.
    private readonly ConditionalWeakTable<ContentAssetViewModel, ScriptRunEdit> _pendingRunSettings = new();

    private ScriptRunEdit? RunEditFor(ContentAssetViewModel asset) =>
        _pendingRunSettings.TryGetValue(asset, out var edit) ? edit : null;

    private IEnumerable<ContentAssetViewModel> PendingRunAssets() =>
        ContentBrowserItems.Where(a => a.Kind == ContentAssetKind.Script && _pendingRunSettings.TryGetValue(a, out _));

    private void RememberRunEdit(ContentAssetViewModel asset, ScriptRunEdit? edit)
    {
        if (asset.IsPractice || RunEditFor(asset) == edit) return;
        if (edit is null) _pendingRunSettings.Remove(asset);
        else _pendingRunSettings.AddOrUpdate(asset, edit);
        RefreshRunEditBadge();
        ScheduleDraft();
    }

    private void RefreshRunEditBadge()
    {
        if (RunEditBadge is null) return;
        int count = PendingRunAssets().Count();
        RunEditBadge.Content = count > 1 ? $"设置待应用 {count}" : "设置待应用";
        RunEditBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RunEditBadge_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecuting && PendingRunAssets().FirstOrDefault() is { } asset)
            RevealRunSettings(asset, null);
    }

    private void RevealRunSettings(ContentAssetViewModel asset, string? problem)
    {
        ScriptPropertiesSummaryControl? form = null;
        if (PreviewScript == asset)
            form = EmptyEditorPanel.Child as ScriptPropertiesSummaryControl;
        else
        {
            var editor = OpenOrActivateAsset(asset);
            if (editor.Surface is { } surface)
            {
                SetSideVisibility(surface, false, true);
                editor.SurfaceContext?.SelectNode(null);
                TryShowScriptPropertiesInInspector(editor, surface);
                form = surface.ScriptPropertiesSummaryHost.Content as ScriptPropertiesSummaryControl;
            }
        }
        if (problem is null) return;
        form?.ShowInputError(problem);
        SetStatus($"保存前请检查「{asset.Name}」：{problem}");
    }

    private bool PersistIncludingRunEdits()
    {
        var edits = new List<(ContentAssetViewModel Asset, ScriptRunSettings Original, ScriptRunSettings Proposed)>();
        foreach (var asset in PendingRunAssets())
        {
            if (IsExecuting || _scriptRunManager.IsHotkeyRunActive(asset))
            {
                SetStatus("请先停止运行再应用脚本设置。");
                return false;
            }
            if (RunEditFor(asset)!.Validate(asset.RunSettings, out var proposed) is { } error)
            {
                RevealRunSettings(asset, error);
                return false;
            }
            edits.Add((asset, asset.RunSettings, proposed));
        }

        // Validate the entire proposed batch before touching live hotkey state.
        // This also permits swapping the bindings of two scripts in one save.
        var proposedByAsset = edits.ToDictionary(i => i.Asset, i => i.Proposed);
        var conflicts = _scriptHotkeyService.Validate(ContentBrowserItems, pending: proposedByAsset);
        if (conflicts.Count > 0)
        {
            string message = string.Join(Environment.NewLine, conflicts);
            if (edits.Count > 0) RevealRunSettings(edits[0].Asset, message);
            else ThemedDialog.Show(this, message, "保存前请解决热键冲突", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        bool saved = false;
        try
        {
            foreach (var item in edits) item.Asset.RunSettings = item.Proposed;
            saved = TryCheckpointWorkspace(showPrompt: true, commit: true);
            if (!saved) return false;
        }
        finally
        {
            if (!saved)
                foreach (var item in edits) item.Asset.RunSettings = item.Original;
        }
        foreach (var item in edits)
        {
            _pendingRunSettings.Remove(item.Asset);
            RefreshScriptPropertiesSummaries(item.Asset);
        }
        RefreshRunEditBadge();
        return true;
    }
}
