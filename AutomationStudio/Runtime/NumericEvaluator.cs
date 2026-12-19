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
            double fallback = node.NumericInputs?.GetValueOrDefault("condition", 1) ?? 1;
            if (!plan.Index.HasInputConnection(node.Id, "condition") && spec.Arguments[0].Check(fallback) is { } issue)
                throw Error(node, issue);
            bool takeA = context.ReadBoolean(plan, node, "condition", fallback == 1);
            double chosen = Argument(plan, node, context, spec.Arguments[takeA ? 1 : 2]);
            context.Set(node.Id, "value", spec.Output == PinKind.Integer ? (object)AsInt(node, chosen) : chosen);
            return true;
        }
        Span<double> values = stackalloc double[Math.Max(3, spec.Arguments.Length)];
        values.Clear();
        for (int i = 0; i < spec.Arguments.Length; i++)
            values[i] = Argument(plan, node, context, spec.Arguments[i]);
        object value;
        if (spec.Randomized)
        {
            // Validate and read bounds, step and seed before consulting the
            // cache. A write changing these inputs must take effect at once.
            var key = new RandomSamples.Input(values[0], values[1], values[2]);
            int? seed = node.NodeKind is NodeKind.StreamInteger or NodeKind.StreamFloat or NodeKind.StreamBoolean or NodeKind.StreamChance
                ? (int)values[spec.Arguments.Length - 1] : null;
            value = context.Samples.Draw(node.Id, key, seed, rng => Draw(node, key, rng));
        }
        else value = Compute(node, values);
        if (BlueprintOperator.Find(node.NodeKind) is { } op)
            context.Observation?.Compared(node, op,
                op.Type == PinKind.Integer ? (object)(int)values[0] : values[0],
                op.Type == PinKind.Integer ? (object)(int)values[1] : values[1], (bool)value);
        context.Set(node.Id, "value", value);
        return true;
    }

    private static double Argument(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, NumberInput arg)
    {
        double literal = node.NumericInputs?.GetValueOrDefault(arg.Name, arg.Initial) ?? arg.Initial;
        if (arg.Kind == PinKind.Boolean && arg.Connectable && plan.Index.HasInputConnection(node.Id, arg.Name))
            return context.ReadBoolean(plan, node, arg.Name, false) ? 1 : 0;
        double number = arg.Connectable ? Read(plan, node, context, arg.Name, literal) : literal;
        if (arg.Check(number) is { } issue) throw Error(node, issue);
        return number;
    }

    private static object Draw(GraphRuntimeNode node, RandomSamples.Input key, Random random)
    {
        double a = key.A, b = key.B, c = key.C;
        if (node.NodeKind is NodeKind.RandomInteger or NodeKind.RandomFloat or NodeKind.RandomSteppedInteger or
            NodeKind.StreamInteger or NodeKind.StreamFloat && a > b)
            throw Error(node, "最小值应小于或等于最大值。");
        return node.NodeKind switch
        {
            // Use an Int64 exclusive bound to keep Int32.MaxValue reachable.
            NodeKind.RandomInteger or NodeKind.StreamInteger => a == b ? (int)a : (int)random.NextInt64((long)a, (long)b + 1),
            NodeKind.RandomFloat or NodeKind.StreamFloat => a == b ? a : RandomBetween(a, b, random.NextDouble()),
            NodeKind.StreamBoolean => random.Next(2) == 1,
            NodeKind.RandomSteppedInteger => (int)((long)a + (long)c * random.NextInt64(((long)b - (long)a) / (long)c + 1)),
            NodeKind.RandomChance or NodeKind.StreamChance => random.NextDouble() * 100 < a,
            _ => throw Error(node, "未注册的随机运算。")
        };
    }

    // Called with validated, proven operands only. Compilation cannot reach
    // Draw or advance any stream; deterministic operators share runtime math.
    internal static double? FixedResult(GraphRuntimeNode node, NumberSpec spec, ReadOnlySpan<double> values)
    {
        if (spec.Randomized)
        {
            double lo = values[0], hi = values[1];
            return node.NodeKind switch
            {
                NodeKind.RandomInteger or NodeKind.StreamInteger or NodeKind.RandomFloat or NodeKind.StreamFloat
                    when lo == hi => lo,
                NodeKind.RandomSteppedInteger when lo <= hi && hi - lo < values[2] => lo,
                _ => null
            };
        }
        try
        {
            return Compute(node, values) switch { int i => i, double d => d, _ => null };
        }
        catch (Exception error) when (error is PureNodeEvaluationException or ArithmeticException or ArgumentException or FormatException)
        {
            // Invalid arithmetic is never a proof of a constant (especially zero).
            return null;
        }
    }

    private static object Compute(GraphRuntimeNode node, ReadOnlySpan<double> values)
    {
        double a = values[0], b = values[1], c = values[2];
        if (BlueprintOperator.Find(node.NodeKind) is { } op)
            return op.Test(op.Type == PinKind.Integer ? ((int)a).CompareTo((int)b) : a.CompareTo(b));
        if (node.NodeKind is NodeKind.MathClamp or NodeKind.IntegerClamp or NodeKind.IntegerWrap or NodeKind.InRange or NodeKind.FloatNotInRange or NodeKind.IntegerInRange or NodeKind.IntegerNotInRange && b > c)
            throw Error(node, "最小值应小于或等于最大值。");
        if (node.NodeKind is NodeKind.MathDivide or NodeKind.MathModulo or NodeKind.MathRemainder or NodeKind.IntegerDivide or NodeKind.IntegerMultiple && b == 0)
            throw Error(node, "除数不可为 0。");

        if (node.NodeKind is NodeKind.NormalizeRange or NodeKind.MapRangeClamped or NodeKind.MapRangeUnclamped or NodeKind.MathSmoothStep && b == c)
            throw Error(node, "输入区间的两个端点需要不同。");
        if (node.NodeKind == NodeKind.SnapToStep && b <= 0)
            throw Error(node, "步长应大于 0。");

        if (node.NodeKind == NodeKind.MathTan && Math.Abs(a % 180) == 90)
            throw Error(node, "正切在 90 度的奇数倍无定义。");
        if (node.NodeKind is NodeKind.MathLog or NodeKind.FloatLogBase && a <= 0)
            throw Error(node, "对数的输入应大于 0。");
        if (node.NodeKind == NodeKind.FloatLogBase && b is <= 0 or 1)
            throw Error(node, "对数的底数须大于 0 且不等于 1。");
        if (node.NodeKind == NodeKind.EaseInOut && values[3] <= 0)
            throw Error(node, "指数须大于 0。");

        object result = node.NodeKind switch
        {
            NodeKind.IntegerConstant => (int)a,
            NodeKind.FloatConstant => a,
            NodeKind.IntegerToFloat => a,
            NodeKind.IntegerToBoolean => a != 0,
            NodeKind.IntegerIsZero or NodeKind.FloatIsZero => a == 0,
            NodeKind.FloatNearlyZero => Math.Abs(a) <= b,
            NodeKind.IntegerMin => Math.Min((int)a, (int)b),
            NodeKind.IntegerMax => Math.Max((int)a, (int)b),
            NodeKind.IntegerClamp => Math.Clamp((int)a, (int)b, (int)c),
            NodeKind.IntegerAbs => AsInt(node, Math.Abs(a)),
            NodeKind.IntegerSign => Math.Sign((int)a),
            NodeKind.IntegerWrap => WrapInteger((int)a, (int)b, (int)c),
            NodeKind.FloatWrap => c > b ? Wrap(a, b, c) : throw Error(node,"浮点环绕的上限应大于下限。"),
            NodeKind.IntegerEven => ((int)a & 1) == 0,
            NodeKind.IntegerOdd => ((int)a & 1) != 0,
            NodeKind.IntegerMultiple => (long)a % (long)b == 0,
            NodeKind.IntegerPowerOfTwo => int.IsPow2((int)a),
            NodeKind.IntegerAnd => (int)a & (int)b,
            NodeKind.IntegerOr => (int)a | (int)b,
            NodeKind.IntegerXor => (int)a ^ (int)b,
            NodeKind.IntegerNot => ~(int)a,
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
            NodeKind.InRange or NodeKind.IntegerInRange => InRange(values),
            NodeKind.FloatNotInRange or NodeKind.IntegerNotInRange => !InRange(values),
            NodeKind.MathLerp => Interpolate(a, b, c),
            NodeKind.NormalizeRange => Fraction(a, b, c),
            NodeKind.MapRangeClamped => Interpolate(values[3], values[4], Math.Clamp(Fraction(a, b, c), 0, 1)),
            NodeKind.SnapToStep => DecimalRounding.Snap(a, b),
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
            NodeKind.FloatLogBase => Math.Log(a, b),
            NodeKind.MathAsin => Math.Asin(a) * (180 / Math.PI),
            NodeKind.MathAcos => Math.Acos(a) * (180 / Math.PI),
            NodeKind.MathAtan => Math.Atan(a) * (180 / Math.PI),
            NodeKind.NormalizeAngle => Normalize(a),
            NodeKind.DeltaAngle => Normalize((b % 360) - (a % 360)),
            NodeKind.InterpTo => Interpolate(a, b, values[3] == 0 ? 1 : Math.Min(1, c * values[3])),
            NodeKind.InterpConstant => MoveTowards(a, b, c * values[3]),
            NodeKind.EaseInOut => Interpolate(a, b, c < .5 ? .5 * Math.Pow(2 * c, values[3]) :
                1 - .5 * Math.Pow(2 - 2 * c, values[3])),
            NodeKind.MillisecondsToSeconds => a / 1000d,
            NodeKind.SecondsToMs => AsInt(node, DecimalRounding.Milliseconds(a)),
            NodeKind.MakePoint => PixelCoordinates.TryCreate(a, b, out var point) ? point : throw Error(node, PixelCoordinates.Error),
            _ => throw Error(node, "未注册的数学运算。"),
        };
        if (result is double output && !double.IsFinite(output))
            throw Error(node, "结果超出有限数值范围。");
        return result;
    }

    private static bool InRange(ReadOnlySpan<double> values) =>
        (values[3] == 1 ? values[0] >= values[1] : values[0] > values[1]) &&
        (values[4] == 1 ? values[0] <= values[2] : values[0] < values[2]);

    private static double Normalize(double angle)
    {
        double d = angle % 360;
        return d > 180 ? d - 360 : d <= -180 ? d + 360 : d;
    }

    private static double MoveTowards(double current, double target, double distance) =>
        current < target ? Math.Min(current + distance, target) : Math.Max(current - distance, target);

    private static double Smooth(double t) => t * t * (3 - 2 * t);

    private static int WrapInteger(int value, int min, int max)
    {
        long size = (long)max - min + 1;
        long remainder = ((long)value - min) % size;
        return (int)(min + (remainder < 0 ? remainder + size : remainder));
    }

    private static double Wrap(double value, double min, double max)
    {
        if (value >= min && value < max) return value;
        if (value == max) return min;
        double size = max - min;
        if (!double.IsFinite(size)) return 2 * Wrap(value / 2, min / 2, max / 2);
        double diff = value - min;
        double offset = double.IsFinite(diff) ? diff % size :
            (Math.IEEERemainder(value, size) - Math.IEEERemainder(min, size)) % size;
        double result = min + (offset < 0 ? offset + size : offset);
        return result >= max ? Math.BitDecrement(max) : Math.Max(min,result);
    }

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
