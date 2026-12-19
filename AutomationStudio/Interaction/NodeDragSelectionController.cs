using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Point = System.Windows.Point;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace AutomationStudioWpf.Interaction;

public sealed class NodeDragSelectionController
{
    private const double GridSize = NodeBaseViewModel.GridStep;

    private readonly GraphEditorService _editorService;
    private readonly GraphCommandService _commandService;
    private readonly NodeClipboardService _clipboardService;
    private readonly NodeFactory _nodeFactory;
    private readonly FrameworkElement _graphViewport;
    private readonly FrameworkElement _selectionRectangle;
    private readonly Func<Point, Point> _viewportToGraph;
    private readonly Action<NodeBaseViewModel?> _loadInspector;
    private readonly Action _fitGraphToView;
    private readonly Action _ensureCanvasLargeEnough;
    private readonly Action _markDirty;
    private readonly Action _clearConnectionSelection;
    private readonly Action<string> _setStatus;

    private NodeBaseViewModel? _dragNode;
    private List<(NodeBaseViewModel Node, double X, double Y)> _dragGroup = [];
    private UIElement? _dragCapture;
    private Point _pressPoint;
    private Point _pressGraphPoint;
    private Point _dragOrigin;
    private bool _dragStarted;
    private bool _collapseSelectionOnClick;
    private HashSet<string> _additiveSelection = [];
    private bool _isSelecting;
    private bool _dragFrameQueued;
    private Point _pendingDragPoint;
    private ConnectionPathViewModel? _dropTarget;
    private static readonly System.Windows.Media.Pen WireHit = new(System.Windows.Media.Brushes.Black, 24);
    private Point _selectionStart;
    private Rect? _lastMarquee;
    internal Action? DrawFrameRequested { get; set; }

    public NodeDragSelectionController(
        GraphEditorService editorService,
        GraphCommandService commandService,
        NodeClipboardService clipboardService,
        NodeFactory nodeFactory,
        FrameworkElement graphViewport,
        FrameworkElement selectionRectangle,
        Func<Point, Point> viewportToGraph,
        Action<NodeBaseViewModel?> loadInspector,
        Action fitGraphToView,
        Action ensureCanvasLargeEnough,
        Action markDirty,
        Action clearConnectionSelection,
        Action<string> setStatus)
    {
        _editorService = editorService;
        _commandService = commandService;
        _clipboardService = clipboardService;
        _nodeFactory = nodeFactory;
        _graphViewport = graphViewport;
        _selectionRectangle = selectionRectangle;
        _viewportToGraph = viewportToGraph;
        _loadInspector = loadInspector;
        _fitGraphToView = fitGraphToView;
        _ensureCanvasLargeEnough = ensureCanvasLargeEnough;
        _markDirty = markDirty;
        _clearConnectionSelection = clearConnectionSelection;
        _setStatus = setStatus;
    }

    public Point LastMousePosition { get; private set; }

    public bool IsCanvasFocusActive { get; private set; }

    public bool IsDragging => _dragStarted;
    public bool HasPointerGesture => _dragNode is not null || _isSelecting;

    public bool IsSelecting => _isSelecting;

    public void SetCanvasFocusActive(bool active) => IsCanvasFocusActive = active;

    public void SelectNode(NodeBaseViewModel? node)
    {
        _clearConnectionSelection();
        ClearSelection();
        if (node is not null)
            node.IsSelected = true;

        _loadInspector(node);
    }

    public void ClearSelection()
    {
        _lastMarquee = null;
        _editorService.SelectedFrameId = null;
        foreach (var node in _editorService.Nodes)
            node.IsSelected = false;
    }

    public bool HandleNodeCardMouseDown(object sender, WpfMouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not NodeBaseViewModel node)
            return false;

        IsCanvasFocusActive = true;
        SelectNode(node);
        e.Handled = true;
        return true;
    }

    public bool BeginNodeDrag(object sender, WpfMouseButtonEventArgs e, bool isConnecting)
    {
        if (isConnecting) return false;
        if (IsPinInteractionSource(e.OriginalSource as DependencyObject)) return false;
        if (sender is not FrameworkElement element || element.DataContext is not NodeBaseViewModel node)
            return false;

        IsCanvasFocusActive = true;
        _graphViewport.Focus();
        _lastMarquee = null;
        _editorService.SelectedFrameId = null;
        var modifiers = Keyboard.Modifiers;
        _collapseSelectionOnClick = node.IsSelected && (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
        {
            _clearConnectionSelection();
            node.IsSelected = (modifiers & ModifierKeys.Control) == 0 || !node.IsSelected;
            _loadInspector(_editorService.Nodes.FirstOrDefault(n => n.IsSelected));
            if (!node.IsSelected)
            {
                e.Handled = true;
                return true;
            }
        }
        else if (!node.IsSelected)
            SelectNode(node);

        _pressPoint = e.GetPosition(_graphViewport);
        _pressGraphPoint = _viewportToGraph(_pressPoint);
        _dragOrigin = new Point(node.X, node.Y);
        _dragNode = node;
        _dragStarted = false;
        _dragFrameQueued = false;
        _dragGroup = _editorService.Nodes.Where(n => n.IsSelected).Select(n => (n, n.X, n.Y)).ToList();
        _dragCapture = element;
        element.LostMouseCapture += DragCaptureLost;
        element.CaptureMouse();
        e.Handled = true;
        return true;
    }

    public void MoveNodeDrag(WpfMouseEventArgs e, bool isConnecting)
    {
        if (isConnecting) return;
        if (_dragNode is null || e.LeftButton != MouseButtonState.Pressed) return;

        UpdateDrag(e.GetPosition(_graphViewport));
    }

    internal static bool BeyondDragThreshold(Vector delta) =>
        Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;

    internal void UpdateDrag(Point viewportPoint)
    {
        if (_dragNode is null || (!_dragStarted && !BeyondDragThreshold(viewportPoint - _pressPoint)))
            return;
        _dragStarted = true;
        _pendingDragPoint = _viewportToGraph(viewportPoint);
        QueueDragFrame();
    }

    private void DragCaptureLost(object sender, System.Windows.Input.MouseEventArgs e) => CancelDrag();

    public void EndNodeDrag(object sender)
    {
        if (_dragNode is null) return;
        if (_dragStarted)
        {
            ApplyPendingDragFrame();
            bool inserted = false;
            if (_dropTarget is { } target && _dragGroup.Count == 1 && _editorService.ConnectionPaths.Contains(target))
            {
                var before = _commandService.Capture();
                var old = before.Nodes.Single(n => n.Id == _dragNode.Id);
                old.X = _dragOrigin.X;
                old.Y = _dragOrigin.Y;
                var wire = target.FindNearestConnection(_pendingDragPoint);
                inserted = _editorService.InsertExecutionNode(wire, _dragNode, existing: true);
                if (inserted)
                    _commandService.RecordApplied("拖入执行线", before, _commandService.Capture());
            }
            if (!inserted && _commandService.RecordMove("移动节点", _dragGroup))
                _markDirty();
        }
        if (!_dragStarted && _collapseSelectionOnClick && _dragGroup.Count > 1)
            SelectNode(_dragNode);
        ResetDrag();
    }

    private void ResetDrag()
    {
        if (_dragCapture is { } capture)
        {
            capture.LostMouseCapture -= DragCaptureLost;
            if (capture.IsMouseCaptured) capture.ReleaseMouseCapture();
            _dragCapture = null;
        }
        SetDropTarget(null);
        _dragNode = null;
        _dragGroup.Clear();
        _dragFrameQueued = false;
        _dragStarted = false;
    }

    public void BeginSelection(WpfMouseButtonEventArgs e)
    {
        IsCanvasFocusActive = true;
        _graphViewport.Focus();
        _additiveSelection.Clear();
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
            _additiveSelection.UnionWith(_editorService.Nodes.Where(n => n.IsSelected).Select(n => n.Id));
        else
            SelectNode(null);

        _isSelecting = true;
        _selectionStart = _viewportToGraph(e.GetPosition(_graphViewport));
        Canvas.SetLeft(_selectionRectangle, _selectionStart.X);
        Canvas.SetTop(_selectionRectangle, _selectionStart.Y);
        _selectionRectangle.Width = 0;
        _selectionRectangle.Height = 0;
        _selectionRectangle.Visibility = Visibility.Visible;
        _graphViewport.CaptureMouse();
        e.Handled = true;
    }

    public void UpdateMousePosition(WpfMouseEventArgs e)
    {
        LastMousePosition = _viewportToGraph(e.GetPosition(_graphViewport));
    }

    public void UpdateSelectionRectangle()
    {
        if (!_isSelecting) return;

        var current = LastMousePosition;
        var left = Math.Min(current.X, _selectionStart.X);
        var top = Math.Min(current.Y, _selectionStart.Y);
        var width = Math.Abs(current.X - _selectionStart.X);
        var height = Math.Abs(current.Y - _selectionStart.Y);

        Canvas.SetLeft(_selectionRectangle, left);
        Canvas.SetTop(_selectionRectangle, top);
        _selectionRectangle.Width = width;
        _selectionRectangle.Height = height;
    }

    public bool CompleteSelection(WpfMouseButtonEventArgs e)
    {
        if (!_isSelecting) return false;

        _isSelecting = false;
        _graphViewport.ReleaseMouseCapture();

        var selectionBounds = new Rect(
            Canvas.GetLeft(_selectionRectangle),
            Canvas.GetTop(_selectionRectangle),
            _selectionRectangle.Width,
            _selectionRectangle.Height);

        _selectionRectangle.Visibility = Visibility.Collapsed;
        ApplySelection(selectionBounds);
        e.Handled = true;
        return true;
    }

    public void CancelSelection()
    {
        if (!_isSelecting) return;

        _isSelecting = false;
        if (_graphViewport.IsMouseCaptured) _graphViewport.ReleaseMouseCapture();
        _selectionRectangle.Visibility = Visibility.Collapsed;
    }

    public void CancelDrag()
    {
        if (_dragStarted)
        {
            foreach (var (node, x, y) in _dragGroup)
            {
                node.X = x;
                node.Y = y;
            }
        }
        ResetDrag();
    }

    internal EditorCommandRouter Router { get; set; } = new();
    internal Func<bool>? AllowNodeRemoval { get; set; }
    internal Func<IReadOnlyList<NodeBaseViewModel>,
        IReadOnlyList<(string SourceId, string SourcePin, string TargetId, string TargetPin)>, bool>? AllowPaste { get; set; }

    public bool HandleKeyDown(WpfKeyEventArgs e)
    {
        var key = CommandInput.ForCanvas(e, _graphViewport);
        if (key == Key.None) return false;
        var action = Router.Resolve(key, Keyboard.Modifiers, browser: false);
        if (action.HasValue && ExecuteAction(action.Value))
        {
            e.Handled = true;
            return true;
        }

        return TryMoveSelectedNodesByKeyboard(e);
    }

    internal bool ExecuteAction(EditorShortcutAction action)
    {
        switch (action)
        {
            case EditorShortcutAction.DeleteNodes:
                if (_editorService.SelectedFrameId is { } frame)
                {
                    _commandService.Execute("移除注释框", () => GraphFrames.Remove(_editorService,frame));
                    _markDirty();
                    SelectNode(null);
                    _setStatus("已移除注释框，框内节点和内层注释均已保留。");
                    return true;
                }
                if (!_editorService.Nodes.Any(n => n.IsSelected && n.CanDelete)) return false;
                if (AllowNodeRemoval?.Invoke() == false) return true;
                _commandService.Execute("删除节点", _editorService.RemoveSelectedNodes);
                SelectNode(null);
                break;
            case EditorShortcutAction.DuplicateNodes: DuplicateNodes(); break;
            case EditorShortcutAction.CommentSelection: AnnotateSelection(); break;
            case EditorShortcutAction.ToggleDisabled: ToggleState(disable: true); break;
            case EditorShortcutAction.ToggleBreakpoint: ToggleState(disable: false); break;
            case EditorShortcutAction.DeleteAndReconnect:
                if (AllowNodeRemoval?.Invoke() == false) return true;
                bool removed = false;
                _commandService.Execute("删除并接续执行线", () => removed = _editorService.DeleteAndReconnect());
                if (removed) SelectNode(null);
                else _setStatus("只可接续一条完整的执行链，且选中节点没有外部数据输出。");
                break;
            case EditorShortcutAction.CopyNodes: CopySelectedNodes(); break;
            case EditorShortcutAction.PasteNodes: PasteNodesAtMouse(); break;
            case EditorShortcutAction.FitGraph: _fitGraphToView(); break;
            case EditorShortcutAction.AutoArrange: ArrangeNodes(); break;
            case EditorShortcutAction.AlignHorizontal: AlignSelectedNodesHorizontal(); break;
            case EditorShortcutAction.AlignVertical: AlignSelectedNodesVertical(); break;
            case EditorShortcutAction.SelectAllNodes:
                _lastMarquee = null;
                _editorService.SelectedFrameId = null;
                _clearConnectionSelection();
                foreach (var node in _editorService.Nodes) node.IsSelected = true;
                _loadInspector(_editorService.Nodes.FirstOrDefault());
                break;
            default: return false;
        }
        return true;
    }

    internal void ApplySelection(Rect selectionBounds)
    {
        _lastMarquee = selectionBounds.Width >= 20 && selectionBounds.Height >= 20 ? selectionBounds : null;
        _editorService.SelectedFrameId = null;
        var selectedNodes = new List<NodeBaseViewModel>();
        foreach (var node in _editorService.Nodes)
        {
            var nodeBounds = new Rect(node.X, node.Y, node.Width, node.Height);
            var isSelected = _additiveSelection.Contains(node.Id) || selectionBounds.IntersectsWith(nodeBounds);
            node.IsSelected = isSelected;
            if (isSelected)
                selectedNodes.Add(node);
        }

        _loadInspector(selectedNodes.FirstOrDefault());
        _setStatus(selectedNodes.Count == 0 ? "未选中任何节点。" : $"已框选 {selectedNodes.Count} 个节点。");
    }

    private void ToggleState(bool disable)
    {
        var nodes = _editorService.Nodes.Where(n => n.IsSelected && (disable ? n.CanDisable : n.CanBreak)).ToList();
        if (nodes.Count == 0)
        {
            _setStatus(disable ? "请选中具有单一执行出口的动作节点。" : "请选中可执行的节点。");
            return;
        }
        bool next = nodes.Any(n => !(disable ? n.Disabled : n.Breakpoint));
        _commandService.Execute(disable ? "切换禁用" : "切换断点", () =>
        {
            foreach (var n in nodes)
            {
                if (disable) n.Disabled = next;
                else n.Breakpoint = next;
            }
            if (disable) _editorService.NotifyMetadataChanged(); else _markDirty();
        });
        _loadInspector(_editorService.Nodes.FirstOrDefault(n => n.IsSelected));
        _setStatus(disable ? $"已{(next ? "禁用" : "启用")} {nodes.Count} 个节点。"
            : $"已{(next ? "添加" : "移除")} {nodes.Count} 个断点。断点仅限手动调试。");
    }

    private void AnnotateSelection()
    {
        var nodes = _editorService.Nodes.Where(n => n.IsSelected).ToArray();
        if (nodes.Length == 0 && _editorService.SelectedFrameId is null && _lastMarquee is null &&
            DrawFrameRequested is { } request)
        {
            request();
            return;
        }
        var frame = GraphFrames.Wrap(_editorService,nodes,_lastMarquee,LastMousePosition);
        _lastMarquee = null;
        _commandService.Execute("添加注释框", () => GraphFrames.Put(_editorService,frame));
        _editorService.SelectedFrameId = frame.Id;
        _markDirty();
        _loadInspector(nodes.FirstOrDefault());
        _setStatus("已添加独立注释框 · 双击标题改名，拖边缘或角点调整大小。");
    }

    private void DuplicateNodes()
    {
        var scratch = new NodeClipboardService();
        scratch.CopySelectedNodes(_editorService.Nodes, _editorService.Connections, _editorService.Frames, _editorService.SelectedFrameId);
        if (!scratch.HasClipboardContent) { _setStatus("没有可复制的节点或注释框。"); return; }
        var position = scratch.Center + new Vector(40,60);
        Paste(scratch, position, "原位复制");
    }

    private void CopySelectedNodes()
    {
        if (_editorService.SelectedFrameId is null && !_editorService.Nodes.Any(n => n.IsSelected && n.CanDelete))
        {
            _setStatus("没有选中可复制的节点。");
            return;
        }
        _clipboardService.CopySelectedNodes(_editorService.Nodes, _editorService.Connections, _editorService.Frames, _editorService.SelectedFrameId);
        _setStatus($"已复制 {_clipboardService.ClipboardNodeCount} 个节点。");
    }

    private void PasteNodesAtMouse()
    {
        if (!_clipboardService.HasClipboardContent) return;

        var viewportPoint = _graphViewport.IsMouseOver
            ? Mouse.GetPosition(_graphViewport)
            : new Point(_graphViewport.ActualWidth / 2, _graphViewport.ActualHeight / 2);
        Paste(_clipboardService, _viewportToGraph(viewportPoint), "粘贴节点");
    }

    private void Paste(NodeClipboardService clipboard, Point position, string label)
    {
        var pastedNodes = clipboard.PasteNodesAt(
            position,
            _nodeFactory.CreateNodeId,
            out var connections);

        if (AllowPaste?.Invoke(pastedNodes, connections) == false) return;
        ClearSelection();
        var pastedById = pastedNodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        _commandService.Execute(label, () => _editorService.RunBatchedEdit(() =>
        {
            foreach (var node in pastedNodes)
                _editorService.AddNode(node);
            foreach (var frame in clipboard.FramesAt(position))
            {
                _editorService.Frames.Add(frame);
                if (pastedNodes.Count == 0) _editorService.SelectedFrameId ??= frame.Id;
            }

            foreach (var jump in pastedNodes.OfType<ToDoNodeViewModel>())
            {
                if (jump.TargetNodeId is null || !pastedById.TryGetValue(jump.TargetNodeId, out var target)) continue;
                jump.TargetNodeNumber = target.NodeNumber;
                jump.TargetNodeTitle = target.Title;
                jump.RefreshDescription();
            }

            foreach (var (sourceId, sourcePin, targetId, targetPin) in connections)
            {
                if (!pastedById.TryGetValue(sourceId, out var sourceNode) ||
                    !pastedById.TryGetValue(targetId, out var targetNode)) continue;

                var sPin = sourceNode.OutputPins.FirstOrDefault(p => p.Name == sourcePin);
                var tPin = targetNode.InputPins.FirstOrDefault(p => p.Name == targetPin);
                if (sPin is not null && tPin is not null)
                    _editorService.CreateConnection(sPin, tPin);
            }
        }));

        _ensureCanvasLargeEnough();
        if (pastedNodes.Count == 0) _markDirty();
        _loadInspector(pastedNodes.FirstOrDefault());
        _setStatus($"{label} · {pastedNodes.Count} 个节点。");
    }

    private void ArrangeNodes()
    {
        var placements = GraphArrangeService.Plan(_editorService);
        if (placements.Count == 0)
        {
            _setStatus("至少需要两个节点。");
            return;
        }
        var before = placements.Keys.Select(n => (n, n.X, n.Y)).ToArray();
        foreach (var (node, point) in placements)
        {
            node.X = point.X;
            node.Y = point.Y;
        }
        if (_commandService.RecordMove("自动整理", before)) _markDirty();
        _fitGraphToView();
        _setStatus($"已整理 {placements.Count} 个节点。");
    }

    private void AlignSelectedNodesHorizontal()
    {
        var selectedNodes = _editorService.Nodes.Where(n => n.IsSelected).ToList();
        if (selectedNodes.Count < 2) return;

        var before = selectedNodes.Select(n => (n, n.X, n.Y)).ToArray();
        var avgY = selectedNodes.Average(n => n.Y);
        foreach (var node in selectedNodes)
            node.Y = avgY;

        if (_commandService.RecordMove("水平对齐", before)) _markDirty();
        _setStatus($"已将 {selectedNodes.Count} 个节点横向对齐。");
    }

    private void AlignSelectedNodesVertical()
    {
        var selectedNodes = _editorService.Nodes.Where(n => n.IsSelected).ToList();
        if (selectedNodes.Count < 2) return;

        var before = selectedNodes.Select(n => (n, n.X, n.Y)).ToArray();
        var avgX = selectedNodes.Average(n => n.X);
        foreach (var node in selectedNodes)
            node.X = avgX;

        if (_commandService.RecordMove("垂直对齐", before)) _markDirty();
        _setStatus($"已将 {selectedNodes.Count} 个节点纵向对齐。");
    }

    internal bool TryMoveSelectedNodesByKeyboard(WpfKeyEventArgs e)
    {
        double dx = 0;
        double dy = 0;
        switch (e.Key == Key.System ? e.SystemKey : e.Key)
        {
            case Key.Left:
                dx = -KeyboardMoveStep();
                break;
            case Key.Right:
                dx = KeyboardMoveStep();
                break;
            case Key.Up:
                dy = -KeyboardMoveStep();
                break;
            case Key.Down:
                dy = KeyboardMoveStep();
                break;
            default:
                return false;
        }

        var selectedNodes = _editorService.Nodes.Where(n => n.IsSelected).ToList();
        if (selectedNodes.Count == 0)
            return false;

        var before = selectedNodes.Select(n => (n, n.X, n.Y)).ToArray();
        foreach (var node in selectedNodes)
        {
            node.X += dx;
            node.Y += dy;
        }

        if (_commandService.RecordMove("移动节点", before)) _markDirty();
        _setStatus($"已移动 {selectedNodes.Count} 个节点。");
        e.Handled = true;
        return true;
    }

    private static double KeyboardMoveStep()
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
            return 1.0;

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            return GridSize * 2.0;

        return GridSize;
    }

    private static double SnapIfNeeded(double value)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
            return value;

        return Math.Round(value / GridSize) * GridSize;
    }

    private void QueueDragFrame()
    {
        if (_dragFrameQueued)
            return;

        _dragFrameQueued = true;
        _graphViewport.Dispatcher.BeginInvoke(ApplyPendingDragFrame, DispatcherPriority.Render);
    }

    private void ApplyPendingDragFrame()
    {
        _dragFrameQueued = false;
        if (_dragNode is null || !_dragStarted) return;

        Vector delta = _pendingDragPoint - _pressGraphPoint;
        // Snap one anchor, not each member: sub-grid relative spacing is intentional.
        double dx = Math.Abs(delta.X) < 0.01 ? 0 : SnapIfNeeded(_dragOrigin.X + delta.X) - _dragOrigin.X;
        double dy = Math.Abs(delta.Y) < 0.01 ? 0 : SnapIfNeeded(_dragOrigin.Y + delta.Y) - _dragOrigin.Y;
        foreach (var (item, x, y) in _dragGroup)
        {
            item.X = x + dx;
            item.Y = y + dy;
        }
        SetDropTarget(FindDropTarget(_dragNode, _pendingDragPoint));
    }

    private ConnectionPathViewModel? FindDropTarget(NodeBaseViewModel node, Point p)
    {
        if (_dragGroup.Count != 1 || !node.CanDisable || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ||
            node.InputPins.Concat(node.OutputPins).Any(pin => pin.IsExecution && pin.HasConnection)) return null;
        ConnectionPathViewModel? candidate = null;
        foreach (var path in _editorService.ConnectionPaths)
        {
            if (!path.IsExecutionPath) continue;
            var bounds = path.PathGeometry.Bounds;
            bounds.Inflate(12, 12);
            if (!bounds.Contains(p) || !path.PathGeometry.StrokeContains(WireHit, p)) continue;
            if (candidate is not null) return null;
            candidate = path;
        }
        return candidate;
    }

    private void SetDropTarget(ConnectionPathViewModel? path)
    {
        if (_dropTarget == path) return;
        if (_dropTarget is not null) _dropTarget.IsDropTarget = false;
        _dropTarget = path;
        if (path is not null)
        {
            path.IsDropTarget = true;
            _setStatus("松开插入执行线 · 按住 Alt 仅移动");
        }
        else _setStatus("移动节点");
    }

    private static bool IsPinInteractionSource(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: PinViewModel })
                return true;

            current = VisualTreeUtility.GetParent(current);
        }

        return false;
    }
}
