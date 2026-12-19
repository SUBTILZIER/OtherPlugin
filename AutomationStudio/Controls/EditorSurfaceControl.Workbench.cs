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
        PositionFirstStep();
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
        RefreshVariableEntry();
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
        GraphSearchResults.ItemsSource = null;
        UpdateFirstStep();
        GraphViewport.Focus();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Search(0);
    private void SearchPrevious_Click(object sender, RoutedEventArgs e) => Search(-1);
    private void SearchNext_Click(object sender, RoutedEventArgs e) => Search(1);
    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void SearchSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Content: string label }) return;
        GraphSearchBox.Text = label;
        GraphSearchBox.Focus();
        GraphSearchBox.SelectAll();
    }

    private void SearchResult_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NodeBaseViewModel node } || Session?.Nodes.Contains(node) != true) return;
        CloseSearch();
        RevealNode(node);
    }

    private void Search_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.F3 or Key.Up or Key.Down)) return;
        Search(e.Key == Key.Up || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        e.Handled = true;
    }

    private void Search(int step)
    {
        if (Session is null || SurfaceContext is null || !IsSearchOpen) return;
        string query = GraphSearchBox.Text.Trim();
        var results = SurfaceContext.SearchNodes(query);
        GraphSearchHint.Visibility = GraphSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchSuggestions.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchNextButton.IsEnabled = SearchPreviousButton.IsEnabled = results.Count > 1;
        bool showResults = results.Count > 1 && GraphViewport.ActualHeight >= 330;
        GraphSearchResults.Visibility = showResults ? Visibility.Visible : Visibility.Collapsed;
        if (!showResults) GraphSearchResults.ItemsSource = null;
        else if (GraphSearchResults.ItemsSource is not List<NodeBaseViewModel> previous || !previous.SequenceEqual(results))
            GraphSearchResults.ItemsSource = results;
        if (results.Count == 0)
        {
            GraphSearchCount.Text = query.Length == 0 ? "" : "无匹配";
            return;
        }
        _searchIndex = step == 0 ? 0 : (_searchIndex + step + results.Count) % results.Count;
        GraphSearchCount.Text = $"{_searchIndex + 1} / {results.Count}";
        var target = results[_searchIndex];
        if (showResults)
        {
            GraphSearchResults.SelectedItem = target;
            GraphSearchResults.ScrollIntoView(target);
        }
        if (!IsExecutionFrozen && (!target.IsSelected || Session.Nodes.Any(n => n != target && n.IsSelected)))
            SurfaceContext.SelectNode(target);
        double width = GraphViewport.ActualWidth;
        double height = Math.Min(results.Count, 5) * (showResults ? 35 : 0) + 74;
        var occlusion = new Rect(Math.Max(0, width - GraphSearchBar.Width - 24), 0, GraphSearchBar.Width + 24, height);
        SurfaceContext.CanvasPanZoomController.Reveal(target, occlusion);
        if (step != 0) GraphSearchBox.Focus();
    }

    internal void RevealNode(NodeBaseViewModel node)
    {
        if (SurfaceContext is null) return;
        if (!IsExecutionFrozen) SurfaceContext.SelectNode(node);
        SurfaceContext.CanvasPanZoomController.Reveal(node);
    }

    private StartNodeViewModel? _emptyGraphStart;

    internal void UpdateFirstStep()
    {
        var start = Session?.Nodes.Count == 1 ? Session.Nodes[0] as StartNodeViewModel : null;
        if (!ReferenceEquals(start, _emptyGraphStart))
        {
            if (_emptyGraphStart is not null)
                System.ComponentModel.PropertyChangedEventManager.RemoveHandler(_emptyGraphStart, StartMoved, "");
            _emptyGraphStart = start;
            if (start is not null)
                System.ComponentModel.PropertyChangedEventManager.AddHandler(start, StartMoved, "");
        }
        bool blankLibrary = Session?.ContentAsset.Kind == ContentAssetKind.FunctionLibrary && Session.FunctionListItems.Count == 0;
        FirstStepHint.Visibility = (start is not null || blankLibrary) && !IsExecutionFrozen && !IsSearchOpen &&
            !IsDrawingFrame && !HasFrameGesture && Session?.EditorService.Frames.Count == 0 &&
            NodePalette.Visibility != Visibility.Visible && GraphViewport.ActualHeight >= 160
            ? Visibility.Visible : Visibility.Collapsed;
        if (FirstStepHint.Visibility != Visibility.Visible) return;
        FirstStepTitle.Text = blankLibrary ? "新建函数" : "添加第一步";
        FirstStepDescription.Text = blankLibrary ? "创建第一个可调用的函数" : "选择动作后自动连线";
        FirstStepButton.ToolTip = blankLibrary ? "在此函数库中创建一个函数" : "选择第一个动作并连接到开始节点";
        System.Windows.Automation.AutomationProperties.SetName(FirstStepButton, FirstStepTitle.Text);
        PositionFirstStep();
    }

    private void StartMoved(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NodeBaseViewModel.X) or nameof(NodeBaseViewModel.Y) or nameof(NodeBaseViewModel.Width))
            PositionFirstStep();
    }

    private void PositionFirstStep()
    {
        if (FirstStepHint.Visibility != Visibility.Visible) return;
        const double margin = 14;
        double width = GraphViewport.ActualWidth, height = GraphViewport.ActualHeight;
        double w = FirstStepButton.Width, h = FirstStepButton.Height;
        double left = (width - w) / 2, top = (height - h) / 2;
        FirstStepWire.Visibility = Visibility.Collapsed;
        if (_emptyGraphStart is { } node && node.FindPin("exec_out") is { } pin)
        {
            var anchor = node.GetPinAnchor(pin);
            double z = GraphZoomTransform.ScaleX;
            double x = (node.X + anchor.X) * z + GraphPanTransform.X;
            double y = (node.Y + anchor.Y) * z + GraphPanTransform.Y;
            if (x + w + 46 < width && y >= h / 2 + margin && y < height - h / 2 - margin && x > 0)
            {
                left = x + Math.Min(80, width - x - w - margin);
                top = y - h / 2;
                FirstStepWire.X1 = x + 8 * z;
                FirstStepWire.X2 = left;
                FirstStepWire.Y1 = FirstStepWire.Y2 = y;
                FirstStepWire.Visibility = Visibility.Visible;
            }
            else
            {
                double above = node.Y * z + GraphPanTransform.Y - h - margin;
                double below = (node.Y + node.Height) * z + GraphPanTransform.Y + margin;
                top = above > margin ? above : below;
                if (top + h > height - margin && above < margin && x >= 0 && x <= width)
                {
                    // Very short viewports: keep the start pin accessible.
                    FirstStepButton.Visibility = Visibility.Collapsed;
                    return;
                }
                top = Math.Clamp(top, margin, Math.Max(margin, height - h - margin));
            }
        }
        FirstStepButton.Visibility = Visibility.Visible;
        Canvas.SetLeft(FirstStepButton, Math.Round(left));
        Canvas.SetTop(FirstStepButton, Math.Round(top));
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
            (start.Y + start.GetPinAnchor(output).Y) * GraphZoomTransform.ScaleY + GraphPanTransform.Y);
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
        if (!IsExecutionFrozen && e.ClickCount == 2 && SurfaceContext is not null &&
            e.OriginalSource is TextBlock { Name: "NodeSummary", DataContext: ValueToolNodeViewModel { IsFormat: true } format })
        {
            SurfaceContext.SelectNode(format);
            FocusPattern();
            return true;
        }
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

        ShowQuickEdit(node, summary, value, null);
        return true;
    }

    internal void ShowQuickEdit(NodeBaseViewModel node, FrameworkElement summary, string value, string? argument)
    {
        if (!FinishPendingInput()) return;
        _editArgument = argument;
        var location = summary.TranslatePoint(new System.Windows.Point(summary.ActualWidth / 2, 0), GraphViewport);
        bool multiline = node is ValueToolNodeViewModel tool && tool.Fields.Any(f => f.Name == argument && f.Multiline);
        double width = Math.Min(multiline ? 256 : 178, Math.Max(70, GraphViewport.ActualWidth - 8));
        QuickValueBox.Width = width;
        QuickValueBox.AcceptsReturn = multiline;
        QuickValueBox.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        QuickValueBox.MinLines = multiline ? 2 : 1;
        QuickValueBox.MaxLines = multiline ? 4 : 1;
        QuickValueBox.VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        Canvas.SetLeft(QuickValueBox, Math.Clamp(location.X - width / 2, 4, Math.Max(4, GraphViewport.ActualWidth - width - 4)));
        Canvas.SetTop(QuickValueBox, Math.Clamp(location.Y - 8, 4, Math.Max(4, GraphViewport.ActualHeight - (multiline ? 105 : 40))));
        QuickValueBox.DataContext = node;
        QuickValueBox.Text = value;
        QuickValueBox.ClearValue(BorderBrushProperty);
        _quickHint = argument is null ? node.EditHint : multiline ? "Enter 确认，Shift+Enter 换行，Esc 放弃" : "Enter 确认，Esc 放弃";
        QuickValueBox.ToolTip = _quickHint;
        QuickValueBox.Visibility = Visibility.Visible;
        QuickValueBox.Focus();
        QuickValueBox.SelectAll();
    }

    private const string NotEditable = "当前引脚已连接，或不再是可编辑状态。";
    private string? _quickHint;
    private bool _finishingQuickEdit;
    private WeakReference<NumericUpDown>? _editingNumber;

    internal void TrackNumberEdit(NumericUpDown number) => _editingNumber = new(number);
    internal bool IsQuickEditing => QuickValueBox.Visibility == Visibility.Visible;
    private NumericUpDown? PendingNumber => _editingNumber != null &&
        _editingNumber.TryGetTarget(out var number) && number.HasPendingInput && IsAncestorOf(number) ? number : null;

    private bool HasDefinitionDraft => DefinitionForm is { Pending: true, IsEnabled: true };
    internal bool HasPendingInput => IsQuickEditing || PendingNumber != null || HasDefinitionDraft || HasGraphNameDraft;
    internal string InputError => IsQuickEditing ? QuickErrorText.Text : PendingNumber?.ErrorMessage ?? DefinitionForm?.Message.Text ?? "";

    private void QuickValue_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape or Key.Tab)) return;
        if (e.Key == Key.Enter && QuickValueBox.AcceptsReturn && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (FinishQuickEdit(e.Key != Key.Escape)) GraphViewport.Focus();
    }

    private void QuickValue_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (QuickError is null || QuickError.Visibility != Visibility.Visible) return;
        QuickValueBox.ClearValue(BorderBrushProperty);
        QuickValueBox.ToolTip = _quickHint;
        QuickError.Visibility = Visibility.Collapsed;
    }

    private void QuickValue_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Focus can be null during activation or an Alt+Tab. Keep the pending editor in that case.
        if (e.NewFocus != null && IsQuickEditing && !IsExecutionFrozen) FinishQuickEdit(commit: true);
    }

    internal bool FinishPendingInput(DependencyObject? mouseTarget = null)
    {
        if (IsExecutionFrozen) return true;
        static bool Inside(FrameworkElement element, DependencyObject? target) =>
            target == element || target is System.Windows.Media.Visual && element.IsAncestorOf(target);
        if (HasGraphNameDraft && !Inside(GraphNameEditor, mouseTarget)) CommitGraphName();
        if (HasDefinitionDraft && !Inside(VariableDetails, mouseTarget) && !CommitDefinition()) return false;
        if (IsQuickEditing && !Inside(QuickValueBox, mouseTarget) && !FinishQuickEdit(commit: true))
            return false;
        return PendingNumber is not { } number || Inside(number, mouseTarget) || number.Commit();
    }

    internal void RevealPendingInput()
    {
        if (IsQuickEditing)
        {
            QuickValueBox.Focus();
            QuickValueBox.SelectAll();
        }
        else if (HasDefinitionDraft && DefinitionForm is { } form)
        {
            form.Message.BringIntoView();
            if (!form.IsKeyboardFocusWithin) form.NameBox.Focus();
        }
        else if (PendingNumber is { } number)
        {
            number.BringIntoView();
            number.Input.Focus();
            number.Input.SelectAll();
        }
    }

    internal bool FinishQuickEdit(bool commit)
    {
        if (!IsQuickEditing || _finishingQuickEdit) return true;
        _finishingQuickEdit = true;
        try
        {
            if (commit && QuickValueBox.DataContext is NodeBaseViewModel node &&
                Session?.Nodes.Contains(node) == true && CommitQuickValue(node) is { } problem)
            {
                QuickValueBox.SetResourceReference(BorderBrushProperty, "ValidationErrorBrush");
                QuickErrorText.Text = problem + "  Esc 放弃本次输入";
                QuickValueBox.ToolTip = QuickErrorText.Text;
                double width = Math.Max(40, GraphViewport.ActualWidth - 8);
                QuickError.MaxWidth = Math.Min(300, width);
                QuickError.Visibility = Visibility.Visible;
                QuickError.Measure(new System.Windows.Size(width, double.PositiveInfinity));
                double x = Canvas.GetLeft(QuickValueBox), y = Canvas.GetTop(QuickValueBox);
                double bottom = y + Math.Max(32, QuickValueBox.ActualHeight) + 4;
                double top = bottom + QuickError.DesiredSize.Height <= GraphViewport.ActualHeight
                    ? bottom : y - QuickError.DesiredSize.Height - 4;
                Canvas.SetLeft(QuickError, Math.Max(4, Math.Min(x, width - QuickError.DesiredSize.Width + 4)));
                Canvas.SetTop(QuickError, Math.Max(4, top));
                QuickValueBox.SelectAll();
                return false;
            }
            _editArgument = null;
            QuickError.Visibility = QuickValueBox.Visibility = Visibility.Collapsed;
            QuickValueBox.ClearValue(DataContextProperty);
            return true;
        }
        finally { _finishingQuickEdit = false; }
    }

    private string? CommitQuickValue(NodeBaseViewModel node)
    {
        if (IsExecutionFrozen || SurfaceContext == null) return NotEditable;
        if (_editArgument is not { } arg) return SurfaceContext.InspectorController.ApplyInline(node, QuickValueBox.Text);
        if (node is NumberNodeViewModel number) return CommitQuickArgument(number, arg);
        if (node is ValueToolNodeViewModel tool) return CommitToolArgument(tool, arg);
        if (node is FlowNodeViewModel flow)
        {
            if (flow.FindPin(arg)?.HasConnection != false) return NotEditable;
            string text = QuickValueBox.Text;
            if (flow.Fields.First(f => f.Name == arg).Number is { } spec)
            {
                if (!int.TryParse(text, out int n)) return "请输入 32 位整数。";
                if (spec.Check(n) is { } error) return error;
                text = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return SurfaceContext.InspectorController.ApplyExternal(flow, () => flow.SetDefault(arg,text)) ? null : NotEditable;
        }
        if (node is not IterationNodeViewModel range || range.FindPin(arg)?.HasConnection != false) return NotEditable;
        if (!int.TryParse(QuickValueBox.Text, out int value)) return "请输入整数。";
        if (arg == "step" && value == 0) return "步长不能为 0。";
        return SurfaceContext.InspectorController.ApplyExternal(range, () => range.SetBound(arg, value))
            ? null : NotEditable;
    }
}
