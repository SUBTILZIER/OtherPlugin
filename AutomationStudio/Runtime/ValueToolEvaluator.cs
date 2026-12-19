using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

internal static partial class ValueToolEvaluator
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
                     node.NodeKind is NodeKind.TextSplit or NodeKind.TextSplitPair && input.Name == "separator" ||
                     node.NodeKind == NodeKind.TextBetween && input.Name is "left" or "right"))
                    return $"「{input.Label}」不能为空。";
                if (input.Name == "pad" && new StringInfo(raw).LengthInTextElements != 1)
                    return "填充字符应恰好为一个可见字符。";
            }
            if (node.NodeKind == NodeKind.MakeDate &&
                !spec.Arguments.Any(a => plan.Index.HasInputConnection(node.Id, a.Name)))
                _ = ComposeDate(name => int.Parse(Literal(node, spec.Arguments.First(a => a.Name == name)), Culture));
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
            object? value = new Evaluation(plan, node, context, spec).Compute();
            if (value is string text) CheckLength(text.Length);
            if (value is not null) context.Set(node.Id, "value", value);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or JsonException)
        {
            throw new PureNodeEvaluationException($"「{node.Title}」{(ex is OverflowException ? "结果超出整数范围。" : ex.Message)}");
        }
    }

    // Each evaluation owns one typed, lazy reader. No method here has access
    // to an action executor; output values belong to this consuming step.
    private sealed partial class Evaluation
    {
        private readonly GraphExecutionPlan plan;
        private readonly GraphRuntimeNode node;
        private readonly RuntimeContext context;
        private readonly ValueTool spec;

        internal Evaluation(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, ValueTool spec) =>
            (this.plan, this.node, this.context, this.spec) = (plan, node, context, spec);

        private ValueInput Field(string key) => spec.Arguments.First(f => f.Name == key);
        private object Read(string key)
        {
            if (context.TryResolveInputRaw(plan, node, key, out var raw, out var linked)) return raw;
            var field = Field(key);
            if (linked) throw new FormatException($"「{field.Label}」已连接，但上游没有输出。");
            string literal = Literal(node, field);
            return ArrayKinds.IsTyped(field.Kind) ? context.ArrayLiteral(field.Kind, literal) : Parse(field, literal);
        }
        private T Need<T>(string key) => Read(key) is T data ? data : throw new FormatException($"「{Field(key).Label}」类型无效。");
        private string Text(string key = "text", bool required = false)
        {
            var text = RuntimeContext.FormatValue(Read(key));
            CheckLength(text.Length);
            if (required && text.Length == 0) throw new FormatException($"「{Field(key).Label}」不能为空。");
            return text;
        }
        private int Int(string key)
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
        private double Real(string key) => Real(key, Read(key));

        private double Real(string key, object data)
        {
            double value = data switch
            {
                double d => d,
                float f => f,
                int i => i,
                long l when l is >= int.MinValue and <= int.MaxValue => l,
                _ => throw new FormatException($"「{Field(key).Label}」需要浮点数。")
            };
            if (Field(key).Number?.Check(value) is { } issue) throw new FormatException(issue);
            return value;
        }
        private StringComparison Comparison() => Need<bool>("ignore_case") ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        private void Set(string key, object value) => context.Set(node.Id, key, value);

        internal object? Compute()
        {
            if (ArrayToolCatalog.Supports(node.NodeKind)) return EditArray();
            if (BlueprintOperator.Find(node.NodeKind) is { } op)
            {
                object a = op.Type == PinKind.String ? Text("a") : Need<bool>("a");
                object b = op.Type == PinKind.String ? Text("b") : Need<bool>("b");
                bool result = op.Test(a is string s
                    ? string.Compare(s, (string)b, op.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                    : ((bool)a).CompareTo((bool)b));
                context.Observation?.Compared(node, op, a, b, result);
                return result;
            }

            switch (node.NodeKind)
            {
                case NodeKind.BooleanLiteral: return Need<bool>("input");
                case NodeKind.BooleanXor: return Need<bool>("a") ^ Need<bool>("b");
                // As with the existing AND/OR nodes, a missing wired input is an
                // error even when A alone would determine the result. Select is lazy.
                case NodeKind.BooleanNand: return !(Need<bool>("a") & Need<bool>("b"));
                case NodeKind.BooleanNor: return !(Need<bool>("a") | Need<bool>("b"));
                case NodeKind.RandomBoolean: return context.Samples.Boolean(node.Id);
                case NodeKind.PiConstant: return Math.PI;
                case NodeKind.TauConstant: return Math.Tau;
                case NodeKind.BooleanToInteger: return Need<bool>("input") ? 1 : 0;
                case NodeKind.BooleanToText: return Need<bool>("input").ToString();
                case NodeKind.IntegerToText: return Int("input").ToString(Culture);
                case NodeKind.FloatToText:
                    {
                        object raw = Read("input");
                        double v = Real("input", raw);
                        int digits = Int("precision");
                        if (digits < 0) return raw is float f ? NumberText.Float(f) : NumberText.Float(v);
                        return TextFormatter.Format("浮点", raw, "F" + digits.ToString(Culture));
                    }
                case NodeKind.PointToText: return RuntimeContext.FormatValue(Need<Point>("point"));
                case NodeKind.ColorToText: return RuntimeContext.FormatValue(Need<Color>("color"));
                case NodeKind.TextToBoolean:
                    {
                        var s = Text().Trim();
                        bool ok = bool.TryParse(s, out bool result);
                        if (s is "1" or "0" or "真" or "假") { result = s is "1" or "真"; ok = true; }
                        Set("valid", ok);
                        return result;
                    }
                case NodeKind.TextToPoint:
                case NodeKind.TextToColor:
                    {
                        string raw = Text().Trim();
                        var kind = spec.Outputs[0].Kind;
                        if (kind == PinKind.Color && raw.Length == 6) raw = "#" + raw;
                        try
                        {
                            var result = RuntimeVariables.Parse(new("文本", Type: kind, Literal: raw));
                            Set("valid", true);
                            return result;
                        }
                        catch (FormatException) { Set("valid", false); return null; }
                    }
                case NodeKind.SelectBoolean:
                case NodeKind.SelectPoint:
                case NodeKind.SelectColor:
                case NodeKind.SelectRect:
                case NodeKind.SelectImage:
                case NodeKind.SelectWindowValue:
                case NodeKind.SelectDate:
                    return Read(Need<bool>("condition") ? "a" : "b");
                case NodeKind.IntegerArraySum:
                case NodeKind.FloatArraySum:
                case NodeKind.IntegerArrayAverage:
                case NodeKind.FloatArrayAverage:
                case NodeKind.IntegerArrayMin:
                case NodeKind.FloatArrayMin:
                case NodeKind.IntegerArrayMax:
                case NodeKind.FloatArrayMax:
                    return Aggregate(node.NodeKind, ArrayValue.Require(Field("items").Kind, Read("items")), Set);
                case NodeKind.PointAdd or NodeKind.PointDot or NodeKind.PointCross or
                     NodeKind.PointDistanceSquared or NodeKind.PointScale or NodeKind.PointRotate or
                     NodeKind.RectIntersects or NodeKind.PointEqual or NodeKind.PointNearlyEqual or
                     NodeKind.PointSubtract or NodeKind.PointLerp or NodeKind.PointAngle or
                     NodeKind.MakeRect or NodeKind.BreakRect or NodeKind.RectCenter or
                     NodeKind.ColorEqual or NodeKind.ColorNearlyEqual or NodeKind.ColorDistance or
                     NodeKind.ColorLerp or NodeKind.BreakPoint or NodeKind.OffsetPoint or
                     NodeKind.PointDistance or NodeKind.PointInRect or NodeKind.MakeColor or
                     NodeKind.BreakColor:
                    return Geometry();
                case NodeKind.DurationText or NodeKind.Now or NodeKind.UtcNow or
                     NodeKind.TextToDate or NodeKind.MakeDate or NodeKind.BreakDate or
                     NodeKind.DateAddSeconds or NodeKind.DateDiffSeconds:
                    return Time();
                case NodeKind.TextJoin or NodeKind.ArrayLastIndex or NodeKind.ArrayIsEmpty or
                     NodeKind.ArrayLength or NodeKind.ArrayIsValid or NodeKind.ArrayGetText or
                     NodeKind.ArrayRandomText or NodeKind.ArrayRandomPoint or NodeKind.ArrayGetPoint:
                    return ReadArray();
                default: return TextOperation();
            }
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

    private static int Interpolate(int a, int b, double alpha) =>
        checked((int)Math.Round(a + ((double)b - a) * alpha, MidpointRounding.AwayFromZero));

    private static void CheckLength(long length)
    {
        if (length > Limit) throw new FormatException($"文本超过 {Limit} 个字符。");
    }

    private static void Append(StringBuilder result, string value)
    {
        CheckLength(result.Length + value.Length);
        result.Append(value);
    }
}
