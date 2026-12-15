using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    public static readonly DependencyProperty CompactGraphProperty =
        DependencyProperty.Register(nameof(CompactGraph), typeof(bool), typeof(EditorSurfaceControl));
    public static readonly DependencyProperty OverviewGraphProperty =
        DependencyProperty.Register(nameof(OverviewGraph), typeof(bool), typeof(EditorSurfaceControl));
    public bool CompactGraph => (bool)GetValue(CompactGraphProperty);
    public bool OverviewGraph => (bool)GetValue(OverviewGraphProperty);

    private void ZoomLevelChanged(object? sender, EventArgs e)
    {
        bool compact = GraphZoomTransform.ScaleX < 0.70;
        bool overview = GraphZoomTransform.ScaleX < 0.43;
        if (compact != CompactGraph) SetValue(CompactGraphProperty, compact);
        if (overview != OverviewGraph) SetValue(OverviewGraphProperty, overview);
    }

    private double _sidebarWidth = 192;
    private double _inspectorWidth = 336;
    private bool? _sidebarChoice;
    private bool _inspectorChoice = true;
    private bool _focusMode;
    private int _searchIndex;
    private int _graphCount = -1;

    internal void UpdateGraphContext()
    {
        if (Session is null) return;
        UpdateFirstStep();
        int count = Session.GraphListItems.Count + Session.FunctionListItems.Count;
        if (_graphCount == count) return;
        _graphCount = count;
        ApplyPanelVisibility();
    }
    internal bool SidebarOpen => GraphSidebar.Visibility == Visibility.Visible;
    internal bool InspectorOpen => InspectorPanel.Visibility == Visibility.Visible;
    internal bool IsSearchOpen => GraphSearchBar.Visibility == Visibility.Visible;
    internal event Action? PanelStateChanged;

    internal void ApplyLayout(double sidebar, double inspector)
    {
        _sidebarWidth = sidebar;
        _inspectorWidth = inspector;
        ApplyPanelVisibility();
    }

    internal (double Sidebar, double Inspector) ReadLayout() => (_sidebarWidth, _inspectorWidth);

    private void AcceptSplitSizes()
    {
        if (SidebarOpen && GraphSidebarColumn.ActualWidth >= 168)
            _sidebarWidth = GraphSidebarColumn.ActualWidth;
        if (InspectorOpen && InspectorColumn.ActualWidth >= 300)
            _inspectorWidth = InspectorColumn.ActualWidth;
        SurfaceContext?.NotifyLayoutChanged();
    }

    internal void ResetPanels(AppSettings settings)
    {
        _sidebarChoice = null;
        _inspectorChoice = true;
        ApplyLayout(settings.GraphSidebarWidth, settings.InspectorWidth);
    }

    internal void SetPanel(bool sidebar, bool open)
    {
        if (sidebar) _sidebarChoice = open;
        else _inspectorChoice = open;
        ApplyPanelVisibility();
    }

    internal void SetFocusMode(bool enabled)
    {
        if (_focusMode == enabled) return;
        _focusMode = enabled;
        ApplyPanelVisibility();
    }

    internal void ApplyPanelVisibility()
    {
        double width = ActualWidth > 1 ? ActualWidth : 1500;
        bool autoSidebar = width >= 1440 ||
            (Session?.ContentAsset.Kind == ContentAssetKind.FunctionLibrary && Session.FunctionListItems.Count == 0) ||
            (width >= 1140 && (Session?.ContentAsset.Kind == ContentAssetKind.FunctionLibrary ||
                               Session?.GraphListItems.Count + Session?.FunctionListItems.Count > 1));
        bool left = !_focusMode && (_sidebarChoice ?? autoSidebar);
        bool right = !_focusMode && _inspectorChoice;
        double budget = Math.Max(0, width - GraphCanvasColumn.MinWidth - (left ? 7 : 0) - (right ? 7 : 0));
        if (left && right && budget < 468) left = false;
        double leftWidth = left ? Math.Clamp(_sidebarWidth, 168, Math.Max(168, budget - (right ? 300 : 0))) : 0;
        double rightWidth = right ? Math.Clamp(_inspectorWidth, 300, Math.Max(300, budget - leftWidth)) : 0;
        SetPanelColumn(GraphSidebar, GraphSidebarColumn, GraphSidebarSplitter, GraphSidebarSplitterColumn, leftWidth, 168);
        SetPanelColumn(InspectorPanel, InspectorColumn, InspectorSplitter, InspectorSplitterColumn, rightWidth, 300);
        PanelStateChanged?.Invoke();
    }

    private static void SetPanelColumn(UIElement panel, ColumnDefinition column, GridSplitter splitter,
        ColumnDefinition handle, double width, double minimum)
    {
        bool open = width > 0;
        column.MinWidth = open ? minimum : 0;
        column.Width = new GridLength(width);
        handle.MinWidth = open ? 7 : 0;
        handle.Width = new GridLength(handle.MinWidth);
        panel.Visibility = splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void FocusInspector()
    {
        if (NodeTitleTextBox.IsVisible) NodeTitleTextBox.Focus();
        else InspectorScrollViewer.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    internal void ShowSearch()
    {
        SurfaceContext?.CloseNodePalette();
        GraphSearchBar.Visibility = Visibility.Visible;
        UpdateFirstStep();
        GraphSearchBox.Focus();
        GraphSearchBox.SelectAll();
        Search(0);
    }

    internal void CloseSearch()
    {
        GraphSearchBar.Visibility = Visibility.Collapsed;
        UpdateFirstStep();
        GraphViewport.Focus();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Search(0);
    private void SearchPrevious_Click(object sender, RoutedEventArgs e) => Search(-1);
    private void SearchNext_Click(object sender, RoutedEventArgs e) => Search(1);
    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void Search_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.F3)) return;
        Search(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        e.Handled = true;
    }

    private void Search(int step)
    {
        if (Session is null || SurfaceContext is null || !IsSearchOpen) return;
        string query = GraphSearchBox.Text.Trim();
        if (query.Length == 0)
        {
            GraphSearchCount.Text = "名称 / 编号";
            return;
        }
        var results = Session.Nodes.Where(n => n.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            n.NodeNumber.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            n.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            n.NodeTypeKey.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (results.Count == 0)
        {
            GraphSearchCount.Text = "无匹配";
            return;
        }
        _searchIndex = step == 0 ? 0 : (_searchIndex + step + results.Count) % results.Count;
        GraphSearchCount.Text = $"{_searchIndex + 1} / {results.Count}";
        RevealNode(results[_searchIndex]);
    }

    internal void RevealNode(NodeBaseViewModel node)
    {
        if (SurfaceContext is null) return;
        if (!IsExecutionFrozen) SurfaceContext.SelectNode(node);
        SurfaceContext.CanvasPanZoomController.Reveal(node);
    }

    internal void UpdateFirstStep()
    {
        bool blankLibrary = Session?.ContentAsset.Kind == ContentAssetKind.FunctionLibrary && Session.FunctionListItems.Count == 0;
        bool onlyStart = Session?.Nodes.Count == 1 && Session.Nodes[0] is StartNodeViewModel;
        FirstStepHint.Visibility = (onlyStart || blankLibrary) && !IsExecutionFrozen && !IsSearchOpen &&
            NodePalette.Visibility != Visibility.Visible && GraphViewport.ActualHeight > 230
            ? Visibility.Visible : Visibility.Collapsed;
        FirstStepButton.Content = blankLibrary ? "＋ 新建函数" : "＋ 添加第一步";
        FirstStepDescription.Text = blankLibrary ? "此函数库还没有函数" : "选择节点后自动连接到开始节点";
    }

    private void FirstStep_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || Session is null || SurfaceContext is null) return;
        if (Session.ContentAsset.Kind == ContentAssetKind.FunctionLibrary && Session.FunctionListItems.Count == 0)
        {
            AddFunctionListItem_Click(sender, e);
            return;
        }
        if (Session.Nodes.Count != 1 || Session.Nodes[0] is not StartNodeViewModel start ||
            start.FindPin("exec_out") is not { } output) return;
        var position = new System.Windows.Point((start.X + start.Width + 72) * GraphZoomTransform.ScaleX + GraphPanTransform.X,
            start.Y * GraphZoomTransform.ScaleY + GraphPanTransform.Y);
        SurfaceContext.PinConnectionController.OpenPaletteFromPin(output, position);
    }

    private void MultiTool_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || sender is not FrameworkElement { Tag: string tag } ||
            !Enum.TryParse<EditorShortcutAction>(tag, out var action)) return;
        SurfaceContext?.NodeDragSelectionController.ExecuteAction(action);
        GraphViewport.Focus();
    }

    private bool TryEditSummary(MouseButtonEventArgs e)
    {
        if (IsExecutionFrozen || e.ClickCount != 2 || SurfaceContext is null ||
            e.OriginalSource is not TextBlock { Name: "NodeSummary", DataContext: NodeBaseViewModel node } summary ||
            InlineNodeValue.Read(node) is not { } value)
            return false;

        SurfaceContext.SelectNode(node);
        if (node is IfNodeViewModel branch)
        {
            SurfaceContext.InspectorController.ApplyInline(node, (!branch.ConditionValue).ToString());
            return true;
        }

        var location = summary.TranslatePoint(new System.Windows.Point(summary.ActualWidth / 2, 0), GraphViewport);
        Canvas.SetLeft(QuickValueBox, Math.Clamp(location.X - 89, 4, Math.Max(4, GraphViewport.ActualWidth - 182)));
        Canvas.SetTop(QuickValueBox, Math.Clamp(location.Y - 8, 4, Math.Max(4, GraphViewport.ActualHeight - 40)));
        QuickValueBox.DataContext = node;
        QuickValueBox.Text = value;
        QuickValueBox.ToolTip = node.EditHint;
        QuickValueBox.Visibility = Visibility.Visible;
        QuickValueBox.Focus();
        QuickValueBox.SelectAll();
        return true;
    }

    private void QuickValue_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (FinishQuickEdit(e.Key == Key.Enter)) GraphViewport.Focus();
    }

    private void QuickValue_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Switching applications is not an editing decision. Focus may also be null
        // while the inline field first takes focus during the routed mouse event.
        if (e.NewFocus is not null) FinishQuickEdit(commit: true, discardInvalid: true);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (QuickValueBox.IsVisible && !QuickValueBox.IsMouseOver)
            FinishQuickEdit(commit: true, discardInvalid: true);
        base.OnPreviewMouseDown(e);
    }

    internal bool FinishQuickEdit(bool commit, bool discardInvalid = false)
    {
        if (QuickValueBox.DataContext is not NodeBaseViewModel node) return true;
        if (commit && !IsExecutionFrozen && SurfaceContext is not null &&
            Session?.Nodes.Contains(node) == true &&
            !SurfaceContext.InspectorController.ApplyInline(node, QuickValueBox.Text) && !discardInvalid)
        {
            QuickValueBox.SelectAll();
            return false;
        }
        QuickValueBox.ClearValue(DataContextProperty);
        QuickValueBox.Visibility = Visibility.Collapsed;
        return true;
    }
}
