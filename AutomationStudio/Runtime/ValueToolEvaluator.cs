using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

internal static class ValueToolEvaluator
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private const int Limit = TextPattern.MaxResult;
    private const int MaxItems = ArrayValue.MaxCount;
    private static readonly JsonSerializerOptions ArrayJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };
    private static string Literal(GraphRuntimeNode node, ValueInput input) =>
        node.ValueInputs?.GetValueOrDefault(input.Name) ?? input.Initial;

    // Static validation checks only unconnected inputs; it never evaluates a
    // producer (which could generate a random value or depend on the desktop).
    internal static string? Validate(GraphExecutionPlan plan, GraphRuntimeNode node, ValueTool spec)
    {
        try
        {
            if (node.NodeKind == NodeKind.FormatText)
            {
                var pattern = node.Pattern ?? TextPattern.Parse(node.Text ?? "");
                if (pattern.Error is not null) return pattern.Error;
                pattern.Render((name, format) =>
                {
                    string key = TextPattern.Pin(name);
                    var edge = plan.Index.GetInputConnection(node.Id, key);
                    if (edge is null) return TextFormatter.Format(name, node.ValueInputs?.GetValueOrDefault(key) ?? "", format);
                    if (format.Length != 0 && edge.SourcePinKind != PinKind.String)
                    {
                        bool valid = format switch
                        {
                            "X" or "Y" => edge.SourcePinKind == PinKind.Vector2D,
                            _ when TextPattern.IsDateFormat(format) => edge.SourcePinKind == PinKind.DateTime,
                            _ when format.Contains('|') => edge.SourcePinKind == PinKind.Boolean,
                            _ when format[0] == 'D' => edge.SourcePinKind == PinKind.Integer,
                            _ => edge.SourcePinKind is PinKind.Integer or PinKind.Float,
                        };
                        if (!valid) throw new FormatException($"参数「{name}」的输入类型与格式 {format} 不匹配。");
                    }
                    return "";
                });
                return null;
            }
            foreach (var input in spec.Arguments)
            {
                if (plan.Index.HasInputConnection(node.Id, input.Name)) continue;
                var raw = Literal(node, input);
                if (input.Number is { } number)
                {
                    if (number.Integer && !int.TryParse(raw, NumberStyles.Integer, Culture, out _))
                        return $"「{input.Label}」请输入整数。";
                    if (!double.TryParse(raw, NumberStyles.Float, Culture, out double value))
                        return $"「{input.Label}」请输入有效数值。";
                    if (number.Check(value) is { } problem) return problem;
                }
                else if (input.Kind != PinKind.String) _ = Parse(input, raw);
                else if (raw.Length > Limit) return $"「{input.Label}」超过 {Limit} 个字符。";
                else if (raw.Length == 0 &&
                    (node.NodeKind == NodeKind.TextReplace && input.Name == "search" ||
                     node.NodeKind == NodeKind.TextSplit && input.Name == "separator" ||
                     node.NodeKind == NodeKind.TextBetween && input.Name is "left" or "right"))
                    return $"「{input.Label}」不能为空。";
            }
        }
        catch (FormatException ex) { return ex.Message; }
        return null;
    }

    private static object Parse(ValueInput input, string raw) =>
        RuntimeVariables.Parse(new(input.Label, VariableScope.Local, input.Kind, raw));

    internal static bool Evaluate(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, ValueTool spec)
    {
        try
        {
            object? value = Compute(plan, node, context, spec);
            if (value is string text) CheckLength(text.Length);
            if (value is not null) context.Set(node.Id, "value", value);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or JsonException)
        {
            throw new PureNodeEvaluationException($"「{node.Title}」{(ex is OverflowException ? "结果超出整数范围。" : ex.Message)}");
        }
    }

    private static object? Compute(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, ValueTool spec)
    {
        ValueInput Field(string key) => spec.Arguments.First(f => f.Name == key);
        object Read(string key)
        {
            if (context.TryResolveInputRaw(plan, node, key, out var raw, out var linked)) return raw;
            var field = Field(key);
            if (linked) throw new FormatException($"「{field.Label}」已连接，但上游没有输出。");
            string literal = Literal(node, field);
            return ArrayKinds.IsTyped(field.Kind) ? context.ArrayLiteral(field.Kind, literal) : Parse(field, literal);
        }
        T Need<T>(string key) => Read(key) is T data ? data : throw new FormatException($"「{Field(key).Label}」类型无效。");
        string Text(string key = "text", bool required = false)
        {
            var text = RuntimeContext.FormatValue(Read(key));
            CheckLength(text.Length);
            if (required && text.Length == 0) throw new FormatException($"「{Field(key).Label}」不能为空。");
            return text;
        }
        int Int(string key)
        {
            int value = Read(key) switch
            {
                int i => i,
                long i => checked((int)i),
                _ => throw new FormatException($"「{Field(key).Label}」需要整数。")
            };
            if (Field(key).Number?.Check(value) is { } issue) throw new FormatException(issue);
            return value;
        }
        StringComparison Comparison() => Need<bool>("ignore_case") ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        void Set(string key, object value) => context.Set(node.Id, key, value);

        if (ArrayToolCatalog.Supports(node.NodeKind))
        {
            var type = node.ArrayKind ?? PinKind.StringArray;
            if (node.NodeKind == NodeKind.MakeArray)
                return ArrayValue.Create(type, spec.Arguments.Select(arg => Read(arg.Name)));
            var data = ArrayValue.Require(type, Read("items"));
            object Item() => ArrayValue.CoerceItem(type, Read("item"));
            switch (node.NodeKind)
            {
                case NodeKind.ArrayLiteral: return data;
                case NodeKind.ArrayFind: return data.IndexOf(Item());
                case NodeKind.ArrayContains: return data.IndexOf(Item()) >= 0;
                case NodeKind.ArraySlice: return data.Slice(Int("start"), Int("count"));
                case NodeKind.ArrayReverse: return data.Edit(list => list.Reverse());
                case NodeKind.ArrayClear: return ArrayValue.Create(type, []);
                case NodeKind.ArrayAppend: return data.Append(ArrayValue.Require(type, Read("other")));
                case NodeKind.ArrayAdd:
                    Set("index", data.Count);
                    return data.Edit(list => list.Add(Item()));
                case NodeKind.ArrayRandom:
                case NodeKind.ArrayGet:
                case NodeKind.ArrayInsert:
                case NodeKind.ArraySet:
                case NodeKind.ArrayRemoveAt:
                    bool random = node.NodeKind == NodeKind.ArrayRandom;
                    int index = random ? data.Count == 0 ? -1 : Random.Shared.Next(data.Count) : Int("index");
                    if (random) Set("index", index);
                    bool valid = data.IsValid(index) || node.NodeKind == NodeKind.ArrayInsert && index == data.Count;
                    Set("valid", valid);
                    if (node.NodeKind is NodeKind.ArrayRandom or NodeKind.ArrayGet)
                        return valid ? data[index] : null;
                    if (!valid) return data;
                    return data.Edit(list =>
                    {
                        if (node.NodeKind == NodeKind.ArrayRemoveAt) list.RemoveAt(index);
                        else if (node.NodeKind == NodeKind.ArraySet) list[index] = Item();
                        else list.Insert(index, Item());
                    });
            }
        }

        switch (node.NodeKind)
        {
            case NodeKind.FormatText: return TextFormatter.Evaluate(plan, node, context);
            case NodeKind.TextLiteral: return Text();
            case NodeKind.SelectText: return Text(Need<bool>("condition") ? "a" : "b");
            case NodeKind.TextIsEmpty: return Text().Length == 0;
            case NodeKind.TextContains: return Text().Contains(Text("search"), Comparison());
            case NodeKind.TextStartsWith: return Text().StartsWith(Text("search"), Comparison());
            case NodeKind.TextEndsWith: return Text().EndsWith(Text("search"), Comparison());
            case NodeKind.TextFind:
                {
                    var text = Text();
                    int index = text.IndexOf(Text("search"), Comparison());
                    return index < 0 ? -1 : new StringInfo(text[..index]).LengthInTextElements;
                }
            case NodeKind.TextReplace: return Replace(Text(), Text("search", true), Text("replacement"), Comparison());
            case NodeKind.TextTrim: return Text().Trim();
            case NodeKind.TextUpper: return Text().ToUpperInvariant();
            case NodeKind.TextLower: return Text().ToLowerInvariant();
            case NodeKind.TextLength: return new StringInfo(Text()).LengthInTextElements;
            case NodeKind.TextLeft:
            case NodeKind.TextRight:
            case NodeKind.TextMid:
                {
                    var text = new StringInfo(Text());
                    int size = text.LengthInTextElements;
                    int count = Math.Min(Int("count"), size);
                    int start = node.NodeKind switch
                    {
                        NodeKind.TextMid => Int("start"),
                        NodeKind.TextRight => size - count,
                        _ => 0,
                    };
                    return start >= size || count == 0 ? "" : text.SubstringByTextElements(start, Math.Min(count, size - start));
                }
            case NodeKind.TextBetween:
                {
                    string text = Text(), left = Text("left", true), right = Text("right", true);
                    int start = text.IndexOf(left, StringComparison.Ordinal);
                    int end = start < 0 ? -1 : text.IndexOf(right, start + left.Length, StringComparison.Ordinal);
                    Set("found", end >= 0);
                    return end < 0 ? "" : text[(start + left.Length)..end];
                }
            case NodeKind.TextSplit:
                {
                    var items = Text().Split(Text("separator", true), MaxItems + 1, StringSplitOptions.None);
                    if (items.Length > MaxItems) throw new FormatException($"拆分结果超过 {MaxItems} 项。");
                    return JsonSerializer.SerializeToElement(items, ArrayJson);
                }
            case NodeKind.TextJoin:
            case NodeKind.ArrayLastIndex:
            case NodeKind.ArrayIsEmpty:
            case NodeKind.ArrayLength:
            case NodeKind.ArrayIsValid:
            case NodeKind.ArrayGetText:
            case NodeKind.ArrayRandomText:
            case NodeKind.ArrayRandomPoint:
            case NodeKind.ArrayGetPoint:
                {
                    object data = Read("items");
                    int length = data switch
                    {
                        ArrayValue typed => typed.Count,
                        Point[] positions => positions.Length,
                        JsonElement { ValueKind: JsonValueKind.Array } json => json.GetArrayLength(),
                        _ => throw new FormatException("需要数组或找图坐标集。")
                    };
                    if (node.NodeKind == NodeKind.ArrayLength) return length;
                    if (node.NodeKind == NodeKind.ArrayLastIndex) return length - 1;
                    if (node.NodeKind == NodeKind.ArrayIsEmpty) return length == 0;
                    object At(int index) => data switch
                    {
                        ArrayValue typed => typed[index],
                        Point[] points => points[index],
                        _ => ((JsonElement)data)[index]
                    };
                    if (node.NodeKind == NodeKind.TextJoin)
                    {
                        var separator = Text("separator");
                        var result = new StringBuilder();
                        for (int i = 0; i < length; i++)
                        {
                            if (i != 0) Append(result, separator);
                            Append(result, RuntimeContext.FormatValue(At(i)));
                        }
                        return result.ToString();
                    }
                    bool random = node.NodeKind is NodeKind.ArrayRandomText or NodeKind.ArrayRandomPoint;
                    int index = random ? length == 0 ? -1 : Random.Shared.Next(length) : Int("index");
                    if (random) Set("index", index);
                    bool valid = index >= 0 && index < length;
                    if (node.NodeKind == NodeKind.ArrayIsValid) return valid;
                    if (node.NodeKind is NodeKind.ArrayGetText or NodeKind.ArrayRandomText)
                    {
                        Set("valid", valid);
                        return valid ? RuntimeContext.FormatValue(At(index)) : "";
                    }
                    Point? point = valid ? PointAt(At(index)) : null;
                    Set("valid", point.HasValue);
                    return point;
                }
            case NodeKind.TextIsNumeric:
            case NodeKind.TextToFloat:
                {
                    bool valid = double.TryParse(Text(), NumberStyles.Float, Culture, out double parsed) && double.IsFinite(parsed);
                    if (node.NodeKind == NodeKind.TextIsNumeric) return valid;
                    Set("valid", valid);
                    return valid ? parsed : 0d;
                }
            case NodeKind.TextToInt:
                {
                    bool valid = int.TryParse(Text(), NumberStyles.Integer, Culture, out int parsed);
                    Set("valid", valid);
                    return valid ? parsed : 0;
                }
            case NodeKind.BreakPoint:
                {
                    Point point = Need<Point>("point");
                    Set("x", point.X); Set("y", point.Y);
                    return null;
                }
            case NodeKind.OffsetPoint:
                {
                    Point point = Need<Point>("point");
                    return new Point(checked(point.X + Int("dx")), checked(point.Y + Int("dy")));
                }
            case NodeKind.PointDistance:
                {
                    Point a = Need<Point>("a"), b = Need<Point>("b");
                    return double.Hypot((double)a.X - b.X, (double)a.Y - b.Y);
                }
            case NodeKind.PointInRect:
                {
                    Point p = Need<Point>("point");
                    Rectangle r = Need<Rectangle>("rect");
                    return p.X >= r.X && p.Y >= r.Y && p.X < (long)r.X + r.Width && p.Y < (long)r.Y + r.Height;
                }
            case NodeKind.MakeColor: return Color.FromArgb(Int("r"), Int("g"), Int("b"));
            case NodeKind.BreakColor:
                {
                    Color color = Need<Color>("color");
                    Set("r", (int)color.R); Set("g", (int)color.G); Set("b", (int)color.B);
                    return null;
                }
            case NodeKind.FileName:
                return Need<bool>("extension") ? Path.GetFileName(Text("path")) : Path.GetFileNameWithoutExtension(Text("path"));
            case NodeKind.PathExtension:
                {
                    string ext = Path.GetExtension(Text("path"));
                    return Need<bool>("dot") ? ext : ext.TrimStart('.');
                }
            case NodeKind.DirectoryName: return Path.GetDirectoryName(Text("path")) ?? "";
            case NodeKind.CombinePath:
                {
                    string file = Text("file");
                    if (Path.IsPathRooted(file)) throw new FormatException("第二个输入应为相对路径。");
                    return Path.Combine(Text("folder"), file);
                }
            case NodeKind.DurationText:
                {
                    double duration = Read("duration") switch
                    {
                        int i => i,
                        long l => l,
                        double d when double.IsFinite(d) => d,
                        float f when float.IsFinite(f) => f,
                        _ => throw new FormatException("时长需要有效数值。")
                    };
                    double milliseconds = Need<bool>("milliseconds") ? duration : duration * 1000;
                    if (!double.IsFinite(milliseconds) || Math.Abs(milliseconds) > 9_007_199_254_740_991d)
                        throw new FormatException("时长过大，超出毫秒精度范围。");
                    long total = (long)Math.Round(Math.Abs(milliseconds), MidpointRounding.AwayFromZero);
                    string sign = milliseconds < 0 && total != 0 ? "-" : "";
                    return FormattableString.Invariant($"{sign}{total / 60000:D2}:{total / 1000 % 60:D2}.{total % 1000:D3}");
                }
            case NodeKind.Now: return DateTimeOffset.Now;
            default: throw new FormatException("未注册的数据运算。");
        }
    }

    private static Point? PointAt(object item)
    {
        if (item is Point p) return p;
        if (item is JsonElement { ValueKind: JsonValueKind.Array } pair && pair.GetArrayLength() == 2 &&
            pair[0].ValueKind == JsonValueKind.Number && pair[0].TryGetInt32(out int x) &&
            pair[1].ValueKind == JsonValueKind.Number && pair[1].TryGetInt32(out int y))
            return new Point(x, y);
        return null;
    }

    private static string Replace(string text, string match, string replacement, StringComparison comparison)
    {
        var result = new StringBuilder();
        int start = 0;
        while (true)
        {
            int index = text.IndexOf(match, start, comparison);
            if (index < 0) break;
            result.Append(text, start, index - start);
            Append(result, replacement);
            start = index + match.Length;
        }
        CheckLength(result.Length + text.Length - start);
        return result.Append(text, start, text.Length - start).ToString();
    }

    private static void CheckLength(int length)
    {
        if (length > Limit) throw new FormatException($"文本超过 {Limit} 个字符。");
    }

    private static void Append(StringBuilder result, string value)
    {
        CheckLength(result.Length + value.Length);
        result.Append(value);
    }
}
