using System.Drawing;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace AutomationStudioWpf.Runtime;

// A fork can commit two writers only when either result can stand in for
// the other. This is intentionally stricter than user-facing ==, e.g. a
// date's UTC offset and the sign of floating zero are observable downstream.
internal static class RuntimeValueIdentity
{
    // Runtime JSON arrays come from cloned/deserialized elements. Key the
    // spelling by the existing box, not element contents or execution ID.
    // Split results and prior runs must not be kept alive by the cache.
    private static readonly ConditionalWeakTable<object, string> LegacyText = new();
    private static string Raw(object boxed) =>
        LegacyText.GetValue(boxed, static item => ((JsonElement)item).GetRawText());

    internal static bool Same(object? left, object? right) => (left, right) switch
    {
        _ when ReferenceEquals(left, right) => true,
        (DateTimeOffset a, DateTimeOffset b) => a.EqualsExact(b),
        (double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b),
        (float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b),
        // ArrayValue already caches typed, round-trip JSON. Legacy JSON keeps
        // its original spelling. Both identities match printing and sampling.
        (ArrayValue a, ArrayValue b) => a.Kind == b.Kind && a.ToString() == b.ToString(),
        (JsonElement, JsonElement) => Raw(left) == Raw(right),
        (Point[] a, Point[] b) => a.AsSpan().SequenceEqual(b),
        _ => Equals(left, right)
    };
}
