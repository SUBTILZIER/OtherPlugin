using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace AutomationStudioWpf.Controls;

/// <summary>One drawing pass behind wires. Only frame headers and narrow borders are interactive.</summary>
public sealed class GraphAnnotationLayer : PaletteDrawingElement
{
    private ObservableCollection<NodeBaseViewModel>? _nodes;
    private readonly HashSet<NodeBaseViewModel> _listening = [];

    private ObservableCollection<GraphCommentFrame>? _frames;
    internal void Attach(ObservableCollection<NodeBaseViewModel>? nodes, ObservableCollection<GraphCommentFrame>? frames = null)
    {
        if (_nodes == nodes && _frames == frames) return;
        if (_frames is not null) _frames.CollectionChanged -= FramesChanged;
        _frames = frames;
        if (_frames is not null) _frames.CollectionChanged += FramesChanged;
        _selected = null;
        _preview = null;
        _paintPreview = null;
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
        ResetFrames();
    }

    private void Reset()
    {
        foreach (var node in _listening) node.PropertyChanged -= Changed;
        _listening.Clear();
        if (_nodes is not null)
            foreach (var node in _nodes)
                if (_listening.Add(node)) node.PropertyChanged += Changed;
        ResetFrames();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NodeBaseViewModel.Annotation) ||
            (sender is NodeBaseViewModel { Annotation: not null } &&
             e.PropertyName is nameof(NodeBaseViewModel.X) or nameof(NodeBaseViewModel.Y) or nameof(NodeBaseViewModel.Height) or
                 nameof(NodeBaseViewModel.Breakpoint)))
            ResetFrames();
    }

    private void FramesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ResetFrames();

    // Cache geometry, never brushes. Pointer movement on an unannotated graph
    // should not walk the entire node collection every frame.
    private GraphCommentFrame[]? _frontToBack;
    private GraphCommentFrame[] FrontToBack => _frontToBack ??=
        GraphFrames.All(_nodes ?? [], _frames).OrderBy(f => f.Width * f.Height).ToArray();
    private void ResetFrames()
    {
        _frontToBack = null;
        InvalidateVisual();
    }
    internal bool HasFrames => FrontToBack.Length > 0;
    internal (GraphCommentFrame? Frame, FrameHandle Part) Hit(Point p,double zoom) => GraphFrames.Hit(FrontToBack,p,zoom);
    private string? _selected;
    private GraphCommentFrame? _preview;
    internal string? Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; InvalidateVisual(); }
    }
    internal GraphCommentFrame? Preview
    {
        get => _preview;
        set { _preview = value; InvalidateVisual(); }
    }

    // Substitute only paint, at the original z-order. Never publish a slider drag to the graph.
    private GraphCommentFrame? _paintPreview;
    internal GraphCommentFrame? PaintPreview
    {
        get => _paintPreview;
        set
        {
            if (_paintPreview == value) return;
            _paintPreview = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_nodes is null) return;
        var frames = FrontToBack;
        for (int i=frames.Length-1;i>=0;i--) Draw(frames[i], frames[i].Id == Selected, false);
        if (_preview is not null) Draw(_preview, true, true);

        void Draw(GraphCommentFrame frame, bool active, bool preview)
        {
            var area = frame.Bounds;
            var paint = _paintPreview?.Id == frame.Id ? _paintPreview : frame;
            var fill = FramePaint.BrushFor(paint, this);
            var ink = fill;
            if (paint.CustomColor is not null)
            {
                var canvas = (SolidColorBrush)FindResource("EditorCanvasGridBackgroundBrush");
                var text = (SolidColorBrush)FindResource("EditorTextBrightBrush");
                var edge = AppThemeService.Readable(fill.Color, canvas.Color, text.Color, 3.1);
                if (edge != fill.Color) ink = new SolidColorBrush(edge);
            }
            var background = (Brush)FindResource("EditorPanelElevatedBrush");
            dc.PushOpacity(FramePaint.Opacity(paint, active));
            dc.DrawRoundedRectangle(fill,null,area,10,10);
            dc.Pop();

            var header = new Rect(area.Left,area.Top,area.Width,GraphCommentFrame.Header);
            dc.DrawRoundedRectangle(background,null,header,9,9);
            dc.PushOpacity(active ? .17 : .1);
            dc.DrawRoundedRectangle(fill,null,header,9,9);
            dc.Pop();
            dc.PushOpacity(active || paint.CustomColor is not null ? 1 : .70);
            var pen = new Pen(ink,active ? 2 : 1.25);
            if (preview) pen.DashStyle=DashStyles.Dash;
            dc.DrawRoundedRectangle(null,pen,area,10,10);
            dc.Pop();
            dc.DrawRoundedRectangle(ink,null,new Rect(area.X+12,area.Y+8,4,18),2,2);

            var label = new FormattedText(string.IsNullOrWhiteSpace(frame.Text) ? "注释" : frame.Text.ReplaceLineEndings(" "),
                CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface(new System.Windows.Media.FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                15,(Brush)FindResource("EditorTextBrightBrush"),VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(20,area.Width-66),MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(label,new Point(area.Left+25,area.Top+(GraphCommentFrame.Header-label.Height)/2));
            var grip = new Pen(ink,1.5);
            for (int i=0;i<3;i++)
            {
                double x=area.Right-25+i*5;
                dc.DrawLine(grip,new Point(x,area.Top+12),new Point(x,area.Top+22));
                double d=6+i*4;
                dc.DrawLine(grip,new Point(area.Right-5,area.Bottom-d-4),new Point(area.Right-d-4,area.Bottom-5));
            }

            if (!active) return;
            foreach (var x in new[]{area.Left,area.Left+area.Width/2,area.Right})
            foreach (var y in new[]{area.Top,area.Top+area.Height/2,area.Bottom})
            {
                if (x!=area.Left && x!=area.Right && y!=area.Top && y!=area.Bottom) continue;
                dc.DrawRoundedRectangle(background,grip,new Rect(x-4,y-4,8,8),2,2);
            }
        }
    }
}
