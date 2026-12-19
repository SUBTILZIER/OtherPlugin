using System.Windows;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private static ScriptRunEdit? RunEditFor(ContentAssetViewModel asset) => asset.PendingRunEdit;

    private IEnumerable<ContentAssetViewModel> PendingRunAssets() =>
        ContentBrowserItems.Where(a => a.Kind == ContentAssetKind.Script && a.PendingRunEdit != null);

    private void RememberRunEdit(ContentAssetViewModel asset, ScriptRunEdit? edit)
    {
        if (asset.IsPractice || !ContentBrowserItems.Contains(asset) || asset.PendingRunEdit == edit) return;
        asset.SetRunEdit(edit);
        RefreshVisibleConflicts(asset);
        foreach (var session in _editorSessions.Where(s => s.ContentAsset == asset)) session.RefreshDirtyState();
        RefreshRunEditBadge();
        if (AssetsMaximized && ContentBrowserListBox.SelectedItem == asset) RefreshAssetDetails();
        ScheduleDraft();
    }

    private void RefreshRunEditBadge()
    {
        if (RunEditBadge is null) return;
        var edits = PendingRunAssets().ToArray();
        int count = edits.Length;
        string label = edits.Any(a => a.RunEditError != null) ? "设置有误" : "设置更改";
        RunEditBadge.Content = count > 1 ? $"{label} {count}" : label;
        RunEditBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RunEditBadge_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting) return;
        var asset = PendingRunAssets().FirstOrDefault(a => a.RunEditError != null) ?? PendingRunAssets().FirstOrDefault();
        if (asset != null) RevealRunSettings(asset, asset.RunEditError);
    }

    private void OfferHotkeyTarget(HotkeyBinding target, string title, string issue)
    {
        if (ThemedDialog.Show(this, $"{issue}\n\n是否定位到 {target.Label}？当前修改会保留在草稿中。",
            title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            GoToHotkey(target);
    }

    private void GoToHotkey(HotkeyBinding target)
    {
        if (IsExecuting) { SetStatus("请先停止运行，再定位脚本。"); return; }
        var asset = ContentBrowserItems.FirstOrDefault(a => a.Id == target.Asset.Id);
        if (asset == null) { SetStatus("目标脚本已移除。"); return; }
        RevealRunSettings(asset, null, target.Action);
    }

    private void RevealRunSettings(ContentAssetViewModel asset, string? problem, ScriptHotkeyAction? action = null)
    {
        SetAssetsMaximized(false);
        ScriptPropertiesSummaryControl? form = null;
        if (PreviewScript == asset)
            form = EmptyEditorPanel.Child as ScriptPropertiesSummaryControl;
        else
        {
            var editor = OpenOrActivateAsset(asset);
            if (editor.Surface is { } surface)
            {
                if (action != null)
                {
                    if (!surface.FinishPendingInput()) return;
                    surface.ClearVariableSelection();
                    surface.ClearGraphDetails();
                }
                SetSideVisibility(surface, false, true);
                editor.SurfaceContext?.SelectNode(null);
                TryShowScriptPropertiesInInspector(editor, surface);
                form = surface.ScriptPropertiesSummaryHost.Content as ScriptPropertiesSummaryControl;
            }
        }
        if (action is { } role && form != null)
        {
            form.LocateHotkey(role);
            SetStatus($"已定位「{asset.Name}」的{(role == ScriptHotkeyAction.Start ? "启动" : "终止")}热键。");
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
                SetStatus("请先停止运行再保存脚本设置。");
                return false;
            }
            if (asset.RunEditError is { } error)
            {
                RevealRunSettings(asset, error);
                return false;
            }
            edits.Add((asset, asset.RunSettings, asset.EditingSettings));
        }

        // Validate the entire proposed batch before touching live hotkey state.
        // This also permits swapping the bindings of two scripts in one save.
        var plan = ScriptHotkeyPlan.Build(ContentBrowserItems, a => a.EditingSettings);
        if (plan.Issues.FirstOrDefault() is { } conflict)
        {
            var target = _activeContentAsset is { PendingRunEdit: not null } current && conflict.Involves(current)
                ? current : PendingRunAssets().FirstOrDefault(conflict.Involves) ?? conflict.Asset;
            RevealRunSettings(target, conflict.Message);
            return false;
        }

        // Avoid promoting unsaved lessons when the user's settings already prevent saving.
        if (!ConfirmSavePractices()) return false;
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
        foreach (var item in edits) item.Asset.SetRunEdit(null);
        RefreshRunEditBadge();
        return true;
    }
}
