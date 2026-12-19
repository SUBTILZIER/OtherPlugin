using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using WpfBorder = System.Windows.Controls.Border;
using WpfButton = System.Windows.Controls.Button;
using WpfMenuItem = System.Windows.Controls.MenuItem;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfPopup = System.Windows.Controls.Primitives.Popup;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private UIElement? _emptyEditorPanelDefaultChild;
    private void EditorSessionTab_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<WpfButton>(e.OriginalSource as DependencyObject) is not null)
            return;
        if (sender is not WpfBorder { DataContext: EditorSessionViewModel session })
            return;

        _draggedEditorSession = session;
        _editorSessionDragStart = e.GetPosition(this);
        _isEditorSessionDrag = false;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void EditorSessionTab_PreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_draggedEditorSession is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _editorSessionDragStart.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(pos.Y - _editorSessionDragStart.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var screenPos = PointToScreen(pos);
            bool willDetach = !IsScreenPointInsideEditorWindowBar(screenPos);
            _isEditorSessionDrag = true;
            StartEditorSessionDragPreview(_draggedEditorSession);
            UpdateEditorSessionDragPreview(pos, willDetach);
            e.Handled = true;
        }
    }

    private void EditorSessionTab_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement element && element.IsMouseCaptured)
            element.ReleaseMouseCapture();
        StopEditorSessionDragPreview();

        var session = _draggedEditorSession;
        _draggedEditorSession = null;

        if (session is null)
            return;

        if (_isEditorSessionDrag)
        {
            var screenPos = PointToScreen(e.GetPosition(this));
            if (!IsScreenPointInsideEditorWindowBar(screenPos))
                DetachEditorSession(session, screenPos);
            else
                ActivateEditorSessionFromMainTab(session);
        }
        else
        {
            ActivateEditorSessionFromMainTab(session);
        }

        _isEditorSessionDrag = false;
        e.Handled = true;
    }

    private void EditorSessionCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { DataContext: EditorSessionViewModel session })
            CloseEditorSession(session);
        e.Handled = true;
    }

    private void EditorSessionCloseMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuSession(sender) is { } session)
            CloseEditorSession(session);
    }

    private void EditorSessionDetachMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuSession(sender) is { } session)
            DetachEditorSession(session);
    }

    private void EditorSessionCloseAllMenuItem_Click(object sender, RoutedEventArgs e)
    {
        CloseMainEditorSessions();
    }

    private void EditorSessionCloseRightMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuSession(sender) is { } session)
            CloseEditorSessionsToRight(session);
    }

    private void DetachEditorSession(EditorSessionViewModel session, WpfPoint? screenPos = null)
    {
        if (IsExecuting || !_editorSessions.Contains(session)) return;
        if (session.DetachedWindow is null)
        {
            session.DetachedWindow = new DetachedEditorWindow(
                session,
                this,
                DockEditorSessionToTab,
                CloseEditorSession,
                HandleDetachedEditorPreviewMouseDown);
            _scriptHotkeyService.TrackEditor(session.DetachedWindow);
            session.DetachedWindow.Activated += (_, _) =>
            {
                if (!IsExecuting && _editorSessions.Contains(session))
                    ActivateEditorSessionForSurfaceInteraction(session);
            };
            session.DetachedWindow.PreviewKeyDown += (_, e) =>
            {
                if (ReferenceEquals(session, _activeEditorSession) || ActivateEditorSessionForSurfaceInteraction(session))
                    Window_PreviewKeyDown(session.DetachedWindow!, e);
            };
        }

        var fallbackMainSession = _lastMainEditorSession;
        if (session.DockMode != EditorDockMode.Detached)
        {
            fallbackMainSession = _mainEditorSessions.LastOrDefault(item => !ReferenceEquals(item, session));
            if (ReferenceEquals(session, _activeEditorSession))
                _lastMainEditorSession = fallbackMainSession;
        }

        session.DockMode = EditorDockMode.Detached;
        if (screenPos is { } pos)
        {
            var logical = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.Transform(pos) ?? pos;
            double x = SystemParameters.VirtualScreenLeft;
            double y = SystemParameters.VirtualScreenTop;
            session.DetachedWindow.Left = Math.Clamp(logical.X - session.DetachedWindow.Width / 2,
                x, x + Math.Max(0, SystemParameters.VirtualScreenWidth - session.DetachedWindow.Width));
            session.DetachedWindow.Top = Math.Clamp(logical.Y - 18, y,
                y + Math.Max(0, SystemParameters.VirtualScreenHeight - session.DetachedWindow.Height));
        }

        if (fallbackMainSession is not null &&
            _editorSessions.Contains(fallbackMainSession) &&
            fallbackMainSession.DockMode != EditorDockMode.Detached)
        {
            ActivateEditorSessionFromMainTab(fallbackMainSession);
        }
        else
        {
            _lastMainEditorSession = null;
            HideMainEditorSurfaceHostOnly();
        }

        AttachSessionSurfaceToDetachedWindow(session, session.DetachedWindow);
        if (!session.DetachedWindow.IsVisible)
            session.DetachedWindow.Show();
        ActivateEditorSessionFromDetachedWindow(session);
        session.DetachedWindow.Activate();
        SetStatus($"已独立窗口：{session.ContentAsset.Name}");
    }

    private void DockEditorSessionToTab(EditorSessionViewModel session)
    {
        if (IsExecuting || !_editorSessions.Contains(session)) return;
        if (session.DetachedWindow is { } floating)
        {
            session.Width = floating.RestoreBounds.Width;
            session.Height = floating.RestoreBounds.Height;
        }
        session.DockMode = EditorDockMode.Tab;
        session.DetachedWindow?.CloseFromOwner();
        session.DetachedWindow = null;
        ActivateEditorSessionFromMainTab(session);
        SetStatus($"已停靠窗口：{session.ContentAsset.Name}");
    }

    private void ActivateEditorSessionFromMainTab(EditorSessionViewModel session, GraphListItemViewModel? targetGraph = null, GraphAssetKind? targetKind = null)
    {
        SetAssetsMaximized(false);
        _lastMainEditorSession = session;
        RestoreMainEditorDefaultPanel();
        if (targetGraph is null && targetKind is null && TryActivateLoadedMainTabSession(session))
            return;

        ActivateEditorSession(session, targetGraph, targetKind);
    }

    private bool TryActivateLoadedMainTabSession(EditorSessionViewModel session)
    {
        if (_executionController?.IsManualDebugRunning == true)
        {
            SetStatus("执行中，不能切换编辑窗口。");
            return true;
        }

        if (session.DockMode == EditorDockMode.Detached)
            return false;

        if (session.SurfaceContext is not { IsConfigured: true } context)
            return false;

        // Main tabs are view activation only. Do not reload the graph or persist
        // graph-library.json here; loaded sessions already own their surface state.
        // A controller can survive deletion of its last item. A cached blank
        // surface is not a loaded graph: use normal activation to restore the tab.
        if (context.ActiveAssetController is not { ActiveItem: { } active } controller ||
            !GetCollectionForKind(session, controller.AssetKind).Contains(active))
            return false;

        if (ReferenceEquals(session, _activeEditorSession))
        {
            _lastMainEditorSession = session;
            ShowEditorSurfaceForSession(session);
            ApplyEditorSurfaceContext(context);
            UpdateGraphSectionVisibility();
            UpdateEditorSessionChrome();
            return true;
        }

        CommitCurrentSessionToAsset();

        if (_activeEditorSession is not null)
            _activeEditorSession.IsActive = false;

        _activeEditorSession = session;
        _activeEditorSession.IsActive = true;
        _activeContentAsset = session.ContentAsset;
        _editorService = session.EditorService;
        _nodeFactory = session.NodeFactory;

        ShowEditorSurfaceForSession(session);
        if (!ReferenceEquals(ContentBrowserListBox.SelectedItem, session.ContentAsset))
            ContentBrowserListBox.SelectedItem = session.ContentAsset;

        AttachActiveEditorService(_editorService);
        RebuildExecutionController();
        ApplyEditorSurfaceContext(context);
        AttachGraphCollectionChangeHandlers();
        UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
        SetStatus($"已切换窗口：{session.ContentAsset.Name}");
        return true;
    }

    internal void DetachedCommand(EditorSessionViewModel session, EditorShortcutAction action)
    {
        if (!_editorSessions.Contains(session)) return;
        if (ReferenceEquals(_activeEditorSession, session) || ActivateEditorSessionForSurfaceInteraction(session))
            ExecuteWorkbenchCommand(action, fromDetached: true);
    }

    private void ActivateEditorSessionFromDetachedWindow(EditorSessionViewModel session)
    {
        ActivateEditorSessionForSurfaceInteraction(session);
    }

    private void HandleDetachedEditorPreviewMouseDown(EditorSessionViewModel session, MouseButtonEventArgs e)
    {
        HandleEditorSurfacePreviewMouseDown(session.Surface, e);
    }

    private Rect GetMainWindowScreenRect()
    {
        var topLeft = PointToScreen(new WpfPoint(0, 0));
        var bottomRight = PointToScreen(new WpfPoint(Math.Max(0, ActualWidth), Math.Max(0, ActualHeight)));
        return new Rect(topLeft, bottomRight);
    }

    private bool IsScreenPointInsideEditorWindowBar(WpfPoint screenPos)
    {
        if (EditorWindowBar.ActualWidth <= 0 || EditorWindowBar.ActualHeight <= 0)
            return false;

        var topLeft = EditorWindowBar.PointToScreen(new WpfPoint(0, 0));
        var bottomRight = EditorWindowBar.PointToScreen(new WpfPoint(EditorWindowBar.ActualWidth, EditorWindowBar.ActualHeight));
        return new Rect(topLeft, bottomRight).Contains(screenPos);
    }

    private void StartEditorSessionDragPreview(EditorSessionViewModel session)
    {
        if (_editorSessionDragPreviewPopup is not null)
            return;

        var title = new TextBlock
        {
            Text = session.DisplayTitle,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ThemeResourceHelper.SetResource(title, TextBlock.ForegroundProperty, "EditorTextBrightBrush");

        var hint = new TextBlock
        {
            Text = "拖离标签栏创建独立窗口",
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0),
        };
        ThemeResourceHelper.SetResource(hint, TextBlock.ForegroundProperty, "EditorMutedTextBrush");

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(hint);
        var previewBorder = new Border
        {
            Width = 220,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        ThemeResourceHelper.SetResource(previewBorder, WpfBorder.BorderBrushProperty, "AccentBrush");
        ThemeResourceHelper.SetResource(previewBorder, WpfBorder.BackgroundProperty, "EditorToolTipBackgroundBrush");

        _editorSessionDragPreviewPopup = new WpfPopup
        {
            PlacementTarget = this,
            Placement = System.Windows.Controls.Primitives.PlacementMode.RelativePoint,
            AllowsTransparency = true,
            IsHitTestVisible = false,
            Child = previewBorder,
        };
        _editorSessionDragPreviewPopup.IsOpen = true;
    }

    private void UpdateEditorSessionDragPreview(WpfPoint position, bool willDetach)
    {
        if (_editorSessionDragPreviewPopup is null)
            return;

        _editorSessionDragPreviewPopup.HorizontalOffset = position.X + 18;
        _editorSessionDragPreviewPopup.VerticalOffset = position.Y + 18;
        if (_editorSessionDragPreviewPopup.Child is Border border &&
            border.Child is StackPanel stack &&
            stack.Children.Count > 1 &&
            stack.Children[1] is TextBlock hint)
        {
            hint.Text = willDetach ? "释放后成为独立窗口" : "留在标签栏内切换窗口";
            ThemeResourceHelper.SetResource(hint, TextBlock.ForegroundProperty, willDetach ? "EditorSelectedAccentBrush" : "EditorMutedTextBrush");
        }
    }

    private void StopEditorSessionDragPreview()
    {
        if (_editorSessionDragPreviewPopup is null)
            return;

        _editorSessionDragPreviewPopup.IsOpen = false;
        _editorSessionDragPreviewPopup = null;
    }

    private void RestoreMainEditorDefaultPanel()
    {
        EnsureEmptyEditorPanelDefaultChild();
        if (!ReferenceEquals(EmptyEditorPanel.Child, _emptyEditorPanelDefaultChild))
            EmptyEditorPanel.Child = _emptyEditorPanelDefaultChild;
        if (_activeEditorSession is not null)
            EmptyEditorPanel.Visibility = Visibility.Collapsed;
    }

    private void EnsureEmptyEditorPanelDefaultChild()
    {
        _emptyEditorPanelDefaultChild ??= EmptyEditorPanel.Child;
    }

    private static EditorSessionViewModel? GetMenuSession(object sender) =>
        sender is WpfMenuItem { DataContext: EditorSessionViewModel session } ? session : null;

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        var current = source;
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeUtility.GetParent(current);
        }
        return null;
    }
}
