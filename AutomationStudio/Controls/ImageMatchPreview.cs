using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Runtime;
using Pen = System.Windows.Media.Pen;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Controls;

public sealed class ImageMatchPreview : PaletteDrawingElement
{
    private ImageRecognitionReport? _report;
    private ImageSource? _image;
    private readonly List<Rect> _monitors = [];

    internal void Show(ImageRecognitionReport? report, bool screen = false, ImageSource? image = null)
    {
        _report = report;
        _image = image;
        _monitors.Clear();
        if (screen && report is not null)
            foreach (var m in System.Windows.Forms.Screen.AllScreens)
                _monitors.Add(new Rect(m.Bounds.X, m.Bounds.Y, m.Bounds.Width, m.Bounds.Height));
        Visibility = report is { SourceWidth: > 0, SourceHeight: > 0, Found: true } ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = report is null ? null : string.Join("\n", report.Hits.Select((h, i) =>
            $"{i + 1}   ({h.CenterX}, {h.CenterY})   ·   {h.Width} × {h.Height}   ·   {ImageRecognitionReport.Similarity(h.Score)}"));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_report is not { SourceWidth: > 0, SourceHeight: > 0 } r || ActualWidth < 10 || ActualHeight < 10) return;
        var scale = Math.Min((ActualWidth - 8) / r.SourceWidth, (ActualHeight - 8) / r.SourceHeight);
        var bounds = new Rect((ActualWidth - scale * r.SourceWidth) / 2, (ActualHeight - scale * r.SourceHeight) / 2,
            r.SourceWidth * scale, r.SourceHeight * scale);
        Rect Map(double x, double y, double w, double h) =>
            new(bounds.Left + (x - r.OriginX) * scale, bounds.Top + (y - r.OriginY) * scale, w * scale, h * scale);
        var stroke = new Pen((Brush)FindResource("EditorPanelBorderBrush"), 1);
        dc.DrawRoundedRectangle((Brush)FindResource("EditorCanvasGridBackgroundBrush"), null,
            new Rect(RenderSize), 5, 5);
        dc.DrawRectangle(null, stroke, bounds);
        if (_image is not null) dc.DrawImage(_image, bounds);
        foreach (var m in _monitors) dc.DrawRectangle(null, stroke, Map(m.X, m.Y, m.Width, m.Height));
        var primary = new Pen((Brush)FindResource("AccentBrush"), 2);
        var other = new Pen((Brush)FindResource("NodeImageBrush"), 1.5);
        foreach (var hit in r.Hits.Reverse())
        {
            var box = Map(hit.X, hit.Y, hit.Width, hit.Height);
            var center = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
            var pen = hit == r.Hits[0] ? primary : other;
            dc.DrawRectangle(null, new Pen(System.Windows.Media.Brushes.Black, 3), box);
            dc.DrawRectangle(null, pen, box);
            dc.DrawEllipse(pen.Brush, null, center, 2.2, 2.2);
        }
    }
}
