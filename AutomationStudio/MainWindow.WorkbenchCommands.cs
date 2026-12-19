using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using ActionId = AutomationStudioWpf.Interaction.EditorShortcutAction;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private string? LocalKeyLabel(Key key)
    {
        if (key is >= Key.F1 and <= Key.F24) return null;
        var action = _editorCommandRouter.Resolve(key, ModifierKeys.None, false) ??
            _editorCommandRouter.Resolve(key, ModifierKeys.None, true);
        if (action != null) return ShortcutBindingService.Definitions.First(d => d.Action == action).DisplayName;
        return key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Back or Key.Enter or Key.Space ? "导航" : null;
    }

    internal bool EditorOwnsKey(Key key)
    {
        if (IsExecuting) return false;
        if (key is < Key.F1 or > Key.F24)
        {
            if (Keyboard.FocusedElement is TextBoxBase or System.Windows.Controls.ComboBox) return true;
            // Resolve the user's actual shortcuts, not a second hard-coded Q/D/Delete list.
            return LocalKeyLabel(key) != null;
        }
        if (!AssetsMaximized && TryGetActiveEditorSurface()?.HasPendingInput != true) return false;
        return _editorCommandRouter.Resolve(key, ModifierKeys.None, AssetsMaximized)
            is ActionId.TrialRun or ActionId.StepDebug or ActionId.Compile or ActionId.RenameContent;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (_mousePickController.IsActive)
        {
            _mousePickController.HandleKey(CommandInput.ForCapture(e), e.IsRepeat);
            e.Handled = true;
            return;
        }
        var surface = TryGetActiveEditorSurface();
        var key = CommandInput.ForCanvas(e, surface?.GraphViewport);
        if (key == Key.None) return;
        var modifiers = Keyboard.Modifiers;
        if (_scriptHotkeyService.OwnsEditorKey(key, modifiers, _executionController.IsManualDebugRunning))
        {
            e.Handled = true;
            return;
        }
        if (key == Key.F1 && modifiers == ModifierKeys.None && _editorCommandRouter.Resolve(key, modifiers, false) is null)
        {
            if (!e.IsRepeat) ShowHelpForSelection();
            e.Handled = true;
            return;
        }
        var focus = Keyboard.FocusedElement as DependencyObject;

        // Let the sidebar's own F2/Enter handlers win over renaming an asset.
        if (modifiers == ModifierKeys.None && key is Key.F2 or Key.Enter or Key.Space &&
            surface?.VariableList.IsKeyboardFocusWithin == true) return;
        if (key == Key.Escape)
        {
            if (!IsExecuting && surface?.IsQuickEditing == true)
            {
                surface.FinishQuickEdit(commit: false);
                surface.GraphViewport.Focus();
                e.Handled = true;
                return;
            }
            if (CancelDockDrag()) { e.Handled = true; return; }
            if (surface?.CancelFrameGesture() == true) { e.Handled = true; return; }
            if (_executionController.Cancel(ExecutionStopReason.EscapeDebug)) { e.Handled = true; return; }
            if (AssetsMaximized && focus is not TextBoxBase and not System.Windows.Controls.ComboBox)
            {
                SetAssetsMaximized(false);
                e.Handled = true;
                return;
            }
            if (_nodePaletteController.IsOpen) CloseNodePalette();
            else if (_pinConnectionController.IsConnecting) _pinConnectionController.Cancel("已取消连线。");
            else if (_nodeDragSelectionController.HasPointerGesture)
            {
                _nodeDragSelectionController.CancelSelection();
                _nodeDragSelectionController.CancelDrag();
            }
            else if (surface?.IsSearchOpen == true) surface.CloseSearch();
            else if (focus is TextBoxBase or System.Windows.Controls.ComboBox) return;
            else if (_focusMode) ToggleFocusMode();
            else return;
            e.Handled = true;
            return;
        }

        if (surface?.HasFrameGesture == true) { e.Handled = true; return; }
        if (_nodePaletteController.IsOpen || _nodeDragSelectionController.HasPointerGesture || _pinConnectionController.IsConnecting)
            return;
        bool browser = ContentBrowserListBox.IsKeyboardFocusWithin || ContentFolderListBox.IsKeyboardFocusWithin;
        if ((browser || PersonalAssets.IsKeyboardFocusWithin) && focus is not TextBoxBase &&
            FindAncestor<TextBoxBase>(focus) is null && !ContentTypeFilter.IsKeyboardFocusWithin &&
            _editorCommandRouter.Resolve(key, modifiers, false) is ActionId.Undo or ActionId.Redo)
        {
            e.Handled = true;
            if (!e.IsRepeat) ApplyAssetHistory(_editorCommandRouter.Resolve(key, modifiers, false) == ActionId.Redo);
            return;
        }
        var action = _editorCommandRouter.Resolve(key, modifiers, browser);
        if (!browser && key == Key.Tab && modifiers == ModifierKeys.None &&
            ReferenceEquals(focus, surface?.GraphViewport) && focus is not null)
            action = ActionId.AddNode;
        // Text editing owns clipboard, delete, arrows and native edit history. A
        // previous multi-selection must never redirect a canvas delete to assets.
        if (focus is TextBoxBase or System.Windows.Controls.ComboBox ||
            FindAncestor<System.Windows.Controls.ComboBox>(focus) is not null)
        {
            bool functionKey = key is >= Key.F1 and <= Key.F24;
            bool global = action is ActionId.SaveCurrent or ActionId.SaveAll or ActionId.SearchContent or ActionId.SearchGraph or ActionId.FocusMode or
                ActionId.FocusInspector or ActionId.FocusGraphList or ActionId.FocusContentBrowser or ActionId.FocusLog;
            if (!global && !(functionKey && action is (ActionId.Compile or ActionId.TrialRun or
                ActionId.PauseDebug or ActionId.StepDebug))) return;
            if (modifiers == ModifierKeys.None && !functionKey) return;
        }

        if ((DiagnosticsList.IsKeyboardFocusWithin || IssueList.IsKeyboardFocusWithin) && key == Key.C && modifiers == ModifierKeys.Control)
        {
            if (IssueList.IsKeyboardFocusWithin) CopyIssue();
            else CopyDiagnostic();
            e.Handled = true;
            return;
        }

        if (GetFocusedGraphController() is { } controller && action is (null or ActionId.DeleteNodes or ActionId.CopyNodes or ActionId.PasteNodes))
        {
            HandleGraphListKey(controller, e);
            return;
        }

        if (browser) _contentFolderSelectionActive = ContentFolderListBox.IsKeyboardFocusWithin;
        if (action is { } command)
        {
            if (e.IsRepeat && command is not (ActionId.Undo or ActionId.Redo))
            {
                e.Handled = true;
                return;
            }
            if (command is (ActionId.ExtractFunction or ActionId.DuplicateNodes or ActionId.CommentSelection or ActionId.ToggleDisabled or
                ActionId.DeleteAndReconnect or ActionId.ToggleBreakpoint or ActionId.RunFromSelection or
                ActionId.DeleteNodes or ActionId.CopyNodes or ActionId.PasteNodes or ActionId.AddNode
                or ActionId.SelectAllNodes or ActionId.AlignHorizontal or ActionId.AlignVertical) &&
                surface?.GraphViewport.IsKeyboardFocusWithin != true)
                return;
            e.Handled = ExecuteWorkbenchCommand(command, sender is DetachedEditorWindow);
            return;
        }

        if (browser && key == Key.Enter && modifiers == ModifierKeys.None && !IsExecuting &&
            GetSelectedContentAsset() is { } item)
        {
            if (item.IsFolder) EnterContentFolder(item);
            else OpenContentAsset(item);
            e.Handled = true;
        }
        else if (!IsExecuting && surface?.GraphViewport.IsKeyboardFocusWithin == true)
        {
            if (key == Key.Back && modifiers == ModifierKeys.None && _pinConnectionController.DeleteSelectedConnectionPath())
                e.Handled = true;
            else if (!modifiers.HasFlag(ModifierKeys.Control))
                _nodeDragSelectionController.TryMoveSelectedNodesByKeyboard(e);
        }
    }

    private void Workbench_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name } && Enum.TryParse<ActionId>(name, out var action))
            ExecuteWorkbenchCommand(action);
    }

    internal bool ExecuteWorkbenchCommand(ActionId action, bool fromDetached = false)
    {
        if (!CommitEditorInputs()) return true;
        if (AssetsMaximized && !fromDetached)
        {
            if (action == ActionId.RunFromSelection)
            {
                SetStatus("请先打开脚本，再在画布中选择起始节点。");
                return true;
            }
            if (action is ActionId.TrialRun or ActionId.StepDebug or ActionId.Compile)
            {
                string verb = action switch
                {
                    ActionId.Compile => "编译",
                    ActionId.StepDebug => "单步调试",
                    _ => "试跑"
                };
                if (!ActivateBrowserTarget(verb, allowLibrary: action == ActionId.Compile)) return true;
            }
        }
        if (AssetsMaximized && action is ActionId.FocusGraphList or ActionId.FocusInspector or ActionId.SearchGraph or
            ActionId.Undo or ActionId.Redo or ActionId.AddNode or ActionId.FitGraph or ActionId.ResetView or ActionId.ResetZoom)
            SetAssetsMaximized(false);
        var surface = TryGetActiveEditorSurface();
        switch (action)
        {
            case ActionId.PauseDebug:
                if (_executionController.DebugSession is { } running)
                {
                    if (running.PausePending) running.Resume(); else running.Pause();
                    RefreshDebugControls();
                }
                return true;
            case ActionId.TrialRun when _executionController.DebugSession is { } paused:
                paused.Resume();
                RefreshDebugControls();
                return true;
            case ActionId.StepDebug:
                if (_executionController.DebugSession is { } debug)
                {
                    debug.Step();
                    RefreshDebugControls();
                }
                else if (!IsExecuting) _ = RunActiveScriptFromToolbarAsync(new(PauseAtEntry: true));
                return true;
            case ActionId.FocusMode: ToggleFocusMode(); return true;
            case ActionId.ToggleLog: ToggleDrawer(Drawer.Log); return true;
            case ActionId.FocusLog: OpenDrawer(Drawer.Log); LogRichTextBox.Focus(); return true;
            case ActionId.FocusContentBrowser: OpenDrawer(Drawer.Assets); ContentBrowserListBox.Focus(); return true;
            case ActionId.SearchContent:
                OpenDrawer(Drawer.Assets);
                ContentSearchInput.Focus();
                ContentSearchInput.SelectAll();
                return true;
            case ActionId.LocateContent:
                var asset = ContentBrowserListBox.IsKeyboardFocusWithin
                    ? ContentBrowserListBox.SelectedItem as ContentAssetViewModel : _activeContentAsset ?? PreviewScript;
                if (asset?.IsPractice == true) { BrowseLessons(); return true; }
                if (asset is not null)
                {
                    OpenDrawer(Drawer.Assets);
                    LocateContentAsset(asset);
                }
                return true;
        }
        if (surface is not null)
        {
            switch (action)
            {
                case ActionId.FitGraph: _canvasPanZoomController.FitGraphToView(); return true;
                case ActionId.ResetZoom: _canvasPanZoomController.ResetZoom(); return true;
                case ActionId.ResetView: _canvasPanZoomController.ResetView(); return true;
                case ActionId.ToggleGraphSidebar: SetSideVisibility(surface, true, !surface.SidebarOpen); return true;
                case ActionId.ToggleInspector: SetSideVisibility(surface, false, !surface.InspectorOpen); return true;
                case ActionId.FocusGraphList:
                    SetSideVisibility(surface, true, true);
                    (surface.GraphListBox.IsVisible ? surface.GraphListBox : surface.FunctionListBox).Focus();
                    return true;
                case ActionId.FocusInspector:
                    SetSideVisibility(surface, false, true);
                    surface.FocusInspector();
                    return true;
                case ActionId.SearchGraph: surface.ShowSearch(); return true;
            }
        }

        if (IsExecuting || _executionController.IsManualDebugRunning) return true;
        switch (action)
        {
            case ActionId.CopyContent: CopySelectedContentAssets(); return true;
            case ActionId.PasteContent: PasteContentAssetsToCurrentFolder(); return true;
            case ActionId.DeleteContent: DeleteSelectedContentAssets(); return true;
            case ActionId.RenameContent: StartRenameSelectedContentAssetEnhanced(); return true;
            case ActionId.ShowScriptProperties: ShowSelectedScriptProperties(); return true;
            case ActionId.SaveCurrent: SaveCurrentAsset(fromDetached); return true;
            case ActionId.SaveAll: SaveAllAssets(); return true;
            case ActionId.Compile: CompileActiveAsset(showPrompt: false); return true;
            case ActionId.RunFromSelection:
                var selected = _editorService.Nodes.Where(n => n.IsSelected && n.CanBreak && !n.Disabled).Take(2).ToArray();
                if (selected.Length != 1 || _activeAssetController?.ActiveItem is not
                    { Kind: GraphAssetKind.EventGraph, EntryRole: GraphEntryRole.MainEvent } graph)
                    SetStatus("请在主事件图选中一个可执行节点。");
                else _ = RunActiveScriptFromToolbarAsync(new(GraphId: graph.Id, NodeId: selected[0].Id));
                return true;
            case ActionId.TrialRun:
                _ = RunActiveScriptFromToolbarAsync();
                return true;
        }
        if (surface is null) return false;
        // The last deleted function can leave its library with no active graph.
        if (action == ActionId.Undo) { _graphCommandService.Undo(); return true; }
        if (action == ActionId.Redo) { _graphCommandService.Redo(); return true; }
        if (_activeAssetController?.ActiveItem is null) return false;

        switch (action)
        {
            case ActionId.ExtractFunction: surface.SurfaceContext?.ExtractFunction(); break;
            case ActionId.AddNode:
                var viewport = surface.GraphViewport;
                var position = Mouse.GetPosition(viewport);
                if (!viewport.IsMouseOver)
                    position = new System.Windows.Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2);
                OpenNodePalette(position);
                break;
            case ActionId.DeleteNodes when _pinConnectionController.DeleteSelectedConnectionPath(): break;
            default: return _nodeDragSelectionController.ExecuteAction(action);
        }
        return true;
    }

    private string ShortcutText(ActionId action) => _appSettings.EditorShortcuts.GetValueOrDefault(action.ToString()) ?? "";

    private void RefreshCommandHints()
    {
        SaveCurrentMenu.InputGestureText = ShortcutText(ActionId.SaveCurrent);
        SaveAllMenu.InputGestureText = ShortcutText(ActionId.SaveAll);
        foreach (var button in WorkbenchButtons())
        {
            if (button.Tag is not string tag || !Enum.TryParse<ActionId>(tag, out var action)) continue;
            var text = ShortcutBindingService.Definitions.First(d => d.Action == action).DisplayName;
            string key = ShortcutText(action);
            button.ToolTip = key.Length > 0 ? $"{text}    {key}" : text;
        }

        EachBank(() =>
        {
            ContentBrowserPropertiesMenuItem.InputGestureText = ShortcutText(ActionId.ShowScriptProperties);
            ContentBrowserDeleteMenuItem.InputGestureText = ShortcutText(ActionId.DeleteContent);
            ContentBrowserRenameMenuItem.InputGestureText = ShortcutText(ActionId.RenameContent);
        });
    }
}
