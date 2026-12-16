using System.Windows;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using WpfColor = System.Windows.Media.Color;

namespace AutomationStudioWpf.Services;

internal static class FramePaint
{
    internal static bool TryRgb(string? value, out WpfColor color)
    {
        color = default;
        var hex = value?.Trim();
        if (hex?.StartsWith('#') == true) hex = hex[1..];
        return hex is { Length: 6 } && hex.All(Uri.IsHexDigit) &&
            AppThemeService.TryParseColor(hex, out color);
    }

    internal static GraphCommentFrame Preset(GraphCommentFrame frame, int tone) =>
        frame with { Tone = Math.Clamp(tone, 0, GraphFrames.Brushes.Length - 1), CustomColor = null, FillOpacityPercent = null };

    internal static GraphCommentFrame Normalize(GraphCommentFrame frame)
    {
        var fallback = Preset(frame, frame.Tone);
        return TryRgb(frame.CustomColor, out var rgb)
            ? fallback with { CustomColor = AppThemeService.ToHex(rgb), FillOpacityPercent = Math.Clamp(frame.FillOpacityPercent ?? 10, 0, 100) }
            : fallback;
    }

    internal static SolidColorBrush BrushFor(GraphCommentFrame frame, FrameworkElement owner)
    {
        if (!TryRgb(frame.CustomColor, out var rgb))
            return (SolidColorBrush)owner.FindResource(GraphFrames.Brushes[Math.Clamp(frame.Tone, 0, GraphFrames.Brushes.Length - 1)]);
        var brush = new SolidColorBrush(rgb);
        brush.Freeze();
        return brush;
    }

    internal static double Opacity(GraphCommentFrame frame, bool active) =>
        frame.FillOpacityPercent is int percent ? Math.Clamp(percent, 0, 100) / 100d : active ? .095 : .055;
}
