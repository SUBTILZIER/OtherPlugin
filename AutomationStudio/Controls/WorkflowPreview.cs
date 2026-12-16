using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace AutomationStudioWpf.Controls;

public enum PreviewScene { Vision, Branch, Random, Appearance }

/// <summary>Resolution-independent diagrams. The settings previews use the same
/// palette calculation as the live editor; the start-page previews use live brushes.</summary>
public sealed class WorkflowPreview : PaletteDrawingElement
{
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene),
        typeof(PreviewScene), typeof(WorkflowPreview), new FrameworkPropertyMetadata(PreviewScene.Vision,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public PreviewScene Scene { get => (PreviewScene)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }

    private Dictionary<string, Brush>? _preview;
    private CanvasPattern _pattern;
    private double _tint;

    internal void ShowTheme(AppThemeMode mode, string? accent, double strength,
        CanvasPattern pattern = CanvasPattern.Dots, NodeTint tint = NodeTint.Balanced)
    {
        _pattern = pattern;
        _tint = AppThemeService.HeaderStrength(mode, tint);
        _preview = AppThemeService.PaletteFor(mode, accent, strength)
            .ToDictionary(p => p.Key, p => (Brush)new SolidColorBrush(p.Value));
        InvalidateVisual();
    }

    private Brush Ink(string role) => _preview is not null ? _preview[role] : (Brush)FindResource(role);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 90 || ActualHeight < 18) return;
        double w = ActualWidth, h = ActualHeight;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize), 7, 7));
        dc.DrawRectangle(Ink("EditorCanvasGridBackgroundBrush"), null, new Rect(RenderSize));
        var dots = Ink("EditorCanvasGridLineBrush");
        bool thumb = Scene == PreviewScene.Appearance;
        int spacing = thumb ? 8 : 15;
        var pattern = thumb ? _pattern : TryFindResource("StudioPatternMode") is CanvasPattern active ? active : CanvasPattern.Dots;
        if (pattern == CanvasPattern.Grid)
        {
            var pen = new Pen(dots, thumb ? .6 : 1);
            dc.PushOpacity(thumb ? .42 : 1);
            for (int i = 0; i < w; i += spacing) dc.DrawLine(pen, new Point(i, 0), new Point(i, h));
            for (int j = 0; j < h; j += spacing) dc.DrawLine(pen, new Point(0, j), new Point(w, j));
            dc.Pop();
        }
        else if (pattern == CanvasPattern.Dots)
        {
            for (int i = spacing / 2; i < w; i += spacing)
                for (int j = spacing / 2; j < h; j += spacing)
                    dc.DrawEllipse(dots, null, new Point(i, j), thumb ? .55 : .85, thumb ? .55 : .85);
        }

        if (thumb) DrawEditor(dc, w, h);
        else DrawDiagram(dc, w, h);
        dc.Pop();
    }

    private void DrawEditor(DrawingContext dc, double w, double h)
    {
        var editor = Ink("EditorPanelElevatedBrush");
        var ctrl = Ink("EditorPanelStrongBorderBrush");
        var accent = Ink("AccentBrush");
        var text = Ink("EditorMutedTextBrush");
        var neutral = Ink("StudioNodeDividerBrush");
        double right = w * .76;
        void Block(Brush fill, double x, double y, double width, double height, double radius = 2) =>
            dc.DrawRoundedRectangle(fill, null, new Rect(x, y, width, height), radius, radius);
        Block(Ink("EditorChromeBrush"), 0, 0, w, 14, 0);
        Block(editor, right, 14, w - right, h - 14, 0);
        Block(editor, 0, 14, 19, h - 14, 0);
        Block(accent, 6, 4, 6, 6);
        Block(text, 16, 6, 32, 2);
        Block(accent, w - 31, 4, 25, 6);
        for (int i = 0; i < 4; ++i)
            Block(i == 1 ? accent : ctrl, 7, 22 + 13 * i, 5, 5);
        for (int i = 0; i < 3; ++i)
        {
            Block(text, right + 7, 22 + i * 21, 18, 2);
            Block(Ink("InputBackgroundBrush"), right + 6, 27 + i * 21, Math.Max(2, w - right - 13), 9);
            Block(ctrl, right + 10, 31 + i * 21, 14 + 4 * i, 1);
        }
        double width = (right - 19) / 3.75, x1 = 28, x2 = w * .34, x3 = right - width - 9, y = (h + 14) / 2;
        var wire = Ink("EditorExecutionPinBrush");
        Curve(dc, wire, x1 + width, y, x2, y, 1.3);
        Curve(dc, wire, x2 + width, y - 5, x3, y - 14, 1.3);
        Curve(dc, wire, x2 + width, y + 6, x3, y + 14, 1.3);
        void Node(double x, double cy, string category, bool selected = false)
        {
            double height = selected ? 32 : 22;
            dc.DrawRoundedRectangle(Ink("EditorNodeBackgroundBrush"), new Pen(selected ? accent : ctrl, selected ? 1.6 : 1),
                new Rect(x, cy - height / 2, width, height), 3, 3);
            dc.PushOpacity(_tint);
            Block(Ink(category), x + 1, cy - height / 2 + 1, width - 2, 8);
            dc.Pop();
            Block(Ink(category), x + 4, cy - height / 2 + 4, width * .5, 3);
            Block(neutral, x + 3, cy - height / 2 + 9, width - 6, 1);
            Block(text, x + 5, cy + 3, width * .58, 2);
            if (selected) Block(accent, x + 5, cy + 8, width * .39, 2);
        }
        Node(x1, y, "NodeEntryBrush");
        Node(x2, y, "NodeImageBrush", true);
        Node(x3, y - 14, "NodeLogicBrush");
        Node(x3, y + 14, "NodeLogBrush");
    }

    private void DrawDiagram(DrawingContext dc, double w, double h)
    {
        double scale = Math.Min(w / 258, h / 108);
        dc.PushTransform(new TranslateTransform((w - scale * 258) / 2, (h - scale * 108) / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        var wire = Ink("EditorExecutionPinBrush");
        var accent = Ink("EditorSelectedAccentBrush");
        var entry = Ink("NodeEntryBrush");
        var logic = Ink("NodeLogicBrush");
        var action = Ink("NodeActionBrush");
        var numeric = Ink("NodeMathBrush");
        switch (Scene)
        {
            case PreviewScene.Vision:
                Curve(dc, wire, 48, 54, 92, 54);
                Curve(dc, wire, 148, 47, 192, 37);
                Curve(dc, Ink("EditorVectorPinBrush"), 148, 64, 192, 67);
                Tile(dc, 12, 36, 36, 36, entry, "Run");
                Tile(dc, 92, 30, 56, 48, Ink("NodeImageBrush"), "Image");
                Tile(dc, 192, 25, 50, 56, action, "Pick");
                break;
            case PreviewScene.Branch:
                Curve(dc, wire, 46, 54, 102, 54);
                Curve(dc, entry, 146, 48, 207, 29);
                Curve(dc, Ink("NodeNoticeBrush"), 146, 61, 207, 79);
                Tile(dc, 10, 36, 36, 36, action, "Time");
                Tile(dc, 102, 32, 44, 44, logic, "Branch");
                Tile(dc, 207, 13, 32, 32, entry, "Done");
                Tile(dc, 207, 63, 32, 32, Ink("NodeNoticeBrush"), "Close");
                break;
            case PreviewScene.Random:
                Curve(dc, wire, 86, 27, 144, 42);
                Curve(dc, Ink("EditorIntegerPinBrush"), 87, 77, 144, 67);
                Curve(dc, wire, 195, 42, 229, 42);
                dc.DrawEllipse(accent, null, new Point(229, 42), 3, 3);
                Tile(dc, 55, 12, 31, 31, entry, "Run");
                Tile(dc, 32, 58, 55, 38, numeric, "Dice");
                Tile(dc, 144, 30, 51, 50, action, "Time");
                break;
        }
        dc.Pop();
        dc.Pop();
    }

    private void Tile(DrawingContext dc, double x, double y, double w, double h, Brush tint, string glyph)
    {
        var rect = new Rect(x, y, w, h);
        dc.DrawRoundedRectangle(Ink("StudioPopupShadowBrush"), null, new Rect(x, y + 3, w, h), 8, 8);
        dc.DrawRoundedRectangle(Ink("EditorNodeBackgroundBrush"), null, rect, 8, 8);
        dc.PushOpacity(.1);
        dc.DrawRoundedRectangle(tint, null, rect, 8, 8);
        dc.Pop();
        dc.PushOpacity(.54);
        dc.DrawRoundedRectangle(null, new Pen(tint, 1.15), rect, 8, 8);
        dc.Pop();
        if (TryFindResource($"Glyph.{glyph}") is not Geometry path) return;
        var bounds = path.Bounds;
        double size = Math.Min(h, w) * .5;
        double k = size / Math.Max(bounds.Width, bounds.Height);
        dc.PushTransform(new TranslateTransform(x + w / 2 - (bounds.Left + bounds.Width / 2) * k,
                                                y + h / 2 - (bounds.Top + bounds.Height / 2) * k));
        dc.PushTransform(new ScaleTransform(k, k));
        dc.DrawGeometry(null, new Pen(tint, 1.7 / k) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
        dc.Pop();
        dc.Pop();
    }

    private static void Curve(DrawingContext dc, Brush brush, double x1, double y1, double x2, double y2, double width = 1.6)
    {
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            double mid = (x1 + x2) * .5;
            ctx.BeginFigure(new Point(x1, y1), false, false);
            ctx.BezierTo(new Point(mid, y1), new Point(mid, y2), new Point(x2, y2), true, true);
        }
        path.Freeze();
        dc.DrawGeometry(null, new Pen(brush, width), path);
    }
}
