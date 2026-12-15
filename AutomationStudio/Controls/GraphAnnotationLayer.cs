using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace AutomationStudioWpf.Controls;

/// <summary>Annotations live behind the graph. Their bounds follow members
/// and never participate in connection hit testing or runtime traversal.</summary>
public sealed class GraphAnnotationLayer : FrameworkElement
{
    private ObservableCollection<NodeBaseViewModel>? _nodes;
    private readonly HashSet<NodeBaseViewModel> _listening = [];

    internal void Attach(ObservableCollection<NodeBaseViewModel>? nodes)
    {
        if (_nodes == nodes) return;
        if (_nodes is not null) _nodes.CollectionChanged -= CollectionChanged;
        _nodes = nodes;
        if (_nodes is not null) _nodes.CollectionChanged += CollectionChanged;
        Reset();
    }

    private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) { Reset(); return; }
        if (e.OldItems is not null)
            foreach (NodeBaseViewModel old in e.OldItems)
                if (_listening.Remove(old)) old.PropertyChanged -= Changed;
        if (e.NewItems is not null)
            foreach (NodeBaseViewModel node in e.NewItems)
                if (_listening.Add(node)) node.PropertyChanged += Changed;
        InvalidateVisual();
    }

    private void Reset()
    {
        foreach (var node in _listening) node.PropertyChanged -= Changed;
        _listening.Clear();
        if (_nodes is not null)
            foreach (var node in _nodes)
                if (_listening.Add(node)) node.PropertyChanged += Changed;
        InvalidateVisual();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NodeBaseViewModel.Annotation) ||
            (sender is NodeBaseViewModel { Annotation: not null } &&
             e.PropertyName is nameof(NodeBaseViewModel.X) or nameof(NodeBaseViewModel.Y) or nameof(NodeBaseViewModel.Height)))
            InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_nodes is null) return;
        var stroke = (Brush)FindResource("NodeLogicBrush");
        foreach (var group in _nodes.Where(n => !string.IsNullOrEmpty(n.Annotation?.Id)).GroupBy(n => n.Annotation!.Id))
        {
            var caption = group.First().Annotation!.Text;
            var area = new Rect(new Point(group.Min(n => n.X) - 20, group.Min(n => n.Y) - 50),
                new Point(group.Max(n => n.X + n.Width) + 20, group.Max(n => n.Y + n.Height) + 20));
            dc.PushOpacity(.09);
            dc.DrawRoundedRectangle(stroke, null, area, 10, 10);
            dc.Pop();
            dc.PushOpacity(.7);
            dc.DrawRoundedRectangle(null, new Pen(stroke, 1), area, 10, 10);
            dc.Pop();
            var label = new FormattedText(string.IsNullOrWhiteSpace(caption) ? "注释" : caption,
                CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"),
                15, stroke, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(20, area.Width - 32), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            dc.DrawText(label, new Point(area.Left + 15, area.Top + 10));
        }
    }
}
