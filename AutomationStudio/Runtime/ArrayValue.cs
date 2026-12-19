using System.Drawing;
using System.Globalization;
using System.Text.Json;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

/// <summary>Immutable, homogeneous value shared by reads, function parameters and
/// loop snapshots. Editing nodes return a new value, never change a variable in place.</summary>
internal sealed class ArrayValue
{
    internal const int MaxCount = 4096;
    internal const int MaxLength = 65536;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new FloatingPointWriter() }
    };
    // Keep [1.0] distinct from [1] even when a typed array passes through a
    // JSON/display field. Emit a JSON number, not a quoted string.
    private sealed class FloatingPointWriter : System.Text.Json.Serialization.JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDouble();
        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteRawValue(NumberText.Float(value));
    }
    private readonly object[] _values;
    private readonly string _json;
    public PinKind Kind { get; }
    public int Count => _values.Length;
    public object this[int i] => _values[i];
    public bool IsValid(int i) => (uint)i < (uint)Count;
    public int IndexOf(object value) => Array.IndexOf(_values, value);
    public override string ToString() => _json;

    private ArrayValue(PinKind kind, object[] values)
    {
        if (values.Length > MaxCount) throw new FormatException($"数组最多 {MaxCount} 项。");
        Kind = kind;
        _values = values;
        _json = JsonSerializer.Serialize(values.Select(ForJson), JsonOptions);
        if (_json.Length > MaxLength) throw new FormatException($"数组序列化后超过 {MaxLength} 个字符。");
    }

    private static object ForJson(object value) => value switch
    {
        Point p => new[] { p.X, p.Y },
        Rectangle r => new[] { r.X, r.Y, r.Width, r.Height },
        Color c => RuntimeContext.FormatValue(c),
        _ => value
    };

    // JsonDocument validates the JSON grammar up front but decodes escaped
    // strings on demand. Check possible UTF-16 surrogate escapes while the
    // editor can still report a field error, not on a later indexed read.
    internal static JsonDocument ParseJson(string text)
    {
        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            if (text.Contains("\\uD", StringComparison.OrdinalIgnoreCase))
                CheckStrings(doc.RootElement);
            return doc;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            doc?.Dispose();
            throw new FormatException("数组中的 Unicode 字符或转义不完整，请检查文本。", error);
        }

        static void CheckStrings(JsonElement item)
        {
            switch (item.ValueKind)
            {
                case JsonValueKind.String:
                    _ = item.GetString();
                    break;
                case JsonValueKind.Array:
                    foreach (var child in item.EnumerateArray()) CheckStrings(child);
                    break;
                case JsonValueKind.Object:
                    foreach (var field in item.EnumerateObject())
                    {
                        _ = field.Name;
                        CheckStrings(field.Value);
                    }
                    break;
            }
        }
    }

    internal static PinKind Guess(string literal)
    {
        if (literal.Length > MaxLength) return PinKind.Array;
        try
        {
            using var doc = ParseJson(literal);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return PinKind.Array;
            PinKind result = PinKind.Array;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var current = item.ValueKind switch
                {
                    JsonValueKind.True or JsonValueKind.False => PinKind.BooleanArray,
                    JsonValueKind.String => PinKind.StringArray,
                    JsonValueKind.Number when item.TryGetInt32(out _) => PinKind.IntegerArray,
                    JsonValueKind.Number => PinKind.FloatArray,
                    JsonValueKind.Array when item.GetArrayLength() == 2 &&
                        item[0].ValueKind == JsonValueKind.Number && item[0].TryGetInt32(out _) &&
                        item[1].ValueKind == JsonValueKind.Number && item[1].TryGetInt32(out _) => PinKind.PointArray,
                    _ => PinKind.Array
                };
                if (current == PinKind.Array) return PinKind.Array;
                if (result is PinKind.FloatArray or PinKind.IntegerArray &&
                    current is PinKind.FloatArray or PinKind.IntegerArray && result != current)
                    result = PinKind.FloatArray;
                else if (result == PinKind.Array || result == current) result = current;
                else return PinKind.Array;
            }
            return result;
        }
        catch (Exception error) when (error is JsonException or FormatException) { return PinKind.Array; }
    }

    internal static ArrayValue Parse(PinKind kind, string text)
    {
        if (text.Length > MaxLength) throw new FormatException($"数组文本超过 {MaxLength} 个字符。");
        try
        {
            using var doc = ParseJson(text);
            return Require(kind, doc.RootElement);
        }
        catch (JsonException) { throw new FormatException($"数组格式错误，例如 {ArrayKinds.Sample(kind)}。"); }
    }

    internal static ArrayValue Require(PinKind kind, object input)
    {
        if (!ArrayKinds.IsTyped(kind)) throw new FormatException("需要选择数组元素类型。");
        if (input is ArrayValue array && array.Kind == kind) return array;
        if (input is Point[] points && kind == PinKind.PointArray)
        {
            if (points.Length > MaxCount) throw new FormatException($"坐标集超过 {MaxCount} 项。");
            return new(kind, points.Cast<object>().ToArray());
        }
        if (input is not JsonElement { ValueKind: JsonValueKind.Array } json)
            throw new FormatException($"需要{VariableBinding.TypeLabel(kind)}，例如 {ArrayKinds.Sample(kind)}。");
        int length = json.GetArrayLength();
        if (length > MaxCount) throw new FormatException($"数组最多 {MaxCount} 项。");
        var result = new object[length];
        int i = 0;
        foreach (var item in json.EnumerateArray())
        {
            result[i] = FromJson(kind, item, i);
            i++;
        }
        return new(kind, result);
    }

    private static object FromJson(PinKind kind, JsonElement item, int index)
    {
        switch (kind)
        {
            case PinKind.StringArray when item.ValueKind == JsonValueKind.String:
                return item.GetString()!;
            case PinKind.IntegerArray when item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int n):
                return n;
            case PinKind.FloatArray when item.ValueKind == JsonValueKind.Number &&
                                         item.TryGetDouble(out double d) && double.IsFinite(d):
                return d;
            case PinKind.BooleanArray when item.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return item.GetBoolean();
            case PinKind.PointArray when item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 2 &&
                                         item[0].ValueKind == JsonValueKind.Number && item[0].TryGetInt32(out int x) &&
                                         item[1].ValueKind == JsonValueKind.Number && item[1].TryGetInt32(out int y):
                return new Point(x, y);
            case PinKind.RectArray when item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 4 &&
                                         item.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _)):
                return ReadLiteral(kind, string.Join(",", item.EnumerateArray().Select(v => v.GetRawText())), index);
            case PinKind.ImageArray or PinKind.WindowArray or PinKind.DateTimeArray or PinKind.ColorArray
                when item.ValueKind == JsonValueKind.String:
                return ReadLiteral(kind, item.GetString()!, index);
            default:
                throw BadItem(kind, index);
        }
    }

    internal static string RowText(object value) => value switch
    {
        Point p => FormattableString.Invariant($"{p.X}, {p.Y}"),
        int n => n.ToString(CultureInfo.InvariantCulture),
        _ => RuntimeContext.FormatValue(value)
    };

    internal static object ReadLiteral(PinKind kind, string text, int index)
    {
        try
        {
            var raw = RuntimeVariables.Parse(new("元素", Type: ArrayKinds.Element(kind), Literal: text));
            return CoerceItem(kind, raw);
        }
        catch (FormatException) { throw BadItem(kind, index); }
    }

    private static FormatException BadItem(PinKind kind, int index) =>
        new($"索引 {index} 不是有效的{VariableBinding.TypeLabel(ArrayKinds.Element(kind))}。示例：{ArrayKinds.Sample(kind)}");

    internal static object CoerceItem(PinKind kind, object raw) => (kind, raw) switch
    {
        (PinKind.IntegerArray, long n) when n >= int.MinValue && n <= int.MaxValue => (int)n,
        (PinKind.FloatArray, double d) when double.IsFinite(d) => d,
        (PinKind.IntegerArray, int) or (PinKind.PointArray, Point)
            or (PinKind.RectArray, Rectangle) or (PinKind.DateTimeArray, DateTimeOffset)
            or (PinKind.ImageArray or PinKind.WindowArray, string)
            or (PinKind.BooleanArray, bool) or (PinKind.ColorArray, Color) => raw,
        (PinKind.StringArray, _) => RuntimeContext.FormatValue(raw),
        _ => throw new FormatException($"无效的{VariableBinding.TypeLabel(kind)}元素。")
    };

    internal static ArrayValue FromRows(PinKind kind, IEnumerable<string> rows)
    {
        var items = new List<object>();
        long length = 0;
        foreach (var value in rows)
        {
            if (items.Count >= MaxCount) throw new FormatException($"数组最多 {MaxCount} 项。");
            if ((length += value.Length) > MaxLength) throw new FormatException($"数组文本超过 {MaxLength} 个字符。");
            items.Add(ReadLiteral(kind, value, items.Count));
        }
        return new(kind, items.ToArray());
    }

    internal static ArrayValue Create(PinKind kind, IEnumerable<object> values) =>
        new(kind, values.Select(v => CoerceItem(kind, v)).ToArray());

    internal ArrayValue Edit(Action<List<object>> change)
    {
        var copy = new List<object>(_values);
        change(copy);
        return new(Kind, copy.ToArray());
    }

    internal ArrayValue Append(ArrayValue suffix)
    {
        if (suffix.Kind != Kind) throw new FormatException("合并的数组必须是同一类型。");
        if (Count + suffix.Count > MaxCount) throw new FormatException($"合并后超过 {MaxCount} 项。");
        return new(Kind, [.. _values, .. suffix._values]);
    }

    internal ArrayValue Slice(int first, int count) =>
        first >= Count ? new(Kind, []) : new(Kind, _values.AsSpan(first, Math.Min(count, Count - first)).ToArray());

    internal bool SameItems(ArrayValue other) => Kind == other.Kind && _values.SequenceEqual(other._values);
    internal ArrayValue DistinctItems() => new(Kind, _values.Distinct().ToArray());

    internal ArrayValue Shuffled(Random random)
    {
        var copy = _values.ToArray();
        random.Shuffle(copy);
        return new(Kind, copy);
    }

    internal ArrayValue Sorted(bool descending)
    {
        var order = Comparer<object>.Create(CompareItems);
        return new(Kind, (descending ? _values.OrderDescending(order) : _values.Order(order)).ToArray());
    }

    private static int CompareItems(object? left, object? right) => (left, right) switch
    {
        (string a, string b) => string.CompareOrdinal(a, b),
        (Point a, Point b) => (a.X, a.Y).CompareTo((b.X, b.Y)),
        (Rectangle a, Rectangle b) => (a.X, a.Y, a.Width, a.Height).CompareTo((b.X, b.Y, b.Width, b.Height)),
        (Color a, Color b) => (a.R, a.G, a.B).CompareTo((b.R, b.G, b.B)),
        _ => Comparer<object>.Default.Compare(left, right),
    };
}
