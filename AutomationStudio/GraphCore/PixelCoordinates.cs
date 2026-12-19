using System.Drawing;
using System.Globalization;

namespace AutomationStudioWpf.GraphCore;

internal static class PixelCoordinates
{
    internal const string Error = "坐标需要 X,Y 两个有限数值，范围 −2147483648 ～ 2147483647。";

    internal static bool TryCreate(double x, double y, out Point point)
    {
        point = default;
        if (!(x is >= int.MinValue and <= int.MaxValue && y is >= int.MinValue and <= int.MaxValue)) return false;
        point = new Point((int)Math.Round(x, MidpointRounding.AwayFromZero),
            (int)Math.Round(y, MidpointRounding.AwayFromZero));
        return true;
    }

    internal static bool TryParse(string text, out Point point)
    {
        point = default;
        text = text.Trim();
        if (text.StartsWith('(') && text.EndsWith(')')) text = text[1..^1];
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && Read(parts[0], out var x) && Read(parts[1], out var y) &&
            TryCreate(x, y, out point);
    }

    internal static bool Read(string text, out double number) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && !text.Contains('\0')
            && number is >= int.MinValue and <= int.MaxValue;
}
