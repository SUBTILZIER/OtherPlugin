using System.Drawing;
using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

/// <summary>Consumes raw pin values; a value containing braces is never scanned again.</summary>
internal static class TextFormatter
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string Evaluate(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        var parsed = node.Pattern ?? TextPattern.Parse(node.Text ?? "");
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        return parsed.Render((name, format) =>
        {
            if (!arguments.TryGetValue(name, out var value))
            {
                string key = TextPattern.Pin(name);
                if (context.TryResolveInputRaw(plan, node, key, out var raw, out bool wired))
                    value = raw;
                else if (!wired)
                    value = node.ValueInputs?.GetValueOrDefault(key) ?? "";
                else if (!IsImageMiss(plan, node, context, key))
                    throw new FormatException($"参数「{name}」已连接，但上游没有输出。");
                arguments[name] = value;
            }
            return value is null ? "未命中" : Format(name, value, format);
        });
    }

    // The result pin explicitly distinguishes a failed match from a producer
    // that hasn't run. Never invent a point or feed (0,0) to an action.
    private static bool IsImageMiss(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, string key)
    {
        var edge = plan.Index.GetInputConnection(node.Id, key);
        for (int i = 0; i < plan.Nodes.Count && edge is not null; i++)
        {
            var source = plan.Index.GetNode(edge.SourceNodeId);
            if (source is null || source.Disabled) return false;
            if (source.NodeKind != NodeKind.Reroute)
                return edge.SourcePinName == "center" && source.NodeKind is (NodeKind.FindImage or NodeKind.WaitImage)
                    && context.TryGet<bool>(source.Id, "result", out bool found) && !found;
            edge = plan.Index.GetInputConnection(source.Id, "in");
        }
        return false;
    }

    internal static string Format(string name, object raw, string format)
    {
        if (format.Length == 0) return RuntimeContext.FormatValue(raw);
        if (format is "X" or "Y")
        {
            if (raw is string pointText)
                raw = RuntimeVariables.Parse(new(name, VariableScope.Local, PinKind.Vector2D, pointText));
            if (raw is Point p) return (format == "X" ? p.X : p.Y).ToString(Culture);
            throw new FormatException($"参数「{name}」需要坐标才能取 {format}。");
        }
        if (TextPattern.IsDateFormat(format))
        {
            if (raw is string dateText)
                raw = RuntimeVariables.Parse(new(name, VariableScope.Local, PinKind.DateTime, dateText));
            if (raw is DateTimeOffset time) return time.ToString(format, Culture);
            throw new FormatException($"参数「{name}」需要日期时间。");
        }
        int divider = format.IndexOf('|');
        if (divider >= 0)
        {
            if (raw is string text) raw = RuntimeVariables.Parse(new(name, VariableScope.Local, PinKind.Boolean, text));
            if (raw is bool flag) return flag ? format[..divider] : format[(divider + 1)..];
            throw new FormatException($"参数「{name}」需要布尔值才能选择文本。");
        }
        if (raw is string s)
        {
            if (long.TryParse(s, NumberStyles.Integer, Culture, out long l)) raw = l;
            else if (double.TryParse(s, NumberStyles.Float, Culture, out double d) && double.IsFinite(d)) raw = d;
        }
        if (raw is int a) return a.ToString(format, Culture);
        if (raw is long b) return b.ToString(format, Culture);
        if (format[0] == 'D') throw new FormatException($"参数「{name}」需要整数才能用 {format}。");
        if (raw is double number && double.IsFinite(number)) return FormatReal(number, format);
        if (raw is float single && float.IsFinite(single)) return FormatReal(single, format, single.ToString("R", Culture));
        throw new FormatException($"参数「{name}」需要数值才能用 {format}。");
    }

    // TextPattern accepts F/N/P and zero masks. Round once, then let the
    // original format control grouping, padding, optional digits and percent.
    // Default conversion and storage always retain the unrounded value.
    private static string FormatReal(double value, string format, string? roundTrip = null)
    {
        int dot = format.IndexOf('.');
        int digits;
        if (format[0] == '0')
            digits = dot < 0 ? 0 : format.Length - dot - 1;
        else if (format[0] is not ('F' or 'N' or 'P') ||
            !int.TryParse(format.AsSpan(1), NumberStyles.None, Culture, out digits))
            return value.ToString(format, Culture);

        if (double.IsInteger(value))
        {
            // Custom double masks drop digits past the 15th significant
            // figure. These integers already fill every supported mask.
            if (format[0] == '0' && Math.Abs(value) >= 1e15)
            {
                int required = dot < 0 ? 0 : Math.Max(0, format.LastIndexOf('0') - dot);
                format = "F" + required.ToString(Culture);
            }
            return value.ToString(format, Culture);
        }

        // P shifts the decimal point twice. Never multiply the double by
        // 100 or use a fixed epsilon: both can move a neighbour over a tie.
        int places = digits + (format[0] == 'P' ? 2 : 0);
        decimal rounded = DecimalRounding.ToPlaces(value, places, roundTrip);
        return rounded == 0 && value < 0
            ? (-0d).ToString(format, Culture)
            : rounded.ToString(format, Culture);
    }
}
