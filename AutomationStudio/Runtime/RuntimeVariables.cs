using System.Drawing;
using System.Globalization;
using System.Text.Json;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

/// <summary>Owned by one run. A function gets an empty local frame and shares
/// its caller's script scope. A parallel branch receives a private snapshot of
/// both frames: it never publishes partially ordered writes back to the parent.</summary>
internal sealed class RuntimeVariables
{
    private sealed record Slot(PinKind Kind, object Value, string? Writer = null);
    private readonly Dictionary<string, Slot> _local;
    private readonly Dictionary<string, Slot> _script;

    public RuntimeVariables() : this(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase)) { }
    private RuntimeVariables(Dictionary<string, Slot> local, Dictionary<string, Slot> script) =>
        (_local, _script) = (local, script);
    internal RuntimeVariables Child() => new(new(StringComparer.OrdinalIgnoreCase), _script);
    internal RuntimeVariables Fork() => new(new(_local, _local.Comparer), new(_script, _script.Comparer));

    private Dictionary<string, Slot> Frame(VariableBinding variable) =>
        variable.Scope == VariableScope.Local ? _local : _script;

    internal string? LastWriter(VariableBinding variable) =>
        Frame(variable).GetValueOrDefault(variable.Name)?.Writer;

    // Fork snapshots share immutable slots. Only compare the variable that
    // was actually read; a write to an unrelated variable is not a new input.
    internal bool SameValue(RuntimeVariables snapshot, VariableBinding variable, bool compareWriter = true)
    {
        var current = Frame(variable).GetValueOrDefault(variable.Name);
        var original = snapshot.Frame(variable).GetValueOrDefault(variable.Name);
        if (ReferenceEquals(current, original)) return true;
        if (current == null || original == null || current.Kind != original.Kind ||
            compareWriter && current.Writer != original.Writer) return false;
        return RuntimeValueIdentity.Same(current.Value, original.Value);
    }

    internal IReadOnlyList<string> Preview() =>
        _local.Select(p => $"局部.{p.Key} = {DebugValues.Preview(p.Value.Value)}")
            .Concat(_script.Select(p => $"脚本.{p.Key} = {DebugValues.Preview(p.Value.Value)}")).Take(12).ToArray();

    // A declaration is initialized once for its frame. Inherited script values
    // must not be reset when a function/event is called for the second time.
    internal void Initialize(IEnumerable<VariableBinding> declarations)
    {
        foreach (var variable in declarations)
        {
            ValidateName(variable);
            var frame = Frame(variable);
            if (frame.TryGetValue(variable.Name, out var existing)) CheckType(variable, existing);
            else frame.Add(variable.Name, new Slot(variable.Type, Parse(variable)));
        }
    }

    internal object Read(VariableBinding variable)
    {
        ValidateName(variable);
        if (!Frame(variable).TryGetValue(variable.Name, out var slot)) return Parse(variable);
        CheckType(variable, slot);
        return slot.Value;
    }

    internal object Write(VariableBinding variable, object? input, string? writer = null)
    {
        ValidateName(variable);
        var frame = Frame(variable);
        if (frame.TryGetValue(variable.Name, out var slot)) CheckType(variable, slot);
        object value = input is null ? Parse(variable) : Coerce(variable.Type, input);
        frame[variable.Name] = new Slot(variable.Type, value, writer);
        return value;
    }

    internal static void ValidateName(VariableBinding v)
    {
        if (string.IsNullOrWhiteSpace(v.Name) || v.Name.Length > 64 || v.Name.Any(char.IsControl))
            throw new FormatException("变量名须为 1 至 64 个可见字符。");
        if (!Enum.IsDefined(v.Scope) || !Enum.IsDefined(v.Type) || v.Type == PinKind.Execution)
            throw new FormatException("变量类型或作用域无效。");
    }

    private static void CheckType(VariableBinding variable, Slot slot)
    {
        if (slot.Kind != variable.Type)
            throw new FormatException($"变量「{variable.Name}」已声明为{VariableBinding.TypeLabel(slot.Kind)}。");
    }

    private static object Coerce(PinKind type, object input) => (type, input) switch
    {
        (PinKind.String, _) => RuntimeContext.FormatValue(input),
        // Keep the legacy boxed Int64 variable slots, but enforce the same
        // signed 32-bit domain as math nodes, parameters and integer arrays.
        (PinKind.Integer, int n) => (long)n,
        (PinKind.Integer, long n) when n is >= int.MinValue and <= int.MaxValue => n,
        (PinKind.Integer, long) => throw new FormatException("变量值超出 32 位整数范围。"),
        (PinKind.Float, double value) when double.IsFinite(value) => value,
        (PinKind.Float, int or long) => Convert.ToDouble(input, CultureInfo.InvariantCulture),
        (PinKind.Array, ArrayValue array) => array,
        _ when ArrayKinds.IsTyped(type) => ArrayValue.Require(type, input),
        (PinKind.Boolean, bool) or (PinKind.Vector2D, Point) or (PinKind.Rect, Rectangle)
            or (PinKind.Color, Color) or (PinKind.DateTime, DateTimeOffset)
            or (PinKind.Image or PinKind.Window, string) or (PinKind.Array, JsonElement { ValueKind: JsonValueKind.Array }) => input,
        (PinKind.Array, Point[] points) => points.ToArray(),
        _ => throw new FormatException($"输入不是有效的{VariableBinding.TypeLabel(type)}。"),
    };

    internal static object Parse(VariableBinding variable)
    {
        var culture = CultureInfo.InvariantCulture;
        string s = variable.Literal?.Trim() ?? "";
        if (ArrayKinds.IsTyped(variable.Type)) return ArrayValue.Parse(variable.Type, s);
        switch (variable.Type)
        {
            case PinKind.Boolean:
                if (bool.TryParse(s, out bool flag)) return flag;
                if (s is "0" or "1") return s == "1";
                break;
            case PinKind.Integer:
                if (int.TryParse(s, NumberStyles.Integer, culture, out int number)) return (long)number;
                throw new FormatException($"「{variable.Name}」应为 32 位整数（−2147483648 至 2147483647）。需要保留更长的编号时请使用文本。");
            case PinKind.Float:
                if (double.TryParse(s, NumberStyles.Float, culture, out double d) && double.IsFinite(d)) return d;
                break;
            case PinKind.Vector2D:
                if (GraphCore.PixelCoordinates.TryParse(s, out var point)) return point;
                throw new FormatException($"「{variable.Name}」{GraphCore.PixelCoordinates.Error}");
            case PinKind.Rect:
                if (s.StartsWith('(') && s.EndsWith(')')) s = s[1..^1];
                string[] items = s.Split(',', StringSplitOptions.TrimEntries);
                if (items.Length != 4) break;
                int[] fields = new int[items.Length];
                for (int i = 0; i < fields.Length; i++)
                    if (!int.TryParse(items[i], NumberStyles.Integer, culture, out fields[i])) throw Invalid();
                if (fields[2] > 0 && fields[3] > 0) return new Rectangle(fields[0], fields[1], fields[2], fields[3]);
                break;
            case PinKind.Color:
                if (s.Length == 7 && s[0] == '#' && int.TryParse(s[1..], NumberStyles.AllowHexSpecifier, culture, out int rgb))
                    return Color.FromArgb(255, rgb >> 16, (rgb >> 8) & 255, rgb & 255);
                break;
            case PinKind.DateTime:
                if (DateTimeOffset.TryParse(s, culture, DateTimeStyles.AssumeUniversal, out var date)) return date;
                break;
            case PinKind.Array:
                if (s.Length > 65536) break;
                try
                {
                    using var doc = ArrayValue.ParseJson(s);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array) return doc.RootElement.Clone();
                }
                catch (JsonException) { }
                break;
            case PinKind.Image:
            case PinKind.Window: return s;
            case PinKind.String: return variable.Literal ?? "";
        }
        throw Invalid();

        FormatException Invalid() => new($"「{variable.Name}」应为{VariableBinding.TypeLabel(variable.Type)}，例如 {VariableBinding.Default(variable.Type)}。");
    }
}
