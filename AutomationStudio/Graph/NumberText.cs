using System.Globalization;

namespace AutomationStudioWpf.Graph;

/// <summary>Presentation and default conversion to text only. Never parse an
/// already formatted string to infer a type, or round a stored literal.</summary>
internal static class NumberText
{
    internal static string Float(double number, string format = "R", CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var text = number.ToString(format, culture);
        return double.IsFinite(number) ? WithDecimal(text, culture) : text;
    }

    internal static string Float(float number) => float.IsFinite(number)
        ? WithDecimal(number.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
        : number.ToString(CultureInfo.InvariantCulture);

    private static string WithDecimal(string text, CultureInfo culture)
    {
        string dot = culture.NumberFormat.NumberDecimalSeparator;
        if (text.Contains(dot, StringComparison.Ordinal)) return text;
        int exponent = text.IndexOfAny(['E', 'e']);
        return text.Insert(exponent < 0 ? text.Length : exponent, dot + "0");
    }

    internal static string Literal(double number, PinKind kind, CultureInfo? culture = null) =>
        kind == PinKind.Float ? Float(number, culture: culture) : number.ToString("R", culture ?? CultureInfo.InvariantCulture);
}
