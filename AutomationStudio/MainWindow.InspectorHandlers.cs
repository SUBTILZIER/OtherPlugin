using System.Windows;
using System.Windows.Controls;
using System.Linq;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void LoadNodeToInspector(NodeBaseViewModel? node)
    {
        node ??= _editorService.Nodes.FirstOrDefault(item => item.IsSelected);
        HideScriptPropertiesInInspector();
        _inspectorController.LoadNode(node);
        if (node is null && !_editorService.Nodes.Any(item => item.IsSelected))
            TryShowActiveScriptPropertiesInInspector();
    }

    // A non-focusable toolbar button can invoke a command without a keyboard
    // focus change. Inspect the actual editors, not just Keyboard.FocusedElement.
    private bool CommitEditorInputs(DependencyObject? mouseTarget = null)
    {
        if (IsExecuting || _isClosing) return true;
        foreach (var session in _editorSessions)
        {
            if (session.Surface is not { HasPendingInput: true } surface ||
                surface.FinishPendingInput(mouseTarget)) continue;

            if (AssetsMaximized) SetAssetsMaximized(false);
            if (!ReferenceEquals(session, _activeEditorSession))
            {
                if (session.DetachedWindow is { } host) host.Activate();
                else ActivateEditorSessionFromMainTab(session);
            }
            if (!surface.IsQuickEditing && !surface.InspectorOpen)
                SetSideVisibility(surface, false, true);
            surface.RevealPendingInput();
            SetStatus($"「{session.ContentAsset.Name}」{surface.InputError}" +
                (surface.IsQuickEditing ? "" : "。Esc 放弃本次输入"));
            return false;
        }
        return true;
    }

    private void ApplyInspectorChanges()
    {
        if (TryGetActiveEditorSurface()?.FinishPendingInput() == false) return;
        _inspectorController.ApplyChanges();
    }

    private void CommitInspectorAndSnapshotActive()
    {
        if (GetOperationEditorSession() is { } session)
            CommitSessionToAsset(session, applyInspector: ReferenceEquals(session, _activeEditorSession));
    }

    private void CommitInspectorAndSnapshotAllSessions()
    {
        CommitAllSessionsToAssets(applyInspectorForActive: true);
    }

    private void InspectorField_TextChanged(object sender, TextChangedEventArgs e) => ApplyInspectorChanges();

    private void InspectorField_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyInspectorChanges();

    private void InspectorField_CheckedChanged(object sender, RoutedEventArgs e) => ApplyInspectorChanges();

    private void ToDoSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _inspectorController.ToDoSearchChanged();
    }

    private void ToDoTargetListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController.ToDoTargetSelected())
            CommitInspectorAndSnapshotActive();
    }

    private void BrowseFindImagePath_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.BrowseFindImagePath();
    }

    private void BrowseStartProgramPath_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.BrowseStartProgramPath();
    }

    private void SelectWindowInputMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController is null) return;
        _inspectorController.SelectWindowInputModeChanged();
    }

    private void SelectWindowAutoComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController is null) return;
        _inspectorController.SelectWindowAutoChanged();
    }

    private void RefreshWindowList_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.RefreshWindowList();
    }

    private void FindImageSourceModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController is null) return;
        _inspectorController.FindImageSourceModeChanged();
    }

    private void BrowseFindImageSourcePath_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.BrowseFindImageSourcePath();
    }

    private void CommonKeyChordAddButton_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.AddCommonKeyChordKey();
    }

    private void KeyChordAddButton_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.AddKeyChordKey();
    }

    private void AddParameterButton_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.AddParameter();
    }

    private void CommonModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController is null) return;
        _inspectorController.CommonModeChanged();
    }

    private void CommonWindowComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController is null) return;
        _inspectorController.CommonWindowChanged();
    }

    private void CommonWindowRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.RefreshCommonWindowList();
    }

    private void CommonEnumComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_inspectorController is null) return;
        _inspectorController.CommonEnumChanged();
    }

    private void CommonBrowseFileButton_Click(object sender, RoutedEventArgs e)
    {
        _inspectorController.BrowseCommonFile();
    }
}
