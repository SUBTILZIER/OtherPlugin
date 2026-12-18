using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void AfterGraphDeleted(EditorSessionViewModel session)
    {
        if (session.SurfaceContext is not { IsConfigured: true } context) return;
        session.ContentAsset.IsDirty = true;
        if (context.ActiveAssetController?.ActiveItem is null)
        {
            // Deleting the last local function must leave the function section,
            // not the script. Never snapshot its now-empty canvas into the main graph.
            var main = session.GraphListItems.FirstOrDefault(g => g.EntryRole == GraphEntryRole.MainEvent)
                ?? session.GraphListItems.FirstOrDefault();
            if (session.ContentAsset.Kind == ContentAssetKind.Script && main is not null)
            {
                var controller = context.GraphListController;
                SetSessionActiveGraphController(session, controller, remember: false);
                controller.LoadItem(main, snapshotCurrent: false, persistAfterLoad: false);
                SetSessionActiveGraphController(session, controller);
                SetStatus($"已删除最后一个函数，已返回「{main.Name}」。");
            }
            else
            {
                SetSessionActiveGraphController(session, null);
                SetStatus("当前函数库为空。新建函数后即可添加变量和节点。");
            }
        }
        else session.RememberActive(context.ActiveAssetController);

        session.RefreshDirtyState();
        if (GetOperationEditorSession() == session)
        {
            UpdateGraphSectionVisibility();
            UpdateEditorSessionChrome();
        }
    }

    private void AddGraphListItem_Click(object sender, RoutedEventArgs e)
    {
        SnapshotActiveAsset();
        SetSessionActiveGraphController(GetOperationEditorSession(), _graphListController, remember: false);
        var item = _graphListController.AddAndRename(snapshotCurrent: false);
        SetSessionActiveGraphController(GetOperationEditorSession(), _graphListController);
        SaveSectionExpansionForActiveAsset(_graphListController);
        MarkCurrentContentDirty();
        UpdateGraphSectionVisibility();
        TryGetActiveEditorSurface()?.ShowGraphDetails(item);
    }

    private void GraphListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_graphListController.TryGetItemFromMouse(e, out var item))
        {
            SelectSidebarGraph(_graphListController, item);
            e.Handled = true;
            UpdateGraphSectionVisibility();
        }
    }

    private void GraphListBox_KeyDown(object sender, KeyEventArgs e)
    {
        HandleGraphListKey(_graphListController, e);
    }

    private void HandleGraphListKey(GraphListController controller, KeyEventArgs e)
    {
        if (e.Handled || IsExecuting || e.OriginalSource is WpfTextBox || Keyboard.FocusedElement is WpfTextBox) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && controller.SelectedItem is { IsEditing: false } item)
        {
            SelectSidebarGraph(controller, item);
            e.Handled = true;
        }
        else controller.HandleKeyDown(e);
        if (!e.Handled) return;
        SaveSectionExpansionForActiveAsset(controller);
        UpdateGraphSectionVisibility();
    }

    private void RenameGraphMenuItem_Click(object sender, RoutedEventArgs e)
    {
        GraphMenuOwner(sender)?.RenameSelected();
    }

    private GraphListController? GraphMenuOwner(object sender)
    {
        if (sender is System.Windows.Controls.MenuItem item &&
            ItemsControl.ItemsControlFromItemContainer(item) is System.Windows.Controls.ContextMenu menu &&
            TryGetActiveEditorSurface() is { } surface)
        {
            if (menu.PlacementTarget == surface.FunctionListBox) return _functionListController;
            if (menu.PlacementTarget == surface.GraphListBox) return _graphListController;
        }
        return _activeAssetController;
    }

    private void DeleteGraphMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GraphMenuOwner(sender) is not { } controller) return;
        controller.DeleteSelected();
        SaveSectionExpansionForActiveAsset(controller);
        UpdateGraphSectionVisibility();
    }

    private void AddFunctionListItem_Click(object sender, RoutedEventArgs e)
    {
        SnapshotActiveAsset();
        SetSessionActiveGraphController(GetOperationEditorSession(), _functionListController, remember: false);
        var item = _functionListController.AddAndRename(snapshotCurrent: false);
        SetSessionActiveGraphController(GetOperationEditorSession(), _functionListController);
        SaveSectionExpansionForActiveAsset(_functionListController);
        MarkCurrentContentDirty();
        UpdateGraphSectionVisibility();
        TryGetActiveEditorSurface()?.ShowGraphDetails(item);
    }

    private void FunctionListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_functionListController.TryGetItemFromMouse(e, out var item))
        {
            SelectSidebarGraph(_functionListController, item);
            e.Handled = true;
            UpdateGraphSectionVisibility();
        }
    }

    private void FunctionListBox_KeyDown(object sender, KeyEventArgs e)
    {
        HandleGraphListKey(_functionListController, e);
    }

    private void FunctionListItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _functionListController.SelectRightClickedItem(sender);
        ActivateGraphListItem(_functionListController, sender, e);
    }

    private void FunctionListItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ActivateGraphListItem(_functionListController, sender, e);
    }

    private void GraphListItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _graphListController.SelectRightClickedItem(sender);
        ActivateGraphListItem(_graphListController, sender, e);
        e.Handled = false;
    }

    private void GraphListItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ActivateGraphListItem(_graphListController, sender, e);
    }

    private void ActivateGraphListItem(GraphListController controller, object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: GraphListItemViewModel item } ||
            item.IsEditing)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject ?? sender as DependencyObject;
        if (source is not null && HasVisualAncestor<WpfTextBox>(source))
            return;
        if (source is not null && HasVisualAncestor<System.Windows.Controls.Primitives.ToggleButton>(source))
            return;

        if (e.ChangedButton == System.Windows.Input.MouseButton.Left) SelectSidebarGraph(controller, item);
        else LoadGraphItem(controller, item, snapshotCurrent: true);
        UpdateGraphSectionVisibility();
    }

    private void SelectSidebarGraph(GraphListController controller, GraphListItemViewModel item)
    {
        if (IsExecuting || item.IsEditing || !CommitEditorInputs()) return;
        LoadGraphItem(controller, item, snapshotCurrent: true);
        TryGetActiveEditorSurface()?.ShowGraphDetails(item);
    }

    internal bool NavigateVariableGraph(EditorSurfaceContext context, GraphListItemViewModel item)
    {
        if (IsExecuting || GetOperationEditorSession()?.SurfaceContext != context || !CommitEditorInputs()) return false;
        var controller = GetControllerFor(item);
        if (!controller.Items.Contains(item)) return false;
        LoadGraphItem(controller, item, snapshotCurrent: true);
        UpdateGraphSectionVisibility();
        return context.ActiveAssetController?.ActiveItem == item;
    }

    private void LoadGraphItem(GraphListController controller, GraphListItemViewModel item, bool snapshotCurrent)
    {
        if (snapshotCurrent && ReferenceEquals(_activeAssetController, controller) && ReferenceEquals(controller.ActiveItem, item))
            return;
        if (snapshotCurrent)
            SnapshotActiveAsset();

        SetSessionActiveGraphController(GetOperationEditorSession(), controller, remember: false);
        controller.LoadItem(item, snapshotCurrent: false, persistAfterLoad: false);
        var session = GetOperationEditorSession();
        SetSessionActiveGraphController(session, controller);

    }

    private void GraphNameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is WpfTextBox { DataContext: GraphListItemViewModel item } tb)
            GetControllerFor(item).HandleRenameKeyDown(tb, e);
    }

    private void GraphNameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is WpfTextBox { DataContext: GraphListItemViewModel item } tb)
            GetControllerFor(item).HandleRenameLostFocus(tb);
    }

    private void LibraryPublishCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox { DataContext: GraphListItemViewModel item })
            return;
        if (_activeContentAsset?.Kind is not ContentAssetKind.FunctionLibrary)
            return;

        if (!item.IsPublicToLibrary && GetOperationEditorSession() is { } session &&
            !CanUnpublish(session, item))
        {
            item.IsPublicToLibrary = true;
            return;
        }
        item.IsDirty = true;
        MarkCurrentContentDirty();
        CheckpointWorkspace();
        SetStatus(item.IsPublicToLibrary
            ? $"已公开到库：{item.Name}"
            : $"已取消公开到库：{item.Name}");
    }

    private GraphListController GetControllerFor(GraphListItemViewModel item) =>
        item.Kind switch
        {
            GraphAssetKind.Function => _functionListController,
            _ => _graphListController,
        };

    private void ToggleEventGraphSection_Click(object sender, RoutedEventArgs e)
    {
        _graphListController.SetSectionExpanded(!_graphListController.IsSectionExpanded);
        SaveSectionExpansionForActiveAsset(_graphListController);
        UpdateGraphSectionVisibility();
    }

    private void ToggleFunctionSection_Click(object sender, RoutedEventArgs e)
    {
        _functionListController.SetSectionExpanded(!_functionListController.IsSectionExpanded);
        SaveSectionExpansionForActiveAsset(_functionListController);
        UpdateGraphSectionVisibility();
    }

    private void SaveSectionExpansionForActiveAsset(GraphListController controller)
    {
        if (_activeContentAsset is null)
            return;

        if (ReferenceEquals(controller, _graphListController))
        {
            _activeContentAsset.EventGraphSectionExpanded = controller.IsSectionExpanded;
            _activeContentAsset.EventGraphSectionHasState = true;
        }
        else if (ReferenceEquals(controller, _functionListController))
        {
            _activeContentAsset.FunctionSectionExpanded = controller.IsSectionExpanded;
            _activeContentAsset.FunctionSectionHasState = true;
        }
    }

    private void UpdateGraphSectionVisibility()
    {
        if (_graphListController is null || _functionListController is null)
            return;

        bool showEvent = _activeContentAsset?.Kind == ContentAssetKind.Script;
        bool showFunction = _activeContentAsset?.Kind is ContentAssetKind.Script or ContentAssetKind.FunctionLibrary;
        if (TryGetActiveEditorSurface() is not { } surface)
        {
            UpdateCompileButtonState();
            return;
        }

        surface.UpdateGraphContext();
        UpdateGraphSection(_graphListController, surface.EventGraphPanel, surface.EventGraphSection, surface.EventGraphSectionToggle, surface.GraphListBox, showEvent);
        UpdateGraphSection(_functionListController, surface.FunctionPanel, surface.FunctionSection, surface.FunctionSectionToggle, surface.FunctionListBox, showFunction);
        surface.EventGraphDirtyBadge.Visibility = showEvent && !_graphListController.IsSectionExpanded && _graphListController.HasCompileDirtyItems ? Visibility.Visible : Visibility.Collapsed;
        surface.FunctionDirtyBadge.Visibility = showFunction && !_functionListController.IsSectionExpanded && _functionListController.HasCompileDirtyItems ? Visibility.Visible : Visibility.Collapsed;
        UpdateLibraryPublishOptionVisibility();
        UpdateCompileButtonState();
        UpdateEditorToolbarVisibility();
    }

    private void UpdateLibraryPublishOptionVisibility()
    {
        bool showFunctions = _activeContentAsset?.Kind == ContentAssetKind.FunctionLibrary;

        foreach (var item in FunctionListItems)
            item.ShowLibraryPublishOption = showFunctions;
    }

    private static void UpdateGraphSection(
        GraphListController controller,
        FrameworkElement panel,
        FrameworkElement header,
        System.Windows.Controls.Button toggle,
        FrameworkElement list,
        bool showSection)
    {
        controller.RefreshSectionExpansion();
        panel.Visibility = showSection ? Visibility.Visible : Visibility.Collapsed;
        header.Visibility = showSection ? Visibility.Visible : Visibility.Collapsed;
        toggle.Tag = controller.IsSectionExpanded;
        list.Visibility = showSection && controller.IsSectionExpanded && controller.ItemCount > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
