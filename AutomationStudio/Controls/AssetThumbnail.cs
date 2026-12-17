using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Services;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Controls;

/// <summary>Fixed type marks, shared by tile, list and detail views. No graph data is read.</summary>
public sealed class AssetThumbnail : PaletteDrawingElement
{
    public static readonly DependencyProperty AssetProperty = DependencyProperty.Register(nameof(Asset),
        typeof(ContentAssetViewModel), typeof(AssetThumbnail), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public ContentAssetViewModel? Asset
    {
        get => (ContentAssetViewModel?)GetValue(AssetProperty);
        set => SetValue(AssetProperty, value);
    }

    private Brush Ink(string role) => (Brush)FindResource(role);

    private static readonly Geometry Script = Frozen(
        "M8 17H20Q23 17 23 20V32Q23 35 20 35H8Q5 35 5 32V20Q5 17 8 17Z " +
        "M23 26H30V13Q30 11 32 11H37M30 26V39Q30 41 32 41H37 " +
        "M39 5H48Q50 5 50 7V15Q50 17 48 17H39Q37 17 37 15V7Q37 5 39 5Z " +
        "M39 35H48Q50 35 50 37V45Q50 47 48 47H39Q37 47 37 45V37Q37 35 39 35Z");
    private static readonly Geometry Play = Frozen("M12 21.5V30.5L19 26Z");
    private static readonly Geometry Library = Frozen(
        "M12 12V7H45Q49 7 49 11V38H44M7 16H39V44H7Z " +
        "M14 38C23 40 17 20 26 22M14 28H24M26 30L33 38M33 30L26 38");

    protected override void OnRender(DrawingContext dc)
    {
        if (Asset is not { } asset || ActualWidth < 10 || ActualHeight < 10) return;
        if (asset.IsFolder)
        {
            var scale = Math.Min(ActualWidth / 96, ActualHeight / 76);
            dc.PushTransform(new TranslateTransform((ActualWidth - 84 * scale) / 2, (ActualHeight - 60 * scale) / 2));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(Ink("WorkspaceFolderShadeBrush"), null, FolderBack);
            var face = new LinearGradientBrush(((SolidColorBrush)Ink("WorkspaceFolderBrush")).Color,
                ((SolidColorBrush)Ink("WorkspaceFolderShadeBrush")).Color, new Point(0, 1), new Point(1, 0));
            dc.DrawGeometry(face, null, FolderFace);
            dc.Pop();
            dc.Pop();
            return;
        }

        bool script = asset.Kind == ContentAssetKind.Script;
        var ink = Ink(script ? "NodeImageBrush" : "NodeLogicBrush");
        dc.DrawRectangle(Ink("EditorPanelBackgroundBrush"), null, new Rect(RenderSize));
        dc.PushOpacity(.09);
        dc.DrawRectangle(ink, null, new Rect(RenderSize));
        dc.Pop();
        double zoom = Math.Min(1.4, Math.Min(ActualWidth / 62, ActualHeight / 62));
        dc.PushTransform(new TranslateTransform(ActualWidth / 2 - 28 * zoom, ActualHeight / 2 - 26 * zoom));
        dc.PushTransform(new ScaleTransform(zoom, zoom));
        var pen = new Pen(ink, Math.Max(2.5, 1.2 / zoom))
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        dc.DrawGeometry(null, pen, script ? Script : Library);
        if (script) dc.DrawGeometry(ink, null, Play);
        dc.Pop();
        dc.Pop();
    }

    private static readonly Geometry FolderBack = Frozen("M0 5Q0 0 5 0H30L37 7H79Q84 7 84 12V60H0Z");
    private static readonly Geometry FolderFace = Frozen("M0 14H31L38 7H79Q84 7 84 12V58H0Z");
    private static Geometry Frozen(string path)
    {
        var shape = Geometry.Parse(path);
        shape.Freeze();
        return shape;
    }
}
