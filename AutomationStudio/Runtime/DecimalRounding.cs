using System.Globalization;
using System.Numerics;

namespace AutomationStudioWpf.Runtime;

/// <summary>
/// Explicit base-10 precision, not storage or ordinary floating-point math.
/// Use the round-trip decimal rather than biasing the input by an epsilon:
/// a value on either side of a midpoint must stay on its own side.
/// </summary>
internal static class DecimalRounding
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    // A large value's short token may omit exact digits (e.g.
    // 123456789012345.375 prints as ...345.38). If the binary fraction
    // fits through the rounding digit, its fixed expansion is exact.
    private static string Literal(double value, int places, string? roundTrip = null) =>
        double.IsInteger(Math.ScaleB(value, places + 1))
            ? value.ToString("F" + (places + 1).ToString(Culture), Culture)
            : roundTrip ?? value.ToString("R", Culture);

    // Called only for non-integral inputs, and precision 0..15.
    internal static decimal ToPlaces(double value, int places, string? roundTrip = null)
    {
        ReadOnlySpan<char> text = Literal(value, places, roundTrip);
        int e = text.IndexOf('E');
        if (e < 0)
            return decimal.Round(decimal.Parse(text, Culture), places, MidpointRounding.AwayFromZero);

        // Scientific notation here has a negative exponent. Round the
        // significand first: parsing tiny values directly into a decimal can
        // round them to 28 places before the requested precision is applied.
        int shift = -int.Parse(text[(e + 1)..], Culture);
        if (shift > places + 1) return 0m;
        decimal significand = decimal.Parse(text[..e], Culture);
        int scale = Math.Min(shift, places);
        if (shift > places) significand /= 10;
        return decimal.Round(significand, places - scale, MidpointRounding.AwayFromZero) *
               new decimal(1, 0, 0, false, (byte)scale);
    }

    // Callers check their own limits (32-bit delay or exact millisecond
    // resolution). Round seconds first, so 0.5005 s cannot turn into 500 ms.
    internal static double Milliseconds(double seconds) => double.IsInteger(seconds)
        ? seconds * 1000
        : (double)(ToPlaces(seconds, 3) * 1000m);

    internal static long DateTicks(double seconds)
    {
        // DateTimeOffset.AddSeconds truncates a binary product: even 1.001 s
        // can lose one tick, visibly changing the resulting millisecond.
        if (!double.IsFinite(seconds) || Math.Abs(seconds) >= DateTime.MaxValue.Ticks / TimeSpan.TicksPerSecond + 1)
            throw new FormatException("秒数超出日期时间范围。");
        decimal rounded = double.IsInteger(seconds) ? (decimal)seconds : ToPlaces(seconds, 7);
        return (long)(rounded * TimeSpan.TicksPerSecond);
    }

    internal static double Snap(double value, double step)
    {
        // Preserve the evaluator's finite-range check and negative zero.
        if (value == 0 || !double.IsFinite(value / step)) return value / step;
        if (step == 1) return Math.Round(value, MidpointRounding.AwayFromZero);

        // Work in a common base-10 unit. Neither 0.15/0.1 nor 3*0.1
        // is exact in binary. Integer remainder gives the exact tie test,
        // including scientific scales outside the range of System.Decimal.
        var (unit, stepPower) = Split(step.ToString(double.IsInteger(step) ? "F0" : "R", Culture));
        double absolute = Math.Abs(value);
        // Base the rounding digit on the step, not on maximum precision.
        // E.g. a 0.1 grid and F1 must agree even at 1234567890123.15.
        var (magnitude, inputPower) = Split(double.IsInteger(absolute)
            ? absolute.ToString("F0", Culture) : Literal(absolute, Math.Clamp(-stepPower, 0, 15)));
        int power = Math.Min(inputPower, stepPower);
        magnitude *= BigInteger.Pow(10, inputPower - power);
        unit *= BigInteger.Pow(10, stepPower - power);
        var count = BigInteger.DivRem(magnitude, unit, out var remainder);
        if (remainder.IsZero) return value;
        if (remainder * 2 >= unit) count++;
        string snapped = (count * unit).ToString(Culture) + "E" + power.ToString(Culture);
        return Math.CopySign(double.Parse(snapped, Culture), value);
    }

    private static (BigInteger Digits, int Power) Split(string text)
    {
        int e = text.IndexOf('E');
        int power = e < 0 ? 0 : int.Parse(text.AsSpan(e + 1), Culture);
        if (e >= 0) text = text[..e];
        int dot = text.IndexOf('.');
        if (dot >= 0)
        {
            power -= text.Length - dot - 1;
            text = text.Remove(dot, 1);
        }
        return (BigInteger.Parse(text, Culture), power);
    }
}
