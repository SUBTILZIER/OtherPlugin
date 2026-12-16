using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using System.Windows;
using System.Windows.Media;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class DrawingThemeTests
{
    [STATestMethod]
    public void AnnotationRepaintsOnThemeSwitchWithoutMovingTheNode()
    {
        var layer = new GraphAnnotationLayer();
        var start = new NodeFactory().CreateStartNode(48, 64);
        start.Annotation = new GraphAnnotation("marker", "抽取一次");
        layer.Attach([start]);
        VerifyRepaint(layer, "NodeLogicBrush");
        layer.Attach(null);
    }

    [STATestMethod]
    public void ImageResultRepaintsOnAccentChangeWithoutRepeatingTheSearch()
    {
        var preview = new ImageMatchPreview();
        preview.Show(new ImageRecognitionReport(true, 1,
            [new ImageHit(50, 16, 40, 30, 70, 31, 1, 1)], 0, 0, 240, 180,
            "structure", false, false, "", 1));
        VerifyRepaint(preview, "AccentBrush");
    }

    private static void VerifyRepaint(FrameworkElement view, string brush)
    {
        var parent = new System.Windows.Controls.Border { Child = view };
        parent.Resources.MergedDictionaries.Add(new StudioPaletteResources());
        var size = new Size(320, 240);
        parent.Measure(size);
        parent.Arrange(new Rect(size));
        parent.UpdateLayout();
        AssertCurrent();
        // No size, node or image change can mask an obsolete retained drawing.
        foreach (var (mode, accent) in new (AppThemeMode, string)[]
                 { (AppThemeMode.Light, "#385AD6"), (AppThemeMode.Light, "#087553"), (AppThemeMode.Dark, "#8DA8FF") })
        {
            var key = new StudioPaletteResources.Appearance(mode, accent, .62, CanvasPattern.Dots, NodeTint.Balanced);
            parent.Resources.MergedDictionaries[0] = new StudioPaletteResources(key);
            parent.UpdateLayout();
            AssertCurrent();
        }

        void AssertCurrent()
        {
            var expected = ((SolidColorBrush)view.FindResource(brush)).Color;
            var drawing = VisualTreeHelper.GetDrawing(view);
            Assert.IsNotNull(drawing);
            var used = ColorsIn(drawing).Distinct().ToArray();
            Console.WriteLine($"{view.GetType().Name} {brush} expected={expected} painted={string.Join(", ", used)}");
            CollectionAssert.Contains(used, expected);
        }
    }

    private static IEnumerable<Color> ColorsIn(Drawing drawing)
    {
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
                foreach (var color in ColorsIn(child)) yield return color;
        if (drawing is GeometryDrawing { Brush: SolidColorBrush fill }) yield return fill.Color;
    }
}
