using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Stable names, types and defaults shared by the palette, the property
/// editor, validation and runtime. Numeric nodes never own an execution pin.</summary>
public sealed record NumberInput(string Name, string Label, PinKind Kind, double Initial,
    bool Connectable = true, double? LowerBound = null, double? UpperBound = null)
{
    public bool Integer => Kind == PinKind.Integer;
    public double Min => LowerBound ?? (Integer ? int.MinValue : double.MinValue);
    public double Max => UpperBound ?? (Integer ? int.MaxValue : double.MaxValue);
    public string? Check(double value)
    {
        if (!double.IsFinite(value)) return $"{Label}应为有限数值。";
        if (Kind == PinKind.Boolean && value is not (0 or 1)) return $"{Label}应为布尔值。";
        if (Integer && value != Math.Truncate(value)) return $"{Label}应为整数。";
        if (value < Min || value > Max) return $"{Label}应在 {Min:g} 至 {Max:g} 之间。";
        return null;
    }
}

public sealed record NumberSpec(
    NodeKind Kind, string TypeKey, string Title, string Group, string Symbol,
    PinKind Output, string Hint, string Aliases, params NumberInput[] Arguments)
{
    public bool Randomized => Kind is NodeKind.RandomInteger or NodeKind.RandomFloat or NodeKind.RandomChance or NodeKind.RandomSteppedInteger
        or NodeKind.StreamInteger or NodeKind.StreamFloat or NodeKind.StreamBoolean or NodeKind.StreamChance;
    public string OutputLabel => Output switch
    {
        PinKind.Boolean => "结果",
        PinKind.Integer => "整数",
        PinKind.Vector2D => "坐标",
        _ => "浮点",
    };

    internal IReadOnlyList<PinDefinition> Pins =>
    [
        .. Arguments.Where(a => a.Connectable).Select(a => new PinDefinition(a.Name, a.Label, a.Kind, PinDirection.Input)),
        new("value", OutputLabel, Output, PinDirection.Output),
    ];

    public string? Check(Func<string, double?> literal)
    {
        foreach (var arg in Arguments)
        {
            if (literal(arg.Name) is { } v && arg.Check(v) is { } error) return error;
        }
        if (Kind is NodeKind.RandomInteger or NodeKind.RandomFloat or NodeKind.RandomSteppedInteger or NodeKind.StreamInteger or NodeKind.StreamFloat
            or NodeKind.MathClamp or NodeKind.IntegerClamp or NodeKind.IntegerWrap or NodeKind.InRange or NodeKind.FloatNotInRange or NodeKind.IntegerInRange or NodeKind.IntegerNotInRange &&
            literal("min") is { } low && literal("max") is { } high && low > high)
            return "最小值应小于或等于最大值。";
        if (Kind is NodeKind.NormalizeRange or NodeKind.MapRangeClamped or NodeKind.MapRangeUnclamped or NodeKind.MathSmoothStep &&
            literal("from") is { } from && literal("to") == from)
            return "输入区间的两个端点需要不同。";
        if (Kind == NodeKind.SnapToStep && literal("step") is <= 0)
            return "步长应大于 0。";
        if (Kind == NodeKind.FloatWrap && literal("min") is { } start && literal("max") is { } end && start >= end)
            return "浮点环绕的上限应大于下限。";
        if (Kind is NodeKind.MathLog or NodeKind.FloatLogBase && literal("input") is <= 0)
            return "对数的输入应大于 0。";
        if (Kind == NodeKind.FloatLogBase && literal("base") is <= 0 or 1) return "对数的底数须大于 0 且不等于 1。";
        if (Kind == NodeKind.EaseInOut && literal("exponent") is <= 0) return "指数须大于 0。";
        if (Kind == NodeKind.MathTan && literal("angle") is { } angle && Math.Abs(angle % 180) == 90)
            return "正切在 90 度的奇数倍无定义。";
        if (Kind is NodeKind.MathDivide or NodeKind.MathModulo or NodeKind.MathRemainder or NodeKind.IntegerDivide or NodeKind.IntegerMultiple && literal("b") == 0)
            return "除数不可为 0。";
        return null;
    }
}

public static partial class NumericCatalog
{
    private const string RandomGroup = "数学/随机";
    private const string Arithmetic = "数学/运算";
    private const string Convert = "类型转换/数值";
    private const string Angles = "数学/角度";
    private const string Limits = "数学/范围";
    private const string Literal = "数学/常量";

    private static NumberInput F(string name, string label, double initial = 0) => new(name, label, PinKind.Float, initial);
    private static NumberInput I(string name, string label, int initial = 0) => new(name, label, PinKind.Integer, initial);
    private static NumberInput A => F("a", "A");
    private static NumberInput B => F("b", "B");
    private static NumberInput Value => F("input", "数值");
    private static NumberInput Min => F("min", "最小值");
    private static NumberInput Max => F("max", "最大值", 1);

    public static IReadOnlyList<NumberSpec> All { get; } =
    [
        new(NodeKind.RandomInteger, "random_integer_in_range", "范围内随机整数", RandomGroup, "INT",
            PinKind.Integer, "最小值和最大值都可能取到。两端相等时返回该值。", "随机数 随机整数 随机范围 random int range randint",
            I("min", "最小值"), I("max", "最大值", 100)),
        new(NodeKind.RandomFloat, "random_float_in_range", "范围内随机浮点", RandomGroup, "FLOAT",
            PinKind.Float, "包含最小值，不含最大值。两端相等时返回该值。", "随机数 随机浮点数 随机小数 random float range rand",
            Min, Max),
        new(NodeKind.RandomSteppedInteger, "random_stepped_integer", "按步长随机整数", RandomGroup, "STEP",
            PinKind.Integer, "从最小值起等概率抽取间隔为步长的整数。例如 100～550、步长 100 只会得到 100、200、300、400、500。",
            "步长 随机整数 间隔 random int step increment", I("min", "最小值", 100), I("max", "最大值", 500),
            new NumberInput("step", "步长", PinKind.Integer, 100, LowerBound: 1)),
        new(NodeKind.RandomChance, "random_chance", "按概率随机布尔", RandomGroup, "%",
            PinKind.Boolean, "输入 0～100 的百分比，结果可直接接到分支条件。", "概率 随机布尔 random bool chance percent",
            new NumberInput("chance", "概率 %", PinKind.Float, 50, LowerBound: 0, UpperBound: 100)),
        new(NodeKind.IntegerConstant, "integer_constant", "整数常量", Literal, "INT", PinKind.Integer,
            "保存一个固定整数，可作为多个节点的共同输入。", "常数 int integer literal",
            new NumberInput("literal", "整数", PinKind.Integer, 0, false)),
        new(NodeKind.FloatConstant, "float_constant", "浮点常量", Literal, "FLOAT", PinKind.Float,
            "保存一个固定小数。", "浮点数 小数 常数 float literal",
            new NumberInput("literal", "浮点数", PinKind.Float, 0, false)),
        new(NodeKind.IntegerToFloat, "integer_to_float", "整数转浮点", Convert, "INT → F", PinKind.Float,
            "将整数转换为浮点数。整数接到浮点输入时也会自动转换。", "整数转浮点数 整型转浮点 int to float inttofloat int转float IntToReal", I("input","整数")),
        new(NodeKind.IntegerAdd, "integer_add", "整数相加", "数学/整数", "+", PinKind.Integer,
            "整数 A + B，输出可直接接数组索引。", "整数加法 int add +", I("a","A"), I("b","B",1)),
        new(NodeKind.IntegerSubtract, "integer_subtract", "整数相减", "数学/整数", "−", PinKind.Integer,
            "整数 A − B，例如数组长度减 1。", "整数减法 int subtract -", I("a","A"), I("b","B",1)),
        new(NodeKind.IntegerMultiply, "integer_multiply", "整数相乘", "数学/整数", "×", PinKind.Integer,
            "整数 A × B，结果越界时提示错误。", "整数乘法 int multiply *", I("a","A"), I("b","B",1)),
        new(NodeKind.IntegerDivide, "integer_divide", "整数相除", "数学/整数", "÷", PinKind.Integer,
            "整数 A ÷ B，向零截断。7 ÷ 2 得 3。", "整数除法 整除 int divide /", I("a","A"), I("b","B",1)),
        new(NodeKind.MathAdd, "math_add", "相加", Arithmetic, "+", PinKind.Float, "A + B", "加法 add sum +", A, B),
        new(NodeKind.MathSubtract, "math_subtract", "相减", Arithmetic, "−", PinKind.Float, "A − B", "减法 subtract minus -", A, B),
        new(NodeKind.MathMultiply, "math_multiply", "相乘", Arithmetic, "×", PinKind.Float, "A × B", "乘法 multiply product *", A, F("b", "B", 1)),
        new(NodeKind.MathDivide, "math_divide", "相除", Arithmetic, "÷", PinKind.Float, "A ÷ B，除数应为非零值。", "除法 divide /", A, F("b", "B", 1)),
        new(NodeKind.MathModulo, "math_modulo", "整数取余", Arithmetic, "%", PinKind.Integer,
            "A 除以 B 的余数，符号跟随 A。", "求余 取模 mod remainder %", I("a", "A"), I("b", "B", 2)),
        new(NodeKind.MathAbs, "math_abs", "绝对值", Arithmetic, "ABS", PinKind.Float, "返回数值的绝对值。", "absolute abs", Value),
        new(NodeKind.MathMin, "math_min", "较小值", Limits, "MIN", PinKind.Float, "返回 A 和 B 中较小的一个。", "最小 min", A, B),
        new(NodeKind.MathMax, "math_max", "较大值", Limits, "MAX", PinKind.Float, "返回 A 和 B 中较大的一个。", "最大 max", A, B),
        new(NodeKind.MathClamp, "math_clamp", "限制范围", Limits, "CLAMP", PinKind.Float,
            "返回范围内的数值。低于下限时取下限，高于上限时取上限。", "限制 钳制 截断 clamp", Value, Min, Max),
        new(NodeKind.InRange, "number_in_range", "数值在范围内", Limits, "IN", PinKind.Boolean,
            "判断浮点数是否在范围内。默认包含两端，可分别排除。", "浮点在范围内 区间判断 between in range", Value, Min, Max, IncludeMin, IncludeMax),
        new(NodeKind.MathLerp, "math_lerp", "线性插值", Arithmetic, "LERP", PinKind.Float,
            "系数 0 返回 A，1 返回 B；超出 0～1 时按同一斜率延伸。", "lerp interpolate", A, F("b", "B", 1), F("alpha", "系数", .5)),
        new(NodeKind.MapRangeClamped, "map_range_clamped", "映射范围", Limits, "MAP", PinKind.Float,
            "把输入范围映射到输出范围。超出时取最近端点。两组范围都可反向，例如把 0～1 映射为 800～200 毫秒。",
            "范围映射 区间映射 map range clamped remap", Value, F("from", "输入起点"), F("to", "输入终点", 1),
            F("out_from", "输出起点", 200), F("out_to", "输出终点", 800)),
        new(NodeKind.NormalizeRange, "normalize_to_range", "范围归一化", Limits, "NORM", PinKind.Float,
            "返回在区间中的相对位置。起点为 0，终点为 1，区间外的结果可小于 0 或大于 1。",
            "比例 归一化 normalize inverse lerp", Value, F("from", "起点"), F("to", "终点", 100)),
        new(NodeKind.SnapToStep, "snap_to_step", "按步长对齐", Arithmetic, "SNAP", PinKind.Float,
            "对齐到最接近的步长倍数。例如数值 347、步长 50，返回 350。步长须大于 0。",
            "量化 对齐 grid snap step nearest", Value, F("step", "步长", 1)),
        new(NodeKind.SelectInteger, "select_integer", "选择整数", Limits, "?:", PinKind.Integer,
            "条件为真时读取 A，否则读取 B。只计算选中的输入。可将概率随机布尔接到条件。",
            "二选一 条件 选择整数 select integer int if", new NumberInput("condition", "条件", PinKind.Boolean, 1),
            I("a", "真 · A", 1), I("b", "假 · B")),
        new(NodeKind.SelectFloat, "select_float", "选择浮点", Limits, "?:", PinKind.Float,
            "按条件返回 A 或 B，仅对选中的一路求值。整数会自动提升为浮点数。",
            "二选一 条件 选择浮点 select float if", new NumberInput("condition", "条件", PinKind.Boolean, 1),
            F("a", "真 · A", 1), F("b", "假 · B")),
        new(NodeKind.MathRound, "round_integer", "四舍五入", Convert, "ROUND", PinKind.Integer,
            "取最近整数。恰好位于中点时向远离 0 的方向取整。", "取整 round float to int", Value),
        new(NodeKind.MathFloor, "floor_integer", "向下取整", Convert, "FLOOR", PinKind.Integer,
            "取不大于输入的最大整数。例如 −1.2 返回 −2。", "floor", Value),
        new(NodeKind.MathCeiling, "ceiling_integer", "向上取整", Convert, "CEIL", PinKind.Integer,
            "取不小于输入的最小整数。例如 1.2 返回 2。", "ceil ceiling", Value),
        new(NodeKind.MathTruncate, "truncate_integer", "浮点转整数（向零取整）", Convert, "TRUNC", PinKind.Integer,
            "去掉小数部分。例如 −1.8 返回 −1，1.8 返回 1。", "取整 截断 浮点数转整数 浮点转整型 float to int floattoint float转int trunc truncate", Value),
        new(NodeKind.MathSquare, "math_square", "平方", Arithmetic, "x²", PinKind.Float,
            "数值乘以自身。", "square pow", Value),
        new(NodeKind.MathSqrt, "math_sqrt", "平方根", Arithmetic, "√", PinKind.Float,
            "输入必须大于或等于零。", "开方 sqrt", new NumberInput("input", "数值", PinKind.Float, 0, LowerBound: 0)),
        new(NodeKind.MathPower, "math_power", "幂运算", Arithmetic, "A ^ B", PinKind.Float,
            "A 的 B 次方。只接受有限的实数结果。", "乘方 次方 power pow", A, F("b", "指数", 2)),
        new(NodeKind.MathSafeDivide, "math_safe_divide", "安全除法", Arithmetic, "A / B", PinKind.Float,
            "B 为 0 时返回 0，其他情况返回 A ÷ B。", "安全相除 safe divide", A, F("b", "B", 1)),
        new(NodeKind.MathRemainder, "math_float_remainder", "浮点取余", Arithmetic, "A % B", PinKind.Float,
            "带小数的余数，符号跟随 A。", "浮点模 fmod remainder", A, F("b", "B", 1)),
        new(NodeKind.MathFraction, "math_fraction", "小数部分", Arithmetic, "FRAC", PinKind.Float,
            "去掉整数部分，保留正负号。例如 −1.25 返回 −0.25。", "fraction frac", Value),
        new(NodeKind.MathSign, "math_sign", "数值符号", Arithmetic, "SIGN", PinKind.Integer,
            "负数、零、正数分别返回 -1、0、1。", "正负号 sign", Value),
        new(NodeKind.MathNearlyEqual, "nearly_equal", "近似相等", Limits, "A ≈ B", PinKind.Boolean,
            "A 与 B 的绝对差不超过容差时返回 True。", "浮点比较 误差 nearly equal tolerance", A, B,
            new NumberInput("tolerance", "容差", PinKind.Float, .001, LowerBound: 0)),
        new(NodeKind.MathHypot, "math_hypot", "直角三角形斜边", Arithmetic, "HYPOT", PinKind.Float,
            "给定两条直角边，求斜边长度。", "长度 距离 hypotenuse length", F("x", "宽度"), F("y", "高度")),
        new(NodeKind.MapRangeUnclamped, "map_range_unclamped", "映射范围（不限制）", Limits, "MAP+", PinKind.Float,
            "区间外继续按相同比例延伸，不限制结果。输入和输出区间都支持反向。", "区间映射 不钳制 map range unclamped",
            Value, F("from", "输入起点"), F("to", "输入终点", 1), F("out_from", "输出起点", 0), F("out_to", "输出终点", 100)),
        new(NodeKind.MathSmoothStep, "smooth_step", "平滑步进", Limits, "SMOOTH", PinKind.Float,
            "将区间内的数值平滑地映射到 0～1，区间外停在端点。支持反向。", "缓入缓出 插值 smooth step ease",
            Value, F("from", "起点"), F("to", "终点", 1)),
        new(NodeKind.MathSin, "sin_degrees", "正弦（度）", Angles, "SIN", PinKind.Float, "角度制正弦。", "sin degree", F("angle","角度")),
        new(NodeKind.MathCos, "cos_degrees", "余弦（度）", Angles, "COS", PinKind.Float, "角度制余弦。", "cos degree", F("angle","角度")),
        new(NodeKind.MathTan, "tan_degrees", "正切（度）", Angles, "TAN", PinKind.Float,
            "角度制正切。90 度的奇数倍无定义。", "tan degree", F("angle","角度")),
        new(NodeKind.MathAtan2, "atan2_degrees", "方向角（度）", Angles, "ATAN2", PinKind.Float,
            "由 Y、X 计算相对正 X 轴的方向角，单位为度。", "反正切 角度 atan2 degree", F("y","Y"), F("x","X",1)),
        new(NodeKind.ToRadians, "degrees_to_radians", "角度转弧度", Angles, "RAD", PinKind.Float,
            "例如 180° 返回 π。", "degrees to radians", F("angle","角度",180)),
        new(NodeKind.ToDegrees, "radians_to_degrees", "弧度转角度", Angles, "DEG", PinKind.Float,
            "例如 π 返回 180°。", "radians to degrees", F("angle","弧度", Math.PI)),
        new(NodeKind.MathExp, "math_exp", "自然指数", Arithmetic, "EXP", PinKind.Float, "返回 e 的指定次幂。", "指数 exp", Value),
        new(NodeKind.MathLog, "math_log", "自然对数", Arithmetic, "LN", PinKind.Float, "返回正数的自然对数。", "对数 log ln", F("input","数值",1)),
        new(NodeKind.SecondsToMs, "seconds_to_ms", "秒转毫秒", Convert, "s → ms", PinKind.Integer,
            "将秒换算为整数毫秒，四舍五入后可直接接延迟。", "时间 毫秒 秒 延迟 seconds milliseconds",
            new NumberInput("seconds","秒",PinKind.Float,1,LowerBound:0)),
        new(NodeKind.MakePoint, "make_point", "组合坐标", Convert, "XY", PinKind.Vector2D,
            "将 X、Y 四舍五入后组成坐标。可用于位置引脚。", "坐标 向量 make vector point xy",
            F("x", "X"), F("y", "Y")),
        .. BlueprintMath(),
    ];

    private static readonly IReadOnlyDictionary<NodeKind, NumberSpec> ByKind = All.ToDictionary(n => n.Kind);
    public static NumberSpec? Find(NodeKind kind) => ByKind.GetValueOrDefault(kind);
}

public static class PinCompatibility
{
    public static bool Accepts(PinKind output, PinKind input) =>
        output == input || (input == PinKind.String && output != PinKind.Execution) ||
        (output == PinKind.Integer && input == PinKind.Float) ||
        (output == PinKind.String && input is PinKind.Image or PinKind.Window) ||
        (ArrayKinds.IsArray(output) && ArrayKinds.IsArray(input) &&
            (input == PinKind.Array || output == PinKind.Array));
}
