using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using WpfButton = System.Windows.Controls.Button;
using WpfPath = System.Windows.Shapes.Path;
using Brushes = System.Windows.Media.Brushes;
using Orientation = System.Windows.Controls.Orientation;

namespace AutomationStudioWpf.Interaction;

internal sealed partial class NodePaletteController
{
    private sealed record IconInfo(NodeKind NodeKind, string PresentationKey);
    private sealed record DefinitionRow(Grid Root, WpfButton Action, WpfButton Favorite, WpfPath Star);
    private readonly Dictionary<NodeKind, DefinitionRow> _rows = [];
    private readonly Dictionary<int, (int Position, INodeDefinition Definition)> _pendingRows = [];
    private EditorSurfaceControl? _surface;
    private Func<AppSettings>? _getSettings;
    private Action? _saveSettings;
    private string _category = "All";
    private string _filter = "";

    internal void BindPresentation(EditorSurfaceControl surface, Func<AppSettings> getSettings, Action save)
    {
        if (_surface != null) _surface.PaletteScroll.ScrollChanged -= RealizeVisibleRows;
        _surface = surface;
        surface.PaletteScroll.ScrollChanged += RealizeVisibleRows;
        _getSettings = getSettings;
        _saveSettings = save;
    }

    private bool Favorites(INodeDefinition definition) =>
        _getSettings?.Invoke().FavoriteNodes.Contains(definition.TypeKey, StringComparer.OrdinalIgnoreCase) == true;

    private void ToggleFavorite(NodeKind kind)
    {
        if (_getSettings is null || !_nodeRegistry.TryGetDefinition(kind, out var def)) return;
        var keys = _getSettings().FavoriteNodes;
        if (Favorites(def)) keys.RemoveAll(k => string.Equals(k, def.TypeKey, StringComparison.OrdinalIgnoreCase));
        else keys.Insert(0, def.TypeKey);
        _saveSettings?.Invoke();
        int index = _selectedIndex;
        if (_category == "Starred") Filter(_filter);
        if (_rows.TryGetValue(kind, out var row)) UpdateStar(row, def);
        if (_paletteButtons.Count > 0 && index >= 0) SelectButton(Math.Min(index, _paletteButtons.Count - 1));
        _searchBox.Focus();
    }

    private void UpdateStar(DefinitionRow row, INodeDefinition definition)
    {
        bool selected = Favorites(definition);
        row.Favorite.ToolTip = selected ? "取消收藏" : "收藏此节点";
        row.Star.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
            selected ? "NodeLogBrush" : "EditorMutedTextBrush");
        if (selected) row.Star.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "NodeLogBrush");
        else row.Star.Fill = Brushes.Transparent;
        row.Star.Opacity = selected ? 1 : .6;
    }

    internal void ChangeCategory(string? category)
    {
        if (!IsOpen) return;
        _category = category ?? _category;
        Filter(_searchBox.Text.Trim());
        _searchBox.Focus();
    }

    private void RefreshChrome()
    {
        if (_surface is not { } s) return;
        s.PaletteTitle.Text = _insertion is not null ? "插入执行线" : _source is null ? "添加节点" :
            $"{(_source.IsInput ? "选择输入源" : "连接到")}  ·  {_source.Owner.Title} / {(string.IsNullOrEmpty(_source.Label) ? _source.KindLabel : _source.Label)}";
        s.PaletteCount.Text = $"{_paletteButtons.Count} 项";
        s.PaletteMatchOnly.Visibility = _source is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var btn in new[] { s.PaletteAll, s.PaletteCompare, s.PaletteConvert, s.PaletteText, s.PaletteMath, s.PaletteData, s.PaletteDevice, s.PaletteLogic, s.PaletteStarred })
        {
            bool active = (string)btn.Tag == _category;
            System.Windows.Controls.Primitives.Selector.SetIsSelected(btn, active);
            btn.SetResourceReference(WpfButton.ForegroundProperty, active ? "EditorSelectedAccentBrush" : "EditorMutedTextBrush");
            btn.SetResourceReference(WpfButton.BackgroundProperty, active ? "EditorSectionHeaderAccentBrush" : "StudioTransparentBrush");
        }
        s.PaletteCompare.Visibility = s.PaletteConvert.Visibility = s.PaletteData.Visibility =
            s.PaletteText.Visibility = s.PaletteMath.Visibility = _insertion is null ? Visibility.Visible : Visibility.Collapsed;
        s.PaletteScroll.ScrollToTop();
    }

    private void AddDefinition(INodeDefinition def)
    {
        // Hundreds of row templates are expensive even when scrolled offscreen.
        // Preserve the full scroll extent and keyboard order, materializing
        // only the first page, the selection, and rows near the viewport.
        if (_surface != null && _paletteButtons.Count >= 18)
        {
            _pendingRows.Add(_paletteButtons.Count,(_content.Children.Count,def));
            _paletteButtons.Add(null);
            _content.Children.Add(new Border { Height = 33, IsHitTestVisible = false });
            return;
        }
        var row = GetRow(def);
        _content.Children.Add(row.Root);
        _paletteButtons.Add(row.Action);
        if (_selectedIndex < 0) _selectedIndex = 0;
    }

    private WpfButton Realize(int index)
    {
        if (_paletteButtons[index] is { } existing) return existing;
        var (position,def) = _pendingRows[index];
        _pendingRows.Remove(index);
        var row = GetRow(def);
        _paletteButtons[index] = row.Action;
        System.Windows.Controls.Primitives.Selector.SetIsSelected(row.Action,index==_selectedIndex);
        _content.Children.RemoveAt(position);
        _content.Children.Insert(position,row.Root);
        return row.Action;
    }

    private void RealizeVisibleRows(object sender, ScrollChangedEventArgs e)
    {
        if (!IsOpen || _pendingRows.Count == 0 || !ReferenceEquals(e.OriginalSource,sender)) return;
        double top = e.VerticalOffset - 165, bottom = e.VerticalOffset + e.ViewportHeight + 165;
        foreach (var index in _pendingRows.Keys.ToArray())
        {
            var slot = _content.Children[_pendingRows[index].Position];
            if (!slot.IsArrangeValid) continue;
            double y = VisualTreeHelper.GetOffset(slot).Y;
            if (y >= top && y < bottom) Realize(index);
        }
    }

    private DefinitionRow GetRow(INodeDefinition def)
    {
        if (!_rows.TryGetValue(def.NodeKind, out var row))
        {
            var root = new Grid();
            var action = CreateMenuButton(def.DisplayName, def.NodeKind, def.NodeKind);
            action.Margin = new Thickness(0, 1, 0, 1);
            action.Padding = new Thickness(9, 3, 37, 3);
            action.Click += NodeButton_Click;
            string help = def.ValidationHints.GetValueOrDefault("description") ?? $"{def.Category}  ·  {def.TypeKey}";
            action.ToolTip = help;
            root.Children.Add(action);
            var star = new WpfPath
            {
                Style = (Style)_content.FindResource("OutlineGlyph"),
                Data = (Geometry)_content.FindResource("Glyph.Star"),
                Width = 13, Height = 13, StrokeThickness = 1.25,
            };
            var favorite = new WpfButton
            {
                Style = (Style)_content.FindResource("PlainAction"), Content = star,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
                Focusable = false, Width = 26, Height = 26, MinHeight = 0, Padding = new Thickness(3),
            };
            AutomationProperties.SetName(favorite, "收藏：" + def.DisplayName);
            favorite.Click += (_, _) => ToggleFavorite(def.NodeKind);
            root.Children.Add(favorite);
            row = new(root, action, favorite, star);
            _rows.Add(def.NodeKind, row);
        }
        UpdateStar(row, def);
        return row;
    }

    private WpfButton CreateMenuButton(string title, object tag, NodeKind? type = null, string? caption = null)
    {
        var panel = new DockPanel();
        var kind = type ?? (tag is PaletteAsset ? NodeKind.FunctionCall : NodeKind.CustomEventCall);
        var icon = new WpfPath
        {
            Style = (Style)_content.FindResource("GraphKindIcon"),
            DataContext = new IconInfo(kind, NodePresentationCatalog.Get(kind).ThemeResourceKey),
            Width = 15, Height = 15, Margin = new Thickness(0, 0, 11, 0),
        };
        panel.Children.Add(icon);
        var numeric = NumericCatalog.Find(kind);
        var tool = ValueToolCatalog.Find(kind);
        caption ??= BlueprintOperator.Find(kind) != null ? "布尔" :
            tool is { Outputs.Length: > 3 } ? $"{tool.Outputs.Length} 个输出" :
            tool is not null ? string.Join(" · ", tool.Outputs.Select(p => p.Label)) :
            numeric is not null ? numeric.OutputLabel :
            NodeTraits.IsPure(kind) ? "纯运算" : kind == NodeKind.FunctionCall ? "函数" : "";
        if (caption.Length > 0)
        {
            var meta = new TextBlock
            {
                Text = caption, VerticalAlignment = VerticalAlignment.Center, FontSize = 11,
                Margin = new Thickness(8, 0, 2, 0),
            };
            if (numeric is not null) meta.Foreground = PinBrushes.ForKind(numeric.Output);
            else if (tool is not null) meta.Foreground = PinBrushes.ForKind(tool.Outputs[0].Kind);
            else meta.SetResourceReference(TextBlock.ForegroundProperty, "EditorMutedTextBrush");
            DockPanel.SetDock(meta, Dock.Right);
            panel.Children.Add(meta);
        }
        var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrush");
        panel.Children.Add(label);
        var button = new WpfButton
        {
            Content = panel, Focusable = false, Padding = new Thickness(9, 3, 8, 3),
            Margin = new Thickness(0, 1, 0, 1), MinHeight = 31,
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand, Tag = tag, ToolTip = "创建 " + title,
        };
        AutomationProperties.SetName(button, title);
        return button;
    }
}
