using AutomationStudioWpf.Graph;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudioWpf.GraphCore;

public static partial class ValueToolCatalog
{
    private static ValueInput Bool(string name, string label, bool initial = false) => new(name, label, PinKind.Boolean, initial.ToString());
    private static ValueInput Real(string name, string label, double initial = 0, double? min = null, double? max = null) =>
        new(name, label, PinKind.Float, NumberText.Float(initial), Number: new(name, label, PinKind.Float, initial, LowerBound: min, UpperBound: max));
    private static ValueInput Color(string name, string label, string initial = "#4FA3FF") => new(name, label, PinKind.Color, initial);
    private static ValueInput Rect => new("rect", "矩形", PinKind.Rect, "0,0,100,100");
    private static PinDefinition Valid => Out("valid", "成功", PinKind.Boolean);

    private static IEnumerable<ValueTool> BlueprintValues()
    {
        const string logic = "逻辑/布尔";
        var boolA = Bool("a", "A"); var boolB = Bool("b", "B");
        foreach (var op in BlueprintOperator.All.Values.Where(o => o.Type is PinKind.Boolean or PinKind.String))
            yield return new(op.Kind, op.Key, op.Title, BlueprintOperator.Group, op.Symbol, op.Hint, op.Aliases, Flag,
                op.Type == PinKind.Boolean ? boolA : T("a", "A", lines: true),
                op.Type == PinKind.Boolean ? boolB : T("b", "B", lines: true));
        yield return new(BooleanLiteral, "boolean_literal", "布尔常量", logic, "BOOL", "选择 True 或 False，可直接作为条件。", "bool literal true false 真 假", Flag, Bool("input", "值"));
        yield return new(BooleanXor, "boolean_xor", "布尔异或", logic, "XOR", "只有一个输入为真时输出 True。", "逻辑异或 xor", Flag, boolA, boolB);
        yield return new(BooleanNand, "boolean_nand", "布尔与非", logic, "NAND", "只有两个输入都为真时输出 False。", "逻辑与非 nand", Flag, boolA, boolB);
        yield return new(BooleanNor, "boolean_nor", "布尔或非", logic, "NOR", "只有两个输入都为假时输出 True。", "逻辑或非 nor", Flag, boolA, boolB);
        yield return new(RandomBoolean, "random_boolean", "随机布尔", "数学/随机", "BOOL", "等概率返回 True 或 False。同一轮共享结果，下一轮重新抽取。", "随机真假 random bool", Flag);
        yield return new(BooleanToInteger, "boolean_to_integer", "布尔转整数", "类型转换/数值", "BOOL → INT",
            "False 转为 0，True 转为 1。", "bool to int", Int, Bool("input", "布尔"));
        yield return new(IntegerToText, "integer_to_text", "整数转文本", Convert, "INT → STR", "转换为十进制文本，不加小数位。", "整数转字符串 int to string", String, I("input", "整数"));
        yield return new(FloatToText, "float_to_text", "浮点转文本", Convert, "FLOAT → STR",
            "小数位为 −1 时保留原精度且至少一位小数；0～15 时四舍五入到指定位数并补零。", "浮点转字符串 浮点数转文本 float to string 精度 小数位", String,
            Real("input", "浮点"), I("precision", "小数位", -1, -1, 15));
        yield return new(BooleanToText, "boolean_to_text", "布尔转文本", Convert, "BOOL → STR", "返回 True 或 False。自定义两种文本请用「选择文本」。", "布尔转字符串 bool to string", String, Bool("input", "布尔"));
        yield return new(TextToBoolean, "text_to_boolean", "文本转布尔", Convert, "STR → BOOL", "识别 True、False、1、0、真、假，忽略首尾空白和大小写。失败返回 False 和失败标记。", "字符串转布尔 string to bool", [Out("value", "布尔", PinKind.Boolean), Valid], T("text", "文本", "True"));
        yield return new(PointToText, "point_to_text", "坐标转文本", Convert, "XY → STR", "输出 (X, Y) 格式的坐标。", "坐标转字符串 point to string", String, Location);
        yield return new(TextToPoint, "text_to_point", "文本转坐标", Convert, "STR → XY", "支持 X,Y 或 (X,Y)。解析失败时不产生坐标，先检查成功引脚。", "字符串转坐标 string to point", [Out("value", "坐标", PinKind.Vector2D), Valid], T("text", "文本", "0,0"));
        yield return new(ColorToText, "color_to_text", "颜色转 HEX", Convert, "RGB → HEX", "返回大写 #RRGGBB 文本。", "颜色转文本 颜色转字符串 color to string", String, Color("color", "颜色"));
        yield return new(TextToColor, "text_to_color", "HEX 转颜色", Convert, "HEX → RGB", "接受 RRGGBB 或 #RRGGBB，失败不产生颜色。", "文本转颜色 字符串转颜色 hex to color", [Out("value", "颜色", PinKind.Color), Valid], T("text", "文本", "#4FA3FF"));
        yield return new(TextIsBlank, "text_is_blank", "文本为空白", Search, "BLANK", "空字符串或只含空格、制表符、换行等时为真。", "字符串空白 is null or whitespace", Flag, Text);
        yield return new(TextNotContains, "text_not_contains", "文本不包含", Search, "NOT IN", "检查是否不含指定文本，可控制大小写。", "字符串不包含 not contains", Flag, Text, Match, IgnoreCase);
        yield return new(TextReverse, "text_reverse", "反转文本", Edit, "REVERSE", "按可见字符逆序，保留组合字符和表情。", "翻转 倒序字符串 reverse", String, Text);
        var width = I("width", "总长度", 4, 0, TextPattern.MaxResult);
        var pad = T("pad", "填充字符", "0");
        yield return new(TextLeftPad, "text_left_pad", "左侧补齐", Edit, "PAD L", "从左侧补齐到指定长度，不截断原文。例如 7 补为 0007。", "左补零 左填充 pad left", String, Text, width, pad);
        yield return new(TextRightPad, "text_right_pad", "右侧补齐", Edit, "PAD R", "从右侧补齐到指定长度，不截断原文。", "右补零 右填充 pad right", String, Text, width, pad);
        yield return new(TextSplitPair, "text_split_pair", "分割为左右文本", Edit, "SPLIT 2", "按第一个或最后一个分隔符拆为两段。不匹配时左侧返回原文，右侧为空。", "左右拆分 split first last",
            [Out("left", "左侧", PinKind.String), Out("right", "右侧", PinKind.String), Out("found", "找到", PinKind.Boolean)], Text, Separator, Bool("last", "从末尾查找"), IgnoreCase);

        foreach (var (kind, type, key) in new[]
        {
            (SelectBoolean, PinKind.Boolean, "bool"), (SelectPoint, PinKind.Vector2D, "point"),
            (SelectColor, PinKind.Color, "color"), (SelectRect, PinKind.Rect, "rect"),
            (SelectWindowValue, PinKind.Window, "window_value"), (SelectImage, PinKind.Image, "image"), (SelectDate, PinKind.DateTime, "date")
        })
        {
            string label = VariableBinding.TypeLabel(type);
            var a = new ValueInput("a", "真 · A", type, VariableBinding.Default(type));
            yield return new(kind, "select_" + key, "选择" + label, "逻辑/选择", "?:", "条件为真取 A，否则取 B。仅计算选中的一路。",
                "二选一 条件 select " + key, Result(type, label), Bool("condition", "条件", true), a, a with { Name = "b", Label = "假 · B" });
        }
        var p = Point("a", "坐标 A"); var q = Point("b", "坐标 B");
        var rgbA = Color("a", "颜色 A"); var rgbB = Color("b", "颜色 B", "#FFFFFF");
        var alpha = Real("alpha", "系数", .5, 0, 1);
        yield return new(PointEqual, "point_equal", "坐标相等", Position, "==", "X、Y 两个分量均相同时返回 True。", "坐标等于 == point equal", Flag, p, q);
        yield return new(PointNearlyEqual, "point_nearly_equal", "坐标近似相等", Position, "≈", "两点直线距离不超过指定像素时为真。", "坐标容差 point nearly equal", Flag, p, q, Real("tolerance", "容差（像素）", 3, 0));
        yield return new(PointSubtract, "point_subtract", "坐标相减", Position, "A − B", "将 A 的两个分量分别减去 B，得到坐标差。", "向量差 subtract point", Result(PinKind.Vector2D, "差值"), p, q);
        yield return new(PointLerp, "point_lerp", "坐标插值", Position, "LERP", "取两点之间的位置，0 取 A，1 取 B，像素按四舍五入取整。", "中点 lerp point", Result(PinKind.Vector2D, "坐标"), p, q, alpha);
        yield return new(PointAngle, "point_angle", "两点方向角", Position, "°", "从 A 指向 B，屏幕向右为 0°，向下为 90°。重合时返回 0°。", "坐标角度 angle direction", Result(PinKind.Float, "角度"), p, q);
        yield return new(MakeRect, "make_rect", "创建矩形", Position, "RECT", "用左上角和正宽高创建矩形，或从屏幕框选。可接找图、等待图片、图片消失的识别区域。", "组合矩形 区域 make rect", Result(PinKind.Rect, "矩形"), I("x", "X"), I("y", "Y"), I("width", "宽", 100, 1), I("height", "高", 100, 1));
        yield return new(BreakRect, "break_rect", "拆分矩形", Position, "X Y W H", "将矩形分为左上角坐标、宽和高。", "拆分区域 break rect",
            [Out("x", "X", PinKind.Integer), Out("y", "Y", PinKind.Integer), Out("width", "宽", PinKind.Integer), Out("height", "高", PinKind.Integer)], Rect);
        yield return new(RectCenter, "rect_center", "矩形中心", Position, "CENTER", "左上角加宽高的一半，奇数尺寸向下取整。", "中心点 rect center", Result(PinKind.Vector2D, "中心点"), Rect);
        yield return new(ColorEqual, "color_equal", "颜色相等", Colors, "==", "RGB 三个通道分别相同时为真。", "颜色等于 == color equal", Flag, rgbA, rgbB);
        yield return new(ColorNearlyEqual, "color_nearly_equal", "颜色近似相等", Colors, "≈", "每个通道的绝对差都不超过容差时为真。", "颜色容差 color nearly equal", Flag, rgbA, rgbB, I("tolerance", "单通道容差", 10, 0, 255));
        yield return new(ColorDistance, "color_distance", "颜色距离", Colors, "RGB Δ", "RGB 三个分量间的欧氏距离。相同时为 0。", "色差 color distance", Result(PinKind.Float, "距离"), rgbA, rgbB);
        yield return new(ColorLerp, "color_lerp", "颜色插值", Colors, "LERP", "按系数在 RGB 三个通道间分别线性插值。", "混合颜色 lerp color", Result(PinKind.Color, "颜色"), rgbA, rgbB, alpha);
        yield return new(FileExists, "file_exists", "文件是否存在", Paths, "FILE?", "检查文件路径，不读取文件内容。空路径或不可访问时为假。", "判断文件 file exists", Flag, T("path", "文件路径"));
        yield return new(DirectoryExists, "directory_exists", "文件夹是否存在", Paths, "DIR?", "检查文件夹路径。空路径或不可访问时为假。", "目录存在 directory folder exists", Flag, T("path", "目录路径"));
        foreach (var tool in AggregateTools()) yield return tool;
        foreach (var tool in GeometryAndTime()) yield return tool;
    }

    private static IEnumerable<ValueTool> AggregateTools()
    {
        const string category = "数学/数组统计";
        foreach (var (array, key, sum, mean, min, max) in new[]
        {
            (PinKind.IntegerArray, "integer", IntegerArraySum, IntegerArrayAverage, IntegerArrayMin, IntegerArrayMax),
            (PinKind.FloatArray, "float", FloatArraySum, FloatArrayAverage, FloatArrayMin, FloatArrayMax)
        })
        {
            string label = VariableBinding.TypeLabel(array);
            var type = ArrayKinds.Element(array);
            var field = new ValueInput("items", "数组", array, "[1,2,3]", true);
            var index = Out("index", "索引", PinKind.Integer);
            yield return new(sum, key + "_array_sum", label + "求和", category, "SUM",
                "返回总和。空数组为 0，超过输出范围会报错。", "总计 累加 sum array", Result(type, "总和"), field);
            yield return new(mean, key + "_array_average", label + "平均值", category, "AVG",
                "平均值始终为浮点数。空数组只输出失败标记。", "均值 average mean array", [Out("value", "平均值", PinKind.Float), Valid], field);
            yield return new(min, key + "_array_min", label + "最小值", category, "MIN",
                "返回最小值及首次出现的索引。空数组索引为 −1，不输出元素。", "最小 min of array", [Out("value", "最小值", type), index, Valid], field);
            yield return new(max, key + "_array_max", label + "最大值", category, "MAX",
                "返回最大值及首次出现的索引。空数组索引为 −1，不输出元素。", "最大 max of array", [Out("value", "最大值", type), index, Valid], field);
        }
    }
}
