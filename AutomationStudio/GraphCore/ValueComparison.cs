using System.Globalization;

namespace AutomationStudioWpf.GraphCore;

/// <summary>One vocabulary for inspector, runtime, card summaries and pseudocode.</summary>
internal static class ValueComparison
{
    internal sealed record Operation(string Key, string Symbol, string Label);

    public static IReadOnlyList<Operation> Operations { get; } =
    [
        new("Equal", "==", "等于  ="),
        new("NotEqual", "!=", "不等于  ≠"),
        new("GreaterThan", ">", "大于  >"),
        new("GreaterOrEqual", ">=", "大于等于  ≥"),
        new("LessThan", "<", "小于  <"),
        new("LessOrEqual", "<=", "小于等于  ≤"),
        new("Contains", "contains", "文本包含"),
        new("NotContains", "not contains", "文本不包含"),
        new("StartsWith", "starts with", "文本开头是"),
        new("EndsWith", "ends with", "文本结尾是"),
    ];

    public static Operation Resolve(string? input)
    {
        string name = input?.Trim() ?? "";
        return Operations.FirstOrDefault(op => op.Key.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            op.Symbol.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Operations[0];
    }

    public static bool Evaluate(string left, string right, string? key)
    {
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        string op = Resolve(key).Key;
        // Text operators stay textual even when both sides look numeric.
        switch (op)
        {
            case "Contains": return left.Contains(right, ignore);
            case "NotContains": return !left.Contains(right, ignore);
            case "StartsWith": return left.StartsWith(right, ignore);
            case "EndsWith": return left.EndsWith(right, ignore);
        }
        if (Number(left, out double a, out var first) && Number(right, out double b, out var second))
        {
            int order = a.CompareTo(b);
            if (order == 0 && left != right)
                order = CompareTiedValues(left, first, a, right, second, b);
            return op switch
            {
                "GreaterThan" => order > 0, "GreaterOrEqual" => order >= 0,
                "LessThan" => order < 0, "LessOrEqual" => order <= 0,
                "NotEqual" => order != 0,
                _ => order == 0,
            };
        }
        return op switch
        {
            "Equal" => string.Equals(left, right, ignore),
            "NotEqual" => !string.Equals(left, right, ignore),
            _ => false,
        };
    }

    // Runtime pins use invariant decimals. Also accept the active editor's
    // decimal separator but not grouping, so 1.5 never becomes 15 on de-DE.
    private static bool Number(string text, out double value, out CultureInfo culture)
    {
        culture = CultureInfo.InvariantCulture;
        if (!double.TryParse(text, NumberStyles.Float, culture, out value))
        {
            culture = CultureInfo.CurrentCulture;
            if (!double.TryParse(text, NumberStyles.Float, culture, out value)) return false;
        }
        return double.IsFinite(value);
    }

    // Distinct decimal spellings, such as adjacent 18-digit IDs, may round
    // to the same double. Compare their significant digits only on a tie.
    // The syntax is already validated. No big-number or exponent expansion.
    private static int CompareTiedValues(ReadOnlySpan<char> left, CultureInfo first, double a,
        ReadOnlySpan<char> right, CultureInfo second, double b)
    {
        long x = Order(ref left, first), y = Order(ref right, second);
        int sign = left.IsEmpty ? 0 : double.IsNegative(a) ? -1 : 1;
        int other = right.IsEmpty ? 0 : double.IsNegative(b) ? -1 : 1;
        if (sign != other) return sign.CompareTo(other);
        if (x != y) return sign * x.CompareTo(y);
        while (!left.IsEmpty || !right.IsEmpty)
        {
            int diff = Digit(ref left) - Digit(ref right);
            if (diff != 0) return sign * diff;
        }
        return 0;

        static long Order(ref ReadOnlySpan<char> text, CultureInfo culture)
        {
            int e = text.IndexOfAny('e', 'E');
            int shift = 0;
            if (e >= 0)
            {
                if (!int.TryParse(text[(e + 1)..], NumberStyles.Integer, culture, out shift))
                {
                    // A finite double with an exponent outside Int32 can only
                    // be zero or have underflowed even before normalization.
                    text = default;
                    return 0;
                }
                text = text[..e];
            }
            int radix = text.IndexOf(culture.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal);
            long order = shift;
            int start = -1;
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsAsciiDigit(text[i])) continue;
                if (radix < 0 || i < radix) order++;
                if (start >= 0) continue;
                if (text[i] == '0') order--;
                else start = i;
            }
            text = start < 0 ? default : text[start..];
            return order;
        }

        static int Digit(ref ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty)
            {
                char value = text[0];
                text = text[1..];
                if (char.IsAsciiDigit(value)) return value - '0';
            }
            return 0;
        }
    }
}
