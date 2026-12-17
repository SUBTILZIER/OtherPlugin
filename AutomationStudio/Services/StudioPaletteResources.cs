using System.Windows;

namespace AutomationStudioWpf.Services;

/// <summary>Replace a complete set of semantic colors as one WPF resource
/// change. Application-level Freezables are frozen after lookup, so assigning
/// a new brush per key used to walk the entire graph over a hundred times.</summary>
public sealed class StudioPaletteResources : ResourceDictionary
{
    internal const string DrawingAppearanceKey = "StudioDrawingAppearance";

    internal readonly record struct Appearance(AppThemeMode Mode, string Accent, double Strength,
        CanvasPattern Pattern, NodeTint Tint);

    public StudioPaletteResources() : this(new(AppSettings.DefaultTheme, AppThemeService.DefaultAccent(AppSettings.DefaultTheme),
        .62, CanvasPattern.Grid, NodeTint.Balanced)) { }

    internal StudioPaletteResources(Appearance appearance)
    {
        Key = appearance;
        Add(DrawingAppearanceKey, appearance);
        AppThemeService.Fill(this, appearance);
    }

    internal Appearance Key { get; }
}
