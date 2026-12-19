using AutomationStudioWpf.Graph;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudioWpf.GraphCore;

public static partial class NumericCatalog
{
    private static NumberInput IncludeMin => new("include_min", "包含下限", PinKind.Boolean, 1);
    private static NumberInput IncludeMax => new("include_max", "包含上限", PinKind.Boolean, 1);

    private static IEnumerable<NumberSpec> BlueprintMath()
    {
        const PinKind integer = PinKind.Integer, real = PinKind.Float, flag = PinKind.Boolean;
        const string ints = "数学/整数", bits = "数学/位运算", compare = BlueprintOperator.Group;
        var a = I("a", "A"); var b = I("b", "B");
        var input = I("input", "数值"); var min = I("min", "最小值"); var max = I("max", "最大值", 100);
        var tolerance = new NumberInput("tolerance", "容差", real, .001, LowerBound: 0);
        var seed = I("seed", "种子", 42);
        foreach (var op in BlueprintOperator.All.Values.Where(o => o.Type is integer or real))
            yield return new(op.Kind, op.Key, op.Title, compare, op.Symbol, flag, op.Hint, op.Aliases,
                new NumberInput("a", "A", op.Type, 0), new NumberInput("b", "B", op.Type, 0));

        yield return new(IntegerInRange, "integer_in_range", "整数在范围内", Limits, "IN", flag,
            "判断整数是否在范围内，默认包含两端。", "区间 between in range int", input, min, max, IncludeMin, IncludeMax);
        yield return new(IntegerNotInRange, "integer_not_in_range", "整数不在范围内", Limits, "OUT", flag,
            "与「整数在范围内」相反。未包含的边界视为范围外。", "区间外 not in range int", input, min, max, IncludeMin, IncludeMax);
        yield return new(FloatNotInRange, "number_not_in_range", "浮点不在范围内", Limits, "OUT", flag,
            "与「数值在范围内」相反。未包含的边界视为范围外。", "数值不在范围内 区间外 not in range float", Value, Min, Max, IncludeMin, IncludeMax);
        yield return new(IntegerIsZero, "integer_is_zero", "整数是否为零", compare, "= 0", flag, "整数值恰好为 0 时为真。", "整数为零 is zero", input);
        yield return new(FloatIsZero, "float_is_zero", "浮点是否为零", compare, "= 0", flag, "精确判断浮点数是否为零。", "浮点为零 is zero", Value);
        yield return new(FloatNearlyZero, "float_nearly_zero", "是否接近零", compare, "≈ 0", flag, "绝对值不超过容差时为真。", "近似为零 nearly zero", Value, tolerance);
        yield return new(IntegerMin, "integer_min", "整数最小值", ints, "MIN", integer, "取两个整数中较小的一个。", "整数较小值 min int", a, b);
        yield return new(IntegerMax, "integer_max", "整数最大值", ints, "MAX", integer, "取两个整数中较大的一个。", "整数较大值 max int", a, b);
        yield return new(IntegerAbs, "integer_abs", "整数绝对值", ints, "ABS", integer, "返回绝对值。最小负数取绝对值会溢出。", "abs int", input);
        yield return new(IntegerClamp, "integer_clamp", "整数限制范围", ints, "CLAMP", integer, "将整数限制在包含两端的区间。", "整数钳制 clamp int", input, min, max);
        yield return new(IntegerEven, "integer_even", "是否偶数", ints, "EVEN", flag, "包括负偶数与 0。", "是偶数 is even", input);
        yield return new(IntegerOdd, "integer_odd", "是否奇数", ints, "ODD", flag, "正、负奇数均为真。", "是奇数 is odd", input);
        yield return new(IntegerMultiple, "integer_multiple", "是否为倍数", ints, "A % B = 0", flag, "判断 A 能否被 B 整除，B 不可为 0。", "整除 is multiple of", a, I("b", "B", 2));
        yield return new(IntegerPowerOfTwo, "integer_power_of_two", "是否为 2 的幂", ints, "2ⁿ", flag, "正整数 1、2、4、8 等返回 True。", "is power of two", input);
        yield return new(IntegerSign, "integer_sign", "整数符号", ints, "SIGN", integer, "负整数、0、正整数分别返回 −1、0、1。", "sign of integer", input);
        yield return new(IntegerWrap, "integer_wrap", "整数循环范围", Limits, "WRAP", integer, "把整数环绕到包含两端的区间。例如 0～3 中，4 返回 0，−1 返回 3。适合循环下标。", "整数环绕 循环索引 wrap int", input, min, I("max", "最大值", 3));
        yield return new(FloatWrap, "float_wrap", "浮点循环范围", Limits, "WRAP", real, "把浮点数环绕到包含下限、不含上限的区间。例如 0～360 中，−10 返回 350，360 返回 0。", "浮点环绕 fwrap float wrap 角度", Value, Min, F("max", "最大值", 360));
        yield return new(IntegerAnd, "integer_bit_and", "按位与", bits, "&", integer, "保留两个整数中同时置 1 的位。", "bitwise and & 掩码", a, b);
        yield return new(IntegerOr, "integer_bit_or", "按位或", bits, "|", integer, "合并两个整数的标志位。", "bitwise or |", a, b);
        yield return new(IntegerXor, "integer_bit_xor", "按位异或", bits, "^", integer, "保留两个整数中不同的位。", "bitwise xor ^", a, b);
        yield return new(IntegerNot, "integer_bit_not", "按位取反", bits, "~", integer, "翻转 32 位有符号整数的全部位。", "bitwise not ~", input);
        yield return new(IntegerToBoolean, "integer_to_boolean", "整数转布尔", Convert, "INT → BOOL", flag, "0 转为 False，其他整数转为 True。", "int to bool 非零", input);
        yield return new(MillisecondsToSeconds, "ms_to_seconds", "毫秒转秒", Convert, "ms → s", real, "返回带小数的秒数，500 毫秒等于 0.5 秒。", "ms milliseconds seconds 时间", F("input", "毫秒", 500));
        yield return new(FloatLogBase, "log_base", "指定底数对数", Arithmetic, "LOG", real, "计算指定底数的对数，底数大于 0 且不为 1。", "log base 对数", F("input", "数值", 100), F("base", "底数", 10));
        var unit = new NumberInput("input", "数值", real, 0, LowerBound: -1, UpperBound: 1);
        yield return new(MathAsin, "asin_degrees", "反正弦（度）", Angles, "ASIN", real, "输入在 −1～1 之间，输出 −90°～90°。", "asin arcsin", unit);
        yield return new(MathAcos, "acos_degrees", "反余弦（度）", Angles, "ACOS", real, "输入在 −1～1 之间，输出 0°～180°。", "acos arccos", unit);
        yield return new(MathAtan, "atan_degrees", "反正切（度）", Angles, "ATAN", real, "斜率转角度，返回 −90° 到 90° 之间的角。", "atan arctan", Value);
        yield return new(NormalizeAngle, "normalize_angle", "规范角度", Angles, "ANGLE", real, "将角度折回到 (−180°, 180°]。", "归一化角度 normalize axis", F("angle", "角度"));
        yield return new(DeltaAngle, "delta_angle", "最短角度差", Angles, "Δ°", real, "从 A 转到 B 的最短有符号角度。例如 350 到 10 返回 20。", "delta angle", A, B);
        var time = new NumberInput("delta", "时间步长（秒）", real, .1, LowerBound: 0);
        var speed = new NumberInput("speed", "速度", real, 1, LowerBound: 0);
        var current = F("current", "当前值"); var target = F("target", "目标值", 100);
        yield return new(InterpTo, "interp_to", "平滑靠近", Limits, "INTERP", real,
            "按 时间步长 × 速度 的比例向目标靠近一步，不越过目标。速度为零时直接返回目标。", "平滑插值 finterpto interp to", current, target, time, speed);
        yield return new(InterpConstant, "interp_constant", "匀速靠近", Limits, "MOVE", real,
            "每秒移动指定距离，不越过目标。将结果写入变量即可逐步靠近。", "匀速插值 finterp constant move towards", current, target, time, speed);
        yield return new(EaseInOut, "ease_in_out", "缓入缓出插值", Limits, "EASE", real,
            "在 A 与 B 之间缓慢开始和结束，指数越大中段越快。", "ease in out finterpeaseinout", A, F("b", "B", 1),
            new NumberInput("alpha", "系数", real, .5, LowerBound: 0, UpperBound: 1), F("exponent", "指数", 2));
        const string stream = "相同种子在每次运行产生相同序列。参数不变时，本轮各处共用一次抽样；下一轮重新抽取，改变种子重新开始。";
        yield return new(StreamInteger, "random_stream_integer", "随机流整数", RandomGroup, "INT · SEED", integer,
            "包含上下限。" + stream, "随机种子 固定种子 random integer in range from stream seed", min, max, seed);
        yield return new(StreamFloat, "random_stream_float", "随机流浮点", RandomGroup, "FLOAT · SEED", real,
            "含最小值，不含最大值；两端相等时返回该值。" + stream, "随机种子 random float from stream seed", Min, Max, seed);
        yield return new(StreamBoolean, "random_stream_boolean", "随机流布尔", RandomGroup, "BOOL · SEED", flag,
            "等概率返回 True 或 False。" + stream, "随机种子 random bool from stream seed", seed);
        yield return new(StreamChance, "random_stream_chance", "随机流概率判断", RandomGroup, "% · SEED", flag,
            "概率按 0～100 的百分比填写。" + stream, "权重 随机种子 random bool with weight from stream seed",
            new NumberInput("chance", "概率 %", real, 50, LowerBound: 0, UpperBound: 100), seed);
    }
}
