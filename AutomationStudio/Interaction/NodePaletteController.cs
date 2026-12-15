using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Interaction;

internal sealed class NodePaletteController
{
    private readonly Border _palette;
    private readonly WpfTextBox _searchBox;
    private readonly StackPanel _content;
    private readonly NodeFactory _nodeFactory;
    private readonly GraphEditorService _editorService;
    private readonly GraphCommandService _commandService;
    private readonly NodeRegistry _nodeRegistry;
    private readonly Func<CallableNodeCatalog> _getCallableCatalog;
    private readonly Func<GraphAssetKind?> _getActiveGraphKind;
    private readonly Action _snapshotActiveAsset;
    private readonly Func<Point, Point> _viewportToGraph;
    private readonly Func<Size> _getViewportSize;
    private readonly Action<NodeBaseViewModel> _selectNode;
    private readonly Func<NodeBaseViewModel, bool> _tryAutoConnectNode;
    private readonly Action _focusCanvas;
    private readonly List<NodeKind> _recentKinds = [];
    private readonly List<WpfButton> _paletteButtons = [];
    private CallableNodeCatalog? _cachedCallableCatalog;
    private int _selectedIndex = -1;

    private Point _openViewportPoint;
    private PinViewModel? _source;
    private ConnectionViewModel? _insertion;
    internal Action? OnClosed { get; set; }

    public NodePaletteController(
        Border palette,
        WpfTextBox searchBox,
        StackPanel content,
        NodeFactory nodeFactory,
        GraphEditorService editorService,
        GraphCommandService commandService,
        NodeRegistry nodeRegistry,
        Func<CallableNodeCatalog> getCallableCatalog,
        Func<GraphAssetKind?> getActiveGraphKind,
        Action snapshotActiveAsset,
        Func<Point, Point> viewportToGraph,
        Func<Size> getViewportSize,
        Action<NodeBaseViewModel> selectNode,
        Func<NodeBaseViewModel, bool> tryAutoConnectNode,
        Action? focusCanvas = null)
    {
        _palette = palette;
        _searchBox = searchBox;
        _content = content;
        _nodeFactory = nodeFactory;
        _editorService = editorService;
        _commandService = commandService;
        _nodeRegistry = nodeRegistry;
        _getCallableCatalog = getCallableCatalog;
        _getActiveGraphKind = getActiveGraphKind;
        _snapshotActiveAsset = snapshotActiveAsset;
        _viewportToGraph = viewportToGraph;
        _getViewportSize = getViewportSize;
        _selectNode = selectNode;
        _tryAutoConnectNode = tryAutoConnectNode;
        _focusCanvas = focusCanvas ?? (() => { });
    }

    public void Open(Point viewportPoint, PinViewModel? source = null, ConnectionViewModel? insertion = null)
    {
        _source = source;
        _insertion = insertion;
        _snapshotActiveAsset();
        _cachedCallableCatalog = _getCallableCatalog();
        _openViewportPoint = viewportPoint;
        _searchBox.Text = string.Empty;
        Build(string.Empty);

        Canvas.SetLeft(_palette, viewportPoint.X);
        Canvas.SetTop(_palette, viewportPoint.Y);
        _palette.Visibility = Visibility.Visible;
        PositionPalette();

        _palette.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsOpen) return;
            PositionPalette();
            _searchBox.Focus();
            ApplySelectionVisual();
        }), DispatcherPriority.Render);
    }

    public void Close()
    {
        bool wasOpen = IsOpen;
        _palette.Visibility = Visibility.Collapsed;
        _cachedCallableCatalog = null;
        _paletteButtons.Clear();
        _selectedIndex = -1;
        _source = null;
        _insertion = null;
        if (wasOpen)
        {
            OnClosed?.Invoke();
            _focusCanvas();
        }
    }

    public void Filter(string filter)
    {
        Build(filter);
        ApplySelectionVisual();
        if (IsOpen)
            PositionPalette();
    }

    public bool IsOpen => _palette.Visibility == Visibility.Visible;

    public bool IsPointInside(Point palettePoint)
    {
        return palettePoint.X >= 0 &&
               palettePoint.X <= _palette.ActualWidth &&
               palettePoint.Y >= 0 &&
               palettePoint.Y <= _palette.ActualHeight;
    }

    public void HandleKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        var buttons = _paletteButtons;
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (buttons.Count == 0) return;
        int current = buttons.FindIndex(b => b.IsKeyboardFocusWithin);
        if (current < 0)
            current = Math.Clamp(_selectedIndex, 0, buttons.Count - 1);

        int next = MoveSelection(current, buttons.Count, e.Key);
        if (e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
        {
            SelectButton(next);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && current >= 0 && current < buttons.Count)
        {
            buttons[current].RaiseEvent(new RoutedEventArgs(WpfButton.ClickEvent));
            e.Handled = true;
        }
    }

    internal static int MoveSelection(int current, int count, Key key, int pageSize = 8)
    {
        if (count <= 0)
            return -1;
        current = Math.Clamp(current, 0, count - 1);
        return key switch
        {
            Key.Down => (current + 1) % count,
            Key.Up => (current - 1 + count) % count,
            Key.PageDown => Math.Min(count - 1, current + Math.Max(1, pageSize)),
            Key.PageUp => Math.Max(0, current - Math.Max(1, pageSize)),
            _ => current,
        };
    }

    private void Build(string filter)
    {
        _content.Children.Clear();
        _paletteButtons.Clear();
        _selectedIndex = -1;

        bool hasAny = false;
        bool isEventGraph = _getActiveGraphKind() == GraphAssetKind.EventGraph;
        CallableNodeCatalog callableCatalog = _cachedCallableCatalog ??= _getCallableCatalog();
        var definitions = _nodeRegistry.Definitions
            .Where(def => def.CanCreate)
            .Where(def => _insertion is null || CanInsert(def))
            .Where(def => def.NodeKind != NodeKind.CustomEvent || isEventGraph)
            .Where(def => MatchesFilter(def, filter))
            .OrderBy(def => def.Category)
            .ThenBy(def => def.DisplayName)
            .ToList();

        if (_insertion is not null)
            AddGroupHeader("插入执行线 · 单入口 / 单出口");
        else if (_source is not null)
        {
            var compatible = definitions.Select(d => (Definition: d, Rank: ConnectionRank(d, _source)))
                .Where(p => p.Rank >= 0).OrderBy(p => p.Rank).ToArray();
            if (compatible.Length != 0)
            {
                hasAny = true;
                AddGroupHeader($"可连接 · {_source.KindLabel}");
                foreach (var (definition, _) in compatible)
                {
                    var button = CreateMenuButton(definition.DisplayName, definition.NodeKind);
                    button.Click += NodeButton_Click;
                    AddActionButton(button);
                    definitions.Remove(definition);
                }
            }
        }
        else if (string.IsNullOrWhiteSpace(filter))
            hasAny |= AddRecentGroup(definitions);

        foreach (var group in definitions.GroupBy(def => def.Category))
        {
            hasAny = true;
            AddGroupHeader(group.Key);
            foreach (var definition in group)
            {
                var button = CreateMenuButton(definition.DisplayName, definition.NodeKind);
                button.Click += NodeButton_Click;
                AddActionButton(button);
            }
        }

        if (_insertion is null)
        {
            hasAny |= AddAssetGroups(callableCatalog.Functions, filter);
            if (isEventGraph)
                hasAny |= AddCustomEventGroups(callableCatalog.CustomEvents, filter);
        }

        if (!hasAny)
        {
            _content.Children.Add(new TextBlock
            {
                Text = "未找到匹配节点",
                Foreground = ThemeResourceHelper.Brush("ForegroundSecondaryBrush"),
                Margin = new Thickness(12, 8, 12, 8),
                FontSize = 12,
            });
        }
    }

    internal static bool CanInsert(INodeDefinition def) =>
        def.CanCreate && def.CanDelete && def.NodeKind != NodeKind.ToDo &&
        def.Pins.Count(p => p.Kind == PinKind.Execution && p.Direction == PinDirection.Input) == 1 &&
        def.Pins.Count(p => p.Kind == PinKind.Execution && p.Direction == PinDirection.Output) == 1;

    internal static int ConnectionRank(INodeDefinition definition, PinViewModel source)
    {
        int rank = -1;
        foreach (var pin in definition.Pins)
        {
            if (pin.Direction == source.Direction) continue;
            if (pin.Kind == source.Kind) return 0;
            if (source.IsOutput ? GraphEditorService.CompatibleKinds(source.Kind, pin.Kind)
                                : GraphEditorService.CompatibleKinds(pin.Kind, source.Kind))
                rank = 1;
        }
        return rank;
    }

    internal static Rect PaletteBounds(Size viewport, Point origin, double desiredHeight)
    {
        const double margin = 8;
        double width = Math.Clamp(viewport.Width - margin * 2, 0, 330);
        double height = Math.Clamp(desiredHeight, 0, Math.Clamp(viewport.Height - margin * 2, 0, 500));
        return new Rect(
            Clamp(origin.X, margin, Math.Max(margin, viewport.Width - width - margin)),
            Clamp(origin.Y, margin, Math.Max(margin, viewport.Height - height - margin)),
            width, height);
    }

    internal void PositionPalette()
    {
        if (!IsOpen) return;
        var size = _getViewportSize();
        if (size.Width <= 0 || size.Height <= 0) return;
        var max = PaletteBounds(size, _openViewportPoint, 500);
        _palette.Width = max.Width;
        _palette.MaxHeight = max.Height;
        _palette.Measure(max.Size);
        var bounds = PaletteBounds(size, _openViewportPoint, _palette.DesiredSize.Height);
        Canvas.SetLeft(_palette, bounds.Left);
        Canvas.SetTop(_palette, bounds.Top);
    }

    private bool AddAssetGroups(IEnumerable<CallableGraphItem> assets, string filter)
    {
        var matched = assets
            .Where(asset => string.IsNullOrWhiteSpace(filter) ||
                            asset.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                            asset.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(asset => asset.GroupName)
            .ThenBy(asset => asset.Name)
            .ToList();
        if (matched.Count == 0)
            return false;

        foreach (var group in matched.GroupBy(asset => asset.GroupName))
        {
            AddGroupHeader(group.Key);
            foreach (var asset in group)
            {
                var button = CreateMenuButton(asset.Name, new PaletteAsset(asset));
                button.Click += AssetButton_Click;
                AddActionButton(button);
            }
        }

        return true;
    }

    private bool AddCustomEventGroups(IEnumerable<CallableCustomEventItem> events, string filter)
    {
        var matched = events
            .Where(item => string.IsNullOrWhiteSpace(filter) ||
                           item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                           item.GroupName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => item.Id)
            .Select(group => group.First())
            .OrderBy(item => item.GroupName)
            .ThenBy(item => item.Name)
            .ToList();
        if (matched.Count == 0)
            return false;

        foreach (var group in matched.GroupBy(item => item.GroupName))
        {
            AddGroupHeader(group.Key);
            foreach (var item in group)
            {
                var button = CreateMenuButton(item.Name, new PaletteCustomEvent(item));
                button.Click += CustomEventButton_Click;
                AddActionButton(button);
            }
        }

        return true;
    }

    private void AddGroupHeader(string text)
    {
        _content.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = ThemeResourceHelper.Brush("EditorTextBrightBrush"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            Margin = new Thickness(12, 10, 12, 4),
        });
    }

    private static WpfButton CreateMenuButton(string text, object tag) => new()
    {
        Content = text,
        Background = System.Windows.Media.Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Foreground = ThemeResourceHelper.Brush("EditorTextBrush"),
        FontSize = 13,
        Padding = new Thickness(12, 6, 12, 6),
        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
        Cursor = System.Windows.Input.Cursors.Hand,
        Tag = tag,
        ToolTip = "创建 " + text,
    };

    private void AddActionButton(WpfButton button)
    {
        _paletteButtons.Add(button);
        _content.Children.Add(button);
        if (_selectedIndex < 0)
            _selectedIndex = 0;
    }

    private void SelectButton(int index)
    {
        if (_paletteButtons.Count == 0)
            return;
        _selectedIndex = Math.Clamp(index, 0, _paletteButtons.Count - 1);
        ApplySelectionVisual();
        // Leave focus in search so arrow navigation never interrupts typing.
        _paletteButtons[_selectedIndex].BringIntoView();
    }

    private void ApplySelectionVisual()
    {
        for (int i = 0; i < _paletteButtons.Count; i++)
        {
            bool selected = i == _selectedIndex;
            _paletteButtons[i].Background = selected
                ? ThemeResourceHelper.Brush("EditorListSelectedBrush")
                : System.Windows.Media.Brushes.Transparent;
            _paletteButtons[i].BorderBrush = selected
                ? ThemeResourceHelper.Brush("EditorSelectedAccentBrush")
                : System.Windows.Media.Brushes.Transparent;
            _paletteButtons[i].BorderThickness = selected ? new Thickness(1) : new Thickness(0);
        }
    }

    private Point PlacementPoint()
    {
        Point p = _viewportToGraph(_openViewportPoint);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return p;
        const double grid = NodeBaseViewModel.GridStep;
        return new Point(Math.Round(p.X / grid) * grid, Math.Round(p.Y / grid) * grid);
    }

    private void NodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: NodeKind kind })
            return;

        var graphPoint = PlacementPoint();
        var node = _nodeFactory.CreateNode(kind, graphPoint.X, graphPoint.Y);
        if (_insertion is { } wire)
        {
            node.X -= Math.Round(node.Width / 40) * 20;
            node.Y -= 60;
            foreach (var obstacle in _editorService.Nodes.OrderBy(n => n.Y))
            {
                var occupied = new Rect(obstacle.X - 12, obstacle.Y - 12, obstacle.Width + 24, obstacle.Height + 24);
                if (occupied.IntersectsWith(new Rect(node.X, node.Y, node.Width, node.Height)))
                    node.Y = Math.Ceiling(occupied.Bottom / NodeBaseViewModel.GridStep) * NodeBaseViewModel.GridStep;
            }
            bool inserted = false;
            _commandService.Execute("插入执行节点", () => inserted = _editorService.InsertExecutionNode(wire, node));
            if (!inserted) { Close(); return; }
        }
        else
        {
            _commandService.Execute("添加节点", () =>
            {
                _editorService.AddNode(node);
                _tryAutoConnectNode(node);
            });
        }
        RememberRecent(kind);
        _selectNode(node);
        Close();
    }

    private void CustomEventButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: PaletteCustomEvent customEvent })
            return;

        _snapshotActiveAsset();
        var graphPoint = PlacementPoint();
        var node = _nodeFactory.CreateCustomEventCallNode(
            customEvent.Item.Id,
            customEvent.Item.Name,
            customEvent.Item.Parameters.Select(ToParameter),
            graphPoint.X,
            graphPoint.Y);
        _commandService.Execute("调用事件", () =>
        {
            _editorService.AddNode(node);
            _tryAutoConnectNode(node);
        });
        _selectNode(node);
        Close();
    }

    private void AssetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: PaletteAsset asset })
            return;

        _snapshotActiveAsset();
        var graphPoint = PlacementPoint();
        var node = _nodeFactory.CreateFunctionCallNode(
            asset.Item.Id,
            asset.Item.Name,
            GetEntryParameters(asset.Item.Graph, NodeKind.FunctionEntry),
            GetOutputParameters(asset.Item.Graph, NodeKind.FunctionReturn),
            graphPoint.X,
            graphPoint.Y);

        _commandService.Execute("调用函数", () =>
        {
            _editorService.AddNode(node);
            _tryAutoConnectNode(node);
        });
        _selectNode(node);
        Close();
    }

    private bool AddRecentGroup(IReadOnlyCollection<INodeDefinition> definitions)
    {
        var recent = _recentKinds
            .Select(kind => definitions.FirstOrDefault(def => def.NodeKind == kind))
            .Where(def => def is not null)
            .Cast<INodeDefinition>()
            .ToList();
        if (recent.Count == 0)
            return false;

        AddGroupHeader("Recent");
        foreach (var definition in recent)
        {
            var button = CreateMenuButton(definition.DisplayName, definition.NodeKind);
            button.Click += NodeButton_Click;
            AddActionButton(button);
        }

        return true;
    }

    private void RememberRecent(NodeKind kind)
    {
        _recentKinds.Remove(kind);
        _recentKinds.Insert(0, kind);
        if (_recentKinds.Count > 6)
            _recentKinds.RemoveAt(_recentKinds.Count - 1);
    }

    private static bool MatchesFilter(INodeDefinition definition, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        return Contains(definition.DisplayName, filter) ||
               Contains(definition.Category, filter) ||
               Contains(definition.TypeKey, filter) ||
               Contains(definition.NodeKind.ToString(), filter) ||
               definition.SearchTags.Any(tag => Contains(tag, filter));
    }

    private static bool Contains(string text, string filter) =>
        text.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<GraphParameterDefinition> GetEntryParameters(GraphFileModel graph, NodeKind kind) =>
        graph.Nodes
            .FirstOrDefault(node => NodeDescriptorCatalog.FromTypeKey(node.NodeTypeKey) == kind)?
            .Parameters
            .Select(ToParameter)
        ?? [];

    private static IEnumerable<GraphParameterDefinition> GetOutputParameters(GraphFileModel graph, NodeKind kind)
    {
        var nodes = graph.Nodes.Where(node => NodeDescriptorCatalog.FromTypeKey(node.NodeTypeKey) == kind);
        return nodes.SelectMany(node => node.Parameters.Select(ToParameter));
    }

    private static GraphParameterDefinition ToParameter(GraphParameterFileModel file) => new()
    {
        Id = file.Id,
        Name = file.Name,
        Type = file.Type,
        DefaultValue = file.DefaultValue,
    };


    private static double Clamp(double value, double min, double max) => Math.Min(Math.Max(value, min), max);

    private sealed record PaletteAsset(CallableGraphItem Item);

    private sealed record PaletteCustomEvent(CallableCustomEventItem Item);
}
