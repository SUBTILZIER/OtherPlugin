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

internal sealed partial class NodePaletteController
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
    private readonly List<WpfButton?> _paletteButtons = [];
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
        _category = "All";
        if (_surface is not null) _surface.PaletteMatchOnly.IsChecked = source is not null;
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
        _pendingRows.Clear();
        _content.Children.Clear();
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
        int current = buttons.FindIndex(b => b?.IsKeyboardFocusWithin == true);
        if (current < 0)
            current = Math.Clamp(_selectedIndex, 0, buttons.Count - 1);

        if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control && Realize(current).Tag is NodeKind favorite)
        {
            if (!e.IsRepeat) ToggleFavorite(favorite);
            e.Handled = true;
            return;
        }
        int next = MoveSelection(current, buttons.Count, e.Key);
        if (e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
        {
            SelectButton(next);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && current >= 0 && current < buttons.Count)
        {
            Realize(current).RaiseEvent(new RoutedEventArgs(WpfButton.ClickEvent));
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

    private bool OnlyMatching => _source is not null && _surface?.PaletteMatchOnly.IsChecked == true;

    private void Build(string filter)
    {
        _filter = filter.Trim();
        _pendingRows.Clear();
        _content.Children.Clear();
        _paletteButtons.Clear();
        _selectedIndex = -1;
        bool search = _filter.Length != 0;
        bool isEventGraph = _getActiveGraphKind() == GraphAssetKind.EventGraph;
        var catalog = _cachedCallableCatalog ??= _getCallableCatalog();
        var available = _nodeRegistry.Definitions
            .Where(d => d.CanCreate && (isEventGraph || d.NodeKind != NodeKind.CustomEvent))
            .Where(d => _insertion is null || CanInsert(d))
            .Where(InCategory)
            .Where(d => !search || MatchesFilter(d, _filter))
            .Where(d => !OnlyMatching || ConnectionRank(d, _source!) >= 0)
            .ToList();

        var history = _getSettings?.Invoke();
        var recent = history?.RecentNodes ?? _recentKinds.Select(k => NodeDescriptorCatalog.Get(k).TypeKey).ToList();
        if (search)
        {
            var results = SearchResults(available, _filter, _source, Favorites);
            foreach (var def in results) AddDefinition(def);
            available.Clear();
        }
        else if (_category is "All" or "Starred")
        {
            var starred = available.Where(Favorites).OrderBy(d => history?.FavoriteNodes.IndexOf(d.TypeKey) ?? 0)
                .Take(_category == "Starred" ? int.MaxValue : 4).ToArray();
            if (_source == null || _category == "Starred") PresentGroup("收藏", starred);

            if (_category == "All")
            {
                if (_source is null)
                {
                    var used = available.Where(d => recent.Contains(d.TypeKey)).OrderBy(d => recent.IndexOf(d.TypeKey))
                        .Take(4).ToArray();
                    PresentGroup("最近使用", used);
                }

                var preferred = available.Where(d => (_source is null || ConnectionRank(d, _source) >= 0) &&
                        SuggestionRank(d, _source) < 100)
                    .OrderBy(d => SuggestionRank(d, _source)).Take(_source?.IsData == true ? 12 : 7).ToArray();
                PresentGroup(_source is null ? "常用" : $"推荐 · {_source.KindLabel}", preferred);
                if (_source != null) PresentGroup("收藏", starred.Where(available.Contains).ToArray());
            }
        }

        if (_source is null && _insertion is null && _surface is not null && _category is ("All" or "Flow") &&
            (!search || Contains("绘制注释框 添加注释 分组 comment frame", _filter)))
        {
            var command = CreateMenuButton("绘制注释框", "frame", NodeKind.Comment, "自由拖动");
            command.ToolTip = "拖动鼠标绘制独立注释框。也可按住 Alt 从空白处拖动。";
            command.Click += (_, _) => { Close(); _surface.BeginFrameDrawing(); };
            AddActionButton(command);
        }
        if (_insertion is null && _category is "All" or "Data") AddVisibleVariables();
        foreach (var group in available.GroupBy(d => _category == "Text" && d.NodeKind == NodeKind.StringConcat
                     ? "文本/格式" : d.Category)
            .OrderBy(g => g.Key == "文本/格式" ? -1 : g.Key.StartsWith("数学") ? 1 : 0).ThenBy(g => g.Key))
        {
            AddGroupHeader(group.Key.Replace("/", "  /  "));
            foreach (var def in group.OrderBy(d => SuggestionRank(d, _source)).ThenBy(d => d.DisplayName))
                AddDefinition(def);
        }

        if (_insertion is null && _category is "All" or "Flow")
        {
            AddAssetGroups(catalog.Functions, _filter);
            if (isEventGraph) AddCustomEventGroups(catalog.CustomEvents, _filter);
        }
        if (_paletteButtons.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = _category == "Starred" ? "点击节点右侧的星标加入收藏" :
                    OnlyMatching ? "没有匹配引脚，取消「仅可连」可查看全部。" : "没有匹配项，试试其他关键字。",
                FontSize = 12, Margin = new Thickness(12, 18, 10, 18), TextWrapping = TextWrapping.Wrap,
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "EditorMutedTextBrush");
            _content.Children.Add(empty);
        }
        RefreshChrome();

        bool InCategory(INodeDefinition def) => _category switch
        {
            "Starred" => Favorites(def),
            "Math" => NumericCatalog.Find(def.NodeKind) is not null || def.Category.StartsWith("数学/", StringComparison.Ordinal),
            "Text" => def.Category.StartsWith("文本/", StringComparison.Ordinal) || def.Category == "类型转换/文本" ||
                      BlueprintOperator.Find(def.NodeKind)?.Type == PinKind.String || def.NodeKind == NodeKind.StringConcat,
            "Compare" => def.Category.StartsWith("逻辑/", StringComparison.Ordinal) && def.NodeKind != NodeKind.StringConcat ||
                def.NodeKind is NodeKind.InRange or NodeKind.IntegerInRange or NodeKind.IntegerNotInRange or NodeKind.FloatNotInRange or
                    NodeKind.MathNearlyEqual or NodeKind.TextIsBlank or NodeKind.TextIsEmpty or NodeKind.TextContains or NodeKind.TextNotContains or
                    NodeKind.PointEqual or NodeKind.PointNearlyEqual or NodeKind.ColorEqual or NodeKind.ColorNearlyEqual or NodeKind.ArrayEqual,
            "Convert" => def.Category.StartsWith("类型转换/", StringComparison.Ordinal),
            "Data" => def.Category.StartsWith("数据/", StringComparison.Ordinal) || def.NodeKind == NodeKind.ForEachLoop,
            "Device" => def.Category.Split('/')[0] is "输入" or "系统" or "插件",
            "Flow" => def.Category.Split('/')[0] is "核心" or "逻辑" or "调试" or "事件",
            _ => true,
        };

        void PresentGroup(string title, IReadOnlyList<INodeDefinition> group)
        {
            if (group.Count == 0) return;
            AddGroupHeader(title);
            foreach (var def in group) { AddDefinition(def); available.Remove(def); }
        }
    }

    internal static int SuggestionRank(INodeDefinition definition, PinViewModel? pin)
    {
        if (pin is { IsData: true })
        {
            var n = definition.NodeKind;
            var op = BlueprintOperator.Find(n);
            if (pin.IsInput && pin.Kind == PinKind.Boolean)
            {
                if (op is not null)
                    return (op.Type switch { PinKind.Integer => -40, PinKind.Float => -30, PinKind.String => -20, _ => -10 }) +
                        OperatorOrder(op.Symbol) + (op.IgnoreCase ? 2 : 0);
                if (n is NodeKind.BooleanAnd or NodeKind.BooleanOr or NodeKind.BooleanNot) return -32;
                if (n is NodeKind.ArrayIsEmpty or NodeKind.TextEqual or NodeKind.TextIsEmpty or NodeKind.IntegerInRange) return -31;
                if (n == NodeKind.TextContains) return -30;
            }
            if (pin.IsOutput && op is not null && op.Type == pin.Kind)
                return -40 + OperatorOrder(op.Symbol) + (op.IgnoreCase ? 2 : 0);
            if (pin.IsOutput && pin.Kind == PinKind.Integer)
            {
                if (n is NodeKind.IntegerAdd or NodeKind.IntegerSubtract or NodeKind.IntegerMultiply or NodeKind.IntegerDivide) return -20;
                if (n is NodeKind.IntegerToFloat or NodeKind.IntegerToText) return -10;
            }
            if (pin.IsOutput && pin.Kind == PinKind.Float)
            {
                if (n is NodeKind.MathNearlyEqual or NodeKind.InRange) return -21;
                if (n is NodeKind.MathAdd or NodeKind.MathSubtract or NodeKind.MathMultiply or NodeKind.MathDivide) return -20;
                if (n is NodeKind.MathTruncate or NodeKind.FloatToText) return -10;
            }
            if (pin.IsOutput && pin.Kind == PinKind.String &&
                n is NodeKind.TextContains or NodeKind.TextNotContains or NodeKind.TextIsBlank or NodeKind.TextToInt or NodeKind.TextToFloat) return -10;
            if (pin.IsOutput && pin.Kind == PinKind.Boolean && n == NodeKind.If) return -45;
            if (pin.IsOutput && pin.Kind == PinKind.Boolean &&
                n is NodeKind.BooleanAnd or NodeKind.BooleanOr or NodeKind.BooleanNot or NodeKind.BooleanXor) return -30;
            if (pin.IsOutput && op is not null && op.Type != pin.Kind) return 50;
            if (pin.IsInput && pin.Kind is PinKind.Integer or PinKind.Float)
            {
                if (n == NodeKind.RandomInteger) return pin.Kind == PinKind.Integer || pin.Name == "delay_ms" ? 0 : 2;
                if (n == NodeKind.RandomFloat) return 1;
                if (n == NodeKind.GetVariable) return 3;
                if (n == NodeKind.IntegerConstant || n == NodeKind.FloatConstant) return 4;
                if (n is NodeKind.MathAdd or NodeKind.MathRound) return 5;
            }
            if (pin.IsOutput && pin.Kind is PinKind.Integer or PinKind.Float)
            {
                if (n == NodeKind.Delay) return 0;
                if (n == NodeKind.SetVariable) return 1;
                if (n == NodeKind.ForLoop || n == NodeKind.MathRound) return 2;
                if (n is NodeKind.MathMultiply or NodeKind.MathClamp or NodeKind.PrintLog) return 3;
            }
            if (n == NodeKind.FormatText && (pin.IsOutput || pin.Kind == PinKind.String)) return 1;
            if (pin.IsOutput && pin.Kind == PinKind.Vector2D && n is NodeKind.BreakPoint or NodeKind.OffsetPoint) return 1;
            if (pin.IsOutput && pin.Kind == PinKind.Rect && n is NodeKind.FindImage or NodeKind.WaitImage or
                NodeKind.WaitImageDisappear or NodeKind.RectCenter or NodeKind.BreakRect or NodeKind.PointInRect) return -5;
            if (pin.IsOutput && pin.Kind == PinKind.DateTime && n is NodeKind.BreakDate or NodeKind.DateDiffSeconds or NodeKind.DateAddSeconds) return -5;
            if (pin.IsOutput && pin.Kind == PinKind.Color && n is NodeKind.ColorEqual or NodeKind.ColorNearlyEqual or NodeKind.BreakColor or NodeKind.ColorDistance) return -5;
            if (pin.IsInput && pin.Kind == PinKind.Rect && n == NodeKind.MakeRect) return -5;
            if (pin.IsInput && pin.Kind == PinKind.DateTime && n is NodeKind.Now or NodeKind.UtcNow or NodeKind.MakeDate) return -5;
            if (pin.IsOutput && ArrayKinds.IsArray(pin.Kind))
            {
                if (n == NodeKind.ForEachLoop) return 0;
                if (n is NodeKind.ArrayGet or NodeKind.ArrayLength or NodeKind.ArrayLastIndex) return 1;
                if (n is NodeKind.SetVariable or NodeKind.ArrayAdd or NodeKind.ArraySet) return 2;
            }
            if (n == NodeKind.If && pin.Kind == PinKind.Boolean && pin.IsOutput) return 0;
            if (n == NodeKind.MouseClick && pin.Kind == PinKind.Vector2D && pin.IsOutput) return 0;
            return ConnectionRank(definition, pin) switch { 0 => 10, 1 => 20, _ => 999 };
        }
        return definition.NodeKind switch
        {
            NodeKind.Delay => 0,
            NodeKind.FindImage => 1,
            NodeKind.If => 2,
            NodeKind.MouseClick => 3,
            NodeKind.PrintLog => 4,
            NodeKind.RandomInteger => 5,
            NodeKind.FormatText => 6,
            NodeKind.ForLoop => 7,
            _ => 100,
        };
    }

    internal static bool CanInsert(INodeDefinition def) =>
        def.CanCreate && def.CanDelete && def.NodeKind != NodeKind.ToDo &&
        def.Pins.Count(p => p.Kind == PinKind.Execution && p.Direction == PinDirection.Input) == 1 &&
        def.Pins.Count(p => p.Kind == PinKind.Execution && p.Direction == PinDirection.Output) == 1;

    internal static int ConnectionRank(INodeDefinition definition, PinViewModel source)
    {
        if (definition.NodeKind is NodeKind.Increment or NodeKind.Decrement && source.IsData)
            return source.IsInput ? source.Kind is PinKind.Integer or PinKind.Float ? 0 : source.Kind == PinKind.String ? 1 : -1 : -1;
        if (source.IsData && (definition.NodeKind == NodeKind.SetVariable ||
            (source.IsInput && definition.NodeKind == NodeKind.GetVariable))) return 0;
        if (source.IsData && ArrayKinds.IsTyped(ArrayPinInference.SuggestedType(definition.NodeKind, source)))
        {
            bool hasArrayPort = definition.Pins.Any(p => p.Direction != source.Direction && ArrayKinds.IsTyped(p.Kind));
            if (!ArrayKinds.IsArray(source.Kind) || hasArrayPort) return 0;
        }
        int rank = -1;
        PinKind fixedType = ArrayKinds.Contract(source);
        foreach (var pin in definition.Pins)
        {
            if (pin.Direction == source.Direction) continue;
            var candidate = pin.Direction == PinDirection.Output
                ? ArrayKinds.Contract(definition.NodeKind,pin.Name,pin.Kind) : pin.Kind;
            if (candidate == fixedType) return 0;
            if (source.IsOutput ? GraphEditorService.CompatibleKinds(fixedType, candidate)
                                : GraphEditorService.CompatibleKinds(candidate, fixedType))
                rank = 1;
        }
        return rank;
    }

    internal static Rect PaletteBounds(Size viewport, Point origin, double desiredHeight)
    {
        const double margin = 8;
        double width = Math.Clamp(viewport.Width - margin * 2, 0, 372);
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
        if (_surface is { } s)
        {
            s.PaletteHeading.Visibility = max.Height < 220 ? Visibility.Collapsed : Visibility.Visible;
            s.PaletteTabs.Visibility = max.Height < 262 || max.Width < 224 ? Visibility.Collapsed : Visibility.Visible;
            s.PaletteFooter.Visibility = max.Height < 320 || max.Width < 295 ? Visibility.Collapsed : Visibility.Visible;
            s.PaletteDevice.Visibility = max.Width < 330 && _source is not null ? Visibility.Collapsed : Visibility.Visible;
        }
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
            .Where(asset => !OnlyMatching || _source!.IsExecution ||
                (_source.IsOutput ? GetEntryParameters(asset.Graph, NodeKind.FunctionEntry) : GetOutputParameters(asset.Graph, NodeKind.FunctionReturn))
                    .Any(arg => _source.IsOutput ? PinCompatibility.Accepts(ArrayKinds.Contract(_source), arg.ToPinKind()) : PinCompatibility.Accepts(arg.ToPinKind(), _source.Kind)))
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
            .Where(item => !OnlyMatching || _source!.IsExecution || _source.IsOutput &&
                item.Parameters.Any(p => PinCompatibility.Accepts(ArrayKinds.Contract(_source), ToParameter(p).ToPinKind())))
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
        var caption = new TextBlock
        {
            Text = text, FontWeight = FontWeights.SemiBold, FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 9, 10, 4),
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        _content.Children.Add(caption);
    }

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
        Realize(_selectedIndex).BringIntoView();
    }

    private void ApplySelectionVisual()
    {
        for (int i = 0; i < _paletteButtons.Count; i++)
        {
            bool selected = i == _selectedIndex;
            // Rows are recycled. Keep the selection on the control so the
            // template can resolve the current palette, including after hover.
            if (_paletteButtons[i] is { } button)
                System.Windows.Controls.Primitives.Selector.SetIsSelected(button, selected);
        }
    }

    private Point PlacementPoint()
    {
        Point p = _viewportToGraph(_openViewportPoint);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return p;
        const double grid = NodeBaseViewModel.GridStep;
        return new Point(Math.Round(p.X / grid) * grid, Math.Round(p.Y / grid) * grid);
    }

    internal void PlaceAutomatically(NodeBaseViewModel node) =>
        PlaceAtCursor(node, new Point(node.X, node.Y), automatic: true);

    private void PlaceAtCursor(NodeBaseViewModel node, Point point, bool automatic = false)
    {
        if (!automatic && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
        const double grid = NodeBaseViewModel.GridStep;
        if (!automatic && _source is not null)
        {
            // Dragging backwards out of an input creates the producer to
            // the LEFT of the cursor. Align the actual compatible pin, not the title bar.
            var pins = _source.IsInput ? node.OutputPins : node.InputPins;
            var match = pins.Where(p => _source.IsInput
                    ? PinCompatibility.Accepts(p.Kind, _source.Kind) : PinCompatibility.Accepts(_source.Kind, p.Kind))
                .OrderByDescending(p => p.Kind == _source.Kind).FirstOrDefault();
            if (match is not null)
            {
                var anchor = node.GetPinAnchor(match);
                point.X -= anchor.X;
                point.Y -= anchor.Y;
                if (_source.IsExecution && Math.Abs(point.Y - _source.Owner.Y) < 80) point.Y = _source.Owner.Y;
            }
        }
        var size = _getViewportSize();
        var tl = _viewportToGraph(new Point(12, 12));
        var br = _viewportToGraph(new Point(size.Width - 12, size.Height - 12));
        static double Align(double value, double lower, double upper)
        {
            double low = Math.Ceiling(lower / grid) * grid;
            double high = Math.Floor(upper / grid) * grid;
            return high >= low ? Math.Clamp(Math.Round(value / grid) * grid, low, high) : lower;
        }
        double x = Align(point.X, tl.X, br.X - node.Width);
        double y = Align(point.Y, tl.Y, br.Y - node.Height);
        node.X = x;
        node.Y = y;
        if (!automatic && _source is null) return;

        var boxes = _editorService.Nodes.Select(n => new Rect(n.X - 15, n.Y - 15, n.Width + 30, n.Height + 30)).ToList();
        if (!boxes.Any(r => r.IntersectsWith(new Rect(x, y, node.Width, node.Height)))) return;
        double step = Math.Ceiling((node.Height + 30) / grid) * grid;
        foreach (double column in new[] { x, x - node.Width - 40, x + node.Width + 40 })
        foreach (double offset in new[] { 0d, step, -step, step * 2, -step * 2 })
        {
            var test = new Rect(Align(column, tl.X, br.X - node.Width),
                Align(y + offset, tl.Y, br.Y - node.Height), node.Width, node.Height);
            if (boxes.Any(r => r.IntersectsWith(test))) continue;
            node.X = test.X;
            node.Y = test.Y;
            return;
        }
    }

    private void NodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: NodeKind kind })
            return;

        CreateDefinition(kind);
    }

    internal void AddFromHelp(NodeKind kind, Point center)
    {
        if (_getActiveGraphKind() is not { } graphKind || !GraphCore.NodeDescriptorCatalog.Get(kind).CanCreate ||
            (kind == NodeKind.CustomEvent && graphKind != GraphAssetKind.EventGraph))
            throw new InvalidOperationException("请在支持该节点的图表中添加。");
        Close();
        _snapshotActiveAsset();
        _openViewportPoint = center;
        CreateDefinition(kind, automatic: true);
    }

    private void CreateDefinition(NodeKind kind, VariableBinding? variable = null, bool automatic = false)
    {
        var graphPoint = PlacementPoint();
        var node = _nodeFactory.CreateNode(kind, graphPoint.X, graphPoint.Y);
        if (_source is { IsData: true } dragged &&
            ArrayPinInference.SuggestedType(kind, dragged) is var type && ArrayKinds.IsTyped(type))
            ArrayPinInference.Apply(node, type);
        if (node is VariableNodeViewModel accessor)
        {
            if (variable is not null) accessor.Binding = variable;
            else if (accessor.IsStep)
            {
                var typeWanted = _source is { IsInput:true, Kind:PinKind.Float } ? PinKind.Float : PinKind.Integer;
                var candidates = _surface?.AvailableVariables().Where(v => v.Type == typeWanted).ToList();
                accessor.Binding = candidates?.Count == 1 ? candidates[0] :
                    new("计数", Type:typeWanted, Literal:VariableBinding.Default(typeWanted));
            }
            else if (_source is { IsData: true } data)
            {
                int i = 1;
                var used = _surface?.AvailableVariables().Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                while (used?.Contains($"变量{i}") == true) i++;
                var actual = ArrayKinds.Hint(data);
                accessor.Binding = new($"变量{i}", VariableScope.Local, actual, VariableBinding.Default(actual));
            }
        }
        if (_source is { IsInput: true, IsData: true } source && node is NumberNodeViewModel number)
            NumericSourceBuilder.ConfigureForInput(number, source);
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
            PlaceAtCursor(node, graphPoint, automatic);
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
        PlaceAtCursor(node, graphPoint);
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

        PlaceAtCursor(node, graphPoint);
        _commandService.Execute("调用函数", () =>
        {
            _editorService.AddNode(node);
            _tryAutoConnectNode(node);
        });
        _selectNode(node);
        Close();
    }

    private void AddVisibleVariables()
    {
        if (_surface is null) return;
        if (_source is { IsData:true } pin && (!pin.IsInput || !pin.HasConnection) &&
            (string.IsNullOrWhiteSpace(_filter) || Contains("提升为变量",_filter) || Contains("promote to variable",_filter)))
        {
            var button = CreateMenuButton("提升为变量…", "promote", pin.IsInput ? NodeKind.GetVariable : NodeKind.SetVariable,
                VariableBinding.TypeLabel(ArrayKinds.Hint(pin)) + (pin.IsOutput ? " · 保存输出" : " · 读取到输入"));
            button.Click += (_, _) =>
            {
                var point = PlacementPoint();
                Close();
                _surface.PromotePin(pin,point);
            };
            AddActionButton(button);
        }
        bool write = _source is { IsOutput: true, IsData: true } || _source is { IsExecution: true };
        var variables = _surface.AvailableVariables().Where(binding =>
            (string.IsNullOrWhiteSpace(_filter) || Contains(binding.Name, _filter) || Contains("变量", _filter)) &&
            (!OnlyMatching || _source!.IsExecution || (_source.IsOutput
                ? PinCompatibility.Accepts(ArrayKinds.Contract(_source), binding.Type) : PinCompatibility.Accepts(binding.Type, _source.Kind)))).ToArray();
        if (variables.Length == 0) return;
        AddGroupHeader(write ? "写入变量" : "读取变量");
        foreach (var variable in variables)
        {
            var kind = write ? NodeKind.SetVariable : NodeKind.GetVariable;
            var button = CreateMenuButton(variable.Name, variable, kind,
                $"{variable.ScopeLabel} · {VariableBinding.TypeLabel(variable.Type)}");
            button.Click += (_, _) => CreateDefinition(kind, variable);
            AddActionButton(button);
        }
    }

    private void RememberRecent(NodeKind kind)
    {
        _recentKinds.Remove(kind);
        _recentKinds.Insert(0, kind);
        if (_recentKinds.Count > 6) _recentKinds.RemoveAt(_recentKinds.Count - 1);
        if (_getSettings is not null)
        {
            var keys = _getSettings().RecentNodes;
            string type = NodeDescriptorCatalog.Get(kind).TypeKey;
            keys.RemoveAll(k => string.Equals(type, k, StringComparison.OrdinalIgnoreCase));
            keys.Insert(0, type);
            if (keys.Count > 6) keys.RemoveRange(6, keys.Count - 6);
            _saveSettings?.Invoke();
        }
    }

    private static int OperatorOrder(string op) => op switch { ">" => 0, ">=" => 1, "<" => 2, "<=" => 3, "==" => 4, _ => 5 };
    private static string? ExactOperator(string text) => text switch
    {
        ">" or "＞" or "大于" => ">",
        "<" or "＜" or "小于" => "<",
        ">=" or "≥" or "大于等于" or "大于或等于" or "不小于" => ">=",
        "<=" or "≤" or "小于等于" or "小于或等于" or "不大于" => "<=",
        "=" or "==" or "＝" or "等于" or "相等" => "==",
        "!=" or "<>" or "≠" or "不等于" or "不相等" => "!=",
        _ => null
    };

    internal static IEnumerable<INodeDefinition> SearchResults(IEnumerable<INodeDefinition> available, string filter,
        PinViewModel? source, Func<INodeDefinition, bool>? favorite = null) =>
        available.OrderBy(d => SearchRank(d, filter))
            .ThenBy(d => SuggestionRank(d, source))
            .ThenByDescending(d => favorite?.Invoke(d) == true)
            .ThenBy(d => d.DisplayName.Length);

    private static readonly (string Label, PinKind Kind)[] SearchTypes =
    [
        ("整数",PinKind.Integer), ("integer",PinKind.Integer), ("int",PinKind.Integer),
        ("浮点数",PinKind.Float), ("浮点",PinKind.Float), ("float",PinKind.Float),
        ("字符串",PinKind.String), ("文本",PinKind.String), ("string",PinKind.String), ("text",PinKind.String),
        ("布尔",PinKind.Boolean), ("boolean",PinKind.Boolean), ("bool",PinKind.Boolean)
    ];

    internal static bool MatchesFilter(INodeDefinition definition, string filter) =>
        string.IsNullOrWhiteSpace(filter) ||
        filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(word => MatchesWord(definition,word));

    private static bool MatchesWord(INodeDefinition definition,string word)
    {
        var kind = definition.NodeKind;
        var op = BlueprintOperator.Find(kind);
        if (ExactOperator(word) is { } symbol)
            return op?.Symbol == symbol || symbol == "==" && kind is NodeKind.PointEqual or NodeKind.ColorEqual or NodeKind.ArrayEqual;
        // Treat punctuation as an operator, never as the category slash or
        // the arrow in a conversion's caption. Also accept e.g. 整数>=, string=.
        foreach (var (prefix,type) in SearchTypes)
            if (word.Length > prefix.Length && word.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
                ExactOperator(word[prefix.Length..]) is { } typed)
                return op != null && op.Type == type && op.Symbol == typed;
        return word switch
        {
            "+" or "＋" => kind is NodeKind.IntegerAdd or NodeKind.MathAdd or NodeKind.PointAdd or NodeKind.StringConcat,
            "-" or "−" => kind is NodeKind.IntegerSubtract or NodeKind.MathSubtract or NodeKind.PointSubtract,
            "*" or "×" => kind is NodeKind.IntegerMultiply or NodeKind.MathMultiply or NodeKind.PointScale,
            "/" or "÷" => kind is NodeKind.IntegerDivide or NodeKind.MathDivide or NodeKind.MathSafeDivide,
            "%" => kind is NodeKind.MathModulo or NodeKind.MathRemainder,
            "++" => kind == NodeKind.Increment,
            "--" or "−−" => kind == NodeKind.Decrement,
            "!" => kind == NodeKind.BooleanNot, "&&" => kind == NodeKind.BooleanAnd,
            "||" => kind == NodeKind.BooleanOr, "&" => kind == NodeKind.IntegerAnd,
            "|" => kind == NodeKind.IntegerOr, "^" => kind is NodeKind.IntegerXor or NodeKind.MathPower,
            "~" => kind == NodeKind.IntegerNot,
            "≈" => kind is NodeKind.MathNearlyEqual or NodeKind.PointNearlyEqual or NodeKind.ColorNearlyEqual,
            _ => Contains(definition.DisplayName, word) || Contains(definition.Category, word) ||
                Contains(definition.TypeKey, word) || Contains(kind.ToString(), word) ||
                definition.SearchTags.Any(tag => Contains(tag, word))
        };
    }

    private static int SearchRank(INodeDefinition definition, string filter)
    {
        if (ExactOperator(filter) is not null || filter is "+" or "-" or "*" or "/" or "%" or "÷" or "×" or "−" or "＋") return 0;
        if (string.Equals(definition.DisplayName, filter, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(definition.TypeKey, filter, StringComparison.OrdinalIgnoreCase)) return 0;
        if (definition.DisplayName.StartsWith(filter, StringComparison.OrdinalIgnoreCase)) return 1;
        if (Contains(definition.DisplayName, filter) || definition.SearchTags.Any(s => s.Equals(filter, StringComparison.OrdinalIgnoreCase))) return 2;
        return 3;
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
