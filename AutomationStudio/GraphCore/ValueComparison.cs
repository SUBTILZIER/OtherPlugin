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
        if (Number(left, out double a) && Number(right, out double b))
            return op switch
            {
                "GreaterThan" => a > b, "GreaterOrEqual" => a >= b,
                "LessThan" => a < b, "LessOrEqual" => a <= b,
                "NotEqual" => Math.Abs(a - b) > double.Epsilon,
                _ => Math.Abs(a - b) <= double.Epsilon,
            };
        return op switch
        {
            "Equal" => string.Equals(left, right, ignore),
            "NotEqual" => !string.Equals(left, right, ignore),
            _ => false,
        };
    }

    // Runtime pins use invariant decimals. Also accept the active editor's
    // decimal separator but not grouping, so 1.5 never becomes 15 on de-DE.
    private static bool Number(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
         double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) &&
        double.IsFinite(value);
}
