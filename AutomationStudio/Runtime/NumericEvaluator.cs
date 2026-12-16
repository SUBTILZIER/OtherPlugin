using System.Drawing;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

/// <summary>Numeric inputs are typed. Do not parse arbitrary string outputs
/// or silently reuse a manual value when a connected producer has not run.</summary>
internal static class NumericEvaluator
{
    internal static bool Evaluate(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context,
        NumberSpec spec)
    {
        // Select is lazy: the inactive input never requests a random draw or
        // an execution result that may not exist on this branch.
        if (node.NodeKind is NodeKind.SelectInteger or NodeKind.SelectFloat)
        {
            bool takeA;
            if (!context.TryResolveBoolInput(plan, node, "condition", out takeA, out var wired))
            {
                if (wired) throw Error(node, "条件已连接，但上游没有提供布尔值。");
                double fallback = node.NumericInputs?.GetValueOrDefault("condition", 1) ?? 1;
                if (spec.Arguments[0].Check(fallback) is { } issue) throw Error(node, issue);
                takeA = fallback == 1;
            }
            double chosen = Argument(plan, node, context, spec.Arguments[takeA ? 1 : 2]);
            context.Set(node.Id, "value", spec.Output == PinKind.Integer ? (object)AsInt(node, chosen) : chosen);
            return true;
        }
        Span<double> values = stackalloc double[Math.Max(3, spec.Arguments.Length)];
        values.Clear();
        for (int i = 0; i < spec.Arguments.Length; i++)
            values[i] = Argument(plan, node, context, spec.Arguments[i]);
        var value = Compute(node, values, Random.Shared);
        context.Set(node.Id, "value", value);
        return true;
    }

    private static double Argument(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, NumberInput arg)
    {
        double literal = node.NumericInputs?.GetValueOrDefault(arg.Name, arg.Initial) ?? arg.Initial;
        double number = arg.Connectable ? Read(plan, node, context, arg.Name, literal) : literal;
        if (arg.Check(number) is { } issue) throw Error(node, issue);
        return number;
    }

    private static object Compute(GraphRuntimeNode node, ReadOnlySpan<double> values, Random random)
    {
        double a = values[0], b = values[1], c = values[2];
        if (node.NodeKind is NodeKind.RandomInteger or NodeKind.RandomFloat or NodeKind.RandomSteppedInteger && a > b ||
            node.NodeKind is NodeKind.MathClamp or NodeKind.InRange && b > c)
            throw Error(node, "最小值应小于或等于最大值。");
        if (node.NodeKind is NodeKind.MathDivide or NodeKind.MathModulo or NodeKind.MathRemainder or NodeKind.IntegerDivide && b == 0)
            throw Error(node, "除数不可为 0。");

        if (node.NodeKind is NodeKind.NormalizeRange or NodeKind.MapRangeClamped or NodeKind.MapRangeUnclamped or NodeKind.MathSmoothStep && b == c)
            throw Error(node, "输入区间的两个端点需要不同。");
        if (node.NodeKind == NodeKind.SnapToStep && b <= 0)
            throw Error(node, "步长应大于 0。");

        if (node.NodeKind == NodeKind.MathTan && Math.Abs(a % 180) == 90)
            throw Error(node, "正切在 90 度的奇数倍无定义。");
        if (node.NodeKind == NodeKind.MathLog && a <= 0)
            throw Error(node, "对数的输入应大于 0。");

        object result = node.NodeKind switch
        {
            // Use an Int64 exclusive bound to keep Int32.MaxValue reachable.
            NodeKind.RandomInteger => a == b ? (int)a : (int)random.NextInt64((long)a, (long)b + 1),
            NodeKind.RandomFloat => a == b ? a : RandomBetween(a, b, random.NextDouble()),
            NodeKind.RandomSteppedInteger => (int)((long)a + (long)c * random.NextInt64(((long)b - (long)a) / (long)c + 1)),
            NodeKind.RandomChance => random.NextDouble() * 100 < a,
            NodeKind.IntegerConstant => (int)a,
            NodeKind.FloatConstant => a,
            NodeKind.IntegerToFloat => a,
            NodeKind.IntegerAdd => AsInt(node, a + b),
            NodeKind.IntegerSubtract => AsInt(node, a - b),
            NodeKind.IntegerMultiply => AsInt(node, a * b),
            NodeKind.IntegerDivide => AsInt(node, (long)a / (long)b),
            NodeKind.MathAdd => a + b,
            NodeKind.MathSubtract => a - b,
            NodeKind.MathMultiply => a * b,
            NodeKind.MathDivide => a / b,
            NodeKind.MathModulo => (int)((long)a % (long)b),
            NodeKind.MathAbs => Math.Abs(a),
            NodeKind.MathMin => Math.Min(a, b),
            NodeKind.MathMax => Math.Max(a, b),
            NodeKind.MathClamp => Math.Clamp(a, b, c),
            NodeKind.InRange => a >= b && a <= c,
            NodeKind.MathLerp => Interpolate(a, b, c),
            NodeKind.NormalizeRange => Fraction(a, b, c),
            NodeKind.MapRangeClamped => Interpolate(values[3], values[4], Math.Clamp(Fraction(a, b, c), 0, 1)),
            NodeKind.SnapToStep => Math.Round(a / b, MidpointRounding.AwayFromZero) * b,
            NodeKind.MathTruncate => AsInt(node, Math.Truncate(a)),
            NodeKind.MathRound => AsInt(node, Math.Round(a, MidpointRounding.AwayFromZero)),
            NodeKind.MathFloor => AsInt(node, Math.Floor(a)),
            NodeKind.MathCeiling => AsInt(node, Math.Ceiling(a)),
            NodeKind.MathSquare => a * a,
            NodeKind.MathSqrt => Math.Sqrt(a),
            NodeKind.MathPower => Math.Pow(a, b),
            NodeKind.MathSafeDivide => b == 0 ? 0d : a / b,
            NodeKind.MathRemainder => a % b,
            NodeKind.MathFraction => a - Math.Truncate(a),
            NodeKind.MathSign => Math.Sign(a),
            NodeKind.MathNearlyEqual => Math.Abs(a - b) <= c,
            NodeKind.MathHypot => double.Hypot(a, b),
            NodeKind.MapRangeUnclamped => Interpolate(values[3], values[4], Fraction(a, b, c)),
            NodeKind.MathSmoothStep => Smooth(Math.Clamp(Fraction(a, b, c), 0, 1)),
            NodeKind.MathSin => Math.Sin((a % 360) * (Math.PI / 180)),
            NodeKind.MathCos => Math.Cos((a % 360) * (Math.PI / 180)),
            NodeKind.MathTan => Math.Tan((a % 180) * (Math.PI / 180)),
            NodeKind.MathAtan2 => Math.Atan2(a, b) * (180 / Math.PI),
            NodeKind.ToRadians => a * (Math.PI / 180),
            NodeKind.ToDegrees => a * (180 / Math.PI),
            NodeKind.MathExp => Math.Exp(a),
            NodeKind.MathLog => Math.Log(a),
            NodeKind.SecondsToMs => AsInt(node, Math.Round(a * 1000, MidpointRounding.AwayFromZero)),
            NodeKind.MakePoint => new Point(AsInt(node, Math.Round(a, MidpointRounding.AwayFromZero)),
                AsInt(node, Math.Round(b, MidpointRounding.AwayFromZero))),
            _ => throw Error(node, "未注册的数学运算。"),
        };
        if (result is double output && !double.IsFinite(output))
            throw Error(node, "结果超出有限数值范围。");
        return result;
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);

    private static double Fraction(double value, double from, double to)
    {
        if (value == from) return 0;
        if (value == to) return 1;
        // Wide ranges can overflow either subtraction before the division.
        double delta = value - from, width = to - from;
        return double.IsFinite(delta) && double.IsFinite(width) ? delta / width :
            (value / 2 - from / 2) / (to / 2 - from / 2);
    }

    private static double Interpolate(double lower, double upper, double fraction)
    {
        if (fraction == 0 || lower == upper) return lower;
        if (fraction == 1) return upper;
        // Subtracting extreme opposite-sign finite numbers can overflow.
        return Math.Sign(lower) != Math.Sign(upper)
            ? lower * (1 - fraction) + upper * fraction
            : lower + (upper - lower) * fraction;
    }

    internal static double RandomBetween(double lower, double upper, double sample) =>
        Math.Clamp(Interpolate(lower, upper, sample), lower, Math.BitDecrement(upper));

    private static int AsInt(GraphRuntimeNode node, double value)
    {
        if (value is < int.MinValue or > int.MaxValue || !double.IsFinite(value))
            throw Error(node, "结果超出 32 位整数范围。");
        return (int)value;
    }

    internal static double Read(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context,
        string pin, double fallback)
    {
        if (!context.TryResolveInputRaw(plan, node, pin, out var input, out bool connected))
        {
            if (connected) throw Error(node, $"引脚 {pin} 已连接，但上游没有输出。");
            return fallback;
        }
        return input switch
        {
            int i => i,
            long l => l,
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            _ => throw Error(node, $"引脚 {pin} 需要有效数值。"),
        };
    }

    internal static int ReadWhole(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context,
        string pin, int fallback, int minimum, int maximum = int.MaxValue, bool round = false)
    {
        double value = Read(plan, node, context, pin, fallback);
        string label = node.PinLabels?.GetValueOrDefault(pin) ?? pin;
        if (value < minimum || value > maximum || !double.IsFinite(value))
            throw Error(node, $"{label} 超出范围：{minimum} ～ {maximum}。");
        if (!round && value != Math.Truncate(value)) throw Error(node, $"{label} 需要整数，请先取整。");
        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static PureNodeEvaluationException Error(GraphRuntimeNode node, string message) =>
        new($"「{node.Title}」{message}");
}
