using System.Windows;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Controls;

/// <summary>
/// WPF retains the brushes recorded by OnRender. Reading a brush with FindResource
/// alone doesn't invalidate the drawing when the palette dictionary is replaced.
/// A dynamic resource on the visual also covers unloaded tabs and local previews,
/// without retaining the control in a global theme event.
/// </summary>
public abstract class PaletteDrawingElement : FrameworkElement
{
    private static readonly DependencyProperty DrawingAppearanceProperty =
        DependencyProperty.Register("DrawingAppearance", typeof(object), typeof(PaletteDrawingElement),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    protected PaletteDrawingElement() =>
        SetResourceReference(DrawingAppearanceProperty, StudioPaletteResources.DrawingAppearanceKey);
}
