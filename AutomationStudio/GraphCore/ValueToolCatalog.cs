using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.GraphCore;

public sealed record ValueInput(string Name, string Label, PinKind Kind, string Initial = "", bool Multiline = false,
    NumberInput? Number = null);

public sealed record ValueTool(NodeKind Kind, string TypeKey, string Title, string Group, string Symbol,
    string Hint, string Aliases, PinDefinition[] Outputs, params ValueInput[] Arguments)
{
    internal IReadOnlyList<PinDefinition> Pins =>
    [
        .. Arguments.Select(a => new PinDefinition(a.Name, a.Label, a.Kind, PinDirection.Input)),
        .. Outputs
    ];
}

/// <summary>Data-only tools with heterogeneous inputs or multiple outputs. Pin names are file-format keys.</summary>
public static partial class ValueToolCatalog
{
    private const string Format = "文本/格式";
    private const string Search = "文本/查找";
    private const string Edit = "文本/编辑";
    private const string Convert = "类型转换/文本";
    private const string Arrays = "数据/数组";
    private const string Position = "数据/坐标";
    private const string Colors = "数据/颜色";
    private const string Paths = "文本/路径";

    private static ValueInput T(string key, string label, string initial = "", bool lines = false) =>
        new(key, label, PinKind.String, initial, lines);
    private static ValueInput I(string key, string label, int initial = 0, double? min = null, double? max = null) =>
        new(key, label, PinKind.Integer, initial.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Number: new(key, label, PinKind.Integer, initial, LowerBound: min, UpperBound: max));
    private static ValueInput Point(string key, string label) => new(key, label, PinKind.Vector2D, "0,0");
    private static ValueInput Text => T("text", "文本", lines: true);
    private static ValueInput Match => T("search", "查找", "abc");
    private static ValueInput IgnoreCase => new("ignore_case", "忽略大小写", PinKind.Boolean, "True");
    private static ValueInput Count => I("count", "长度", 1, 0);
    private static ValueInput Array => new("items", "数组", PinKind.Array, "[]", true);
    private static ValueInput Index => I("index", "索引");
    private static ValueInput Location => Point("point", "坐标");
    private static ValueInput Separator => T("separator", "分隔符", ",", true);
    private static PinDefinition Out(string name, string label, PinKind type) => new(name, label, type, PinDirection.Output);
    private static PinDefinition[] Result(PinKind type, string label) => [Out("value", label, type)];
    private static PinDefinition[] String => Result(PinKind.String, "文本");
    private static PinDefinition[] Flag => Result(PinKind.Boolean, "结果");
    private static PinDefinition[] Int => Result(PinKind.Integer, "整数");
    private static PinDefinition[] ValidNumber(PinKind kind) =>
        [Out("value", "数值", kind), Out("valid", "成功", PinKind.Boolean)];
    public static ValueInput Argument(string name) => T(TextPattern.Pin(name), name);

    public static IReadOnlyList<ValueTool> All { get; } =
    [
        new(NodeKind.FormatText, "format_text", "格式化文本", Format, "{ }",
            "模板中的 {名称} 对应一个输入。可以直接连接布尔、坐标、数值等数据。", "格式化字符串 文本格式化 字符串模板 format text string template fmt",
            String, Argument("x"), Argument("y")),
        new(NodeKind.TextLiteral, "text_literal", "文本常量", Format, "Aa",
            "可直接输入多行文本，也可以把其他类型转为文本。", "字符串常量 文本转换 to string literal", String, Text),
        new(NodeKind.SelectText, "select_text", "选择文本", Format, "?:",
            "条件为真取 A，否则取 B。只读取选中的一侧。", "选择字符串 条件 文本二选一 select string text if",
            String, new ValueInput("condition", "条件", PinKind.Boolean, "True"), T("a", "真 · A", "是", true), T("b", "假 · B", "否", true)),
        new(NodeKind.TextLength, "text_length", "文本长度", Search, "LEN",
            "按可见字符计数。汉字、组合字符、表情各按一个文本元素处理。", "字符串长度 字数 len length", Int, Text),
        new(NodeKind.TextIsEmpty, "text_is_empty", "文本为空", Search, "空？",
            "检查长度是否为 0。要忽略空格和换行，先接「去除首尾空白」。", "空字符串 判空 is empty", Flag, Text),
        new(NodeKind.TextContains, "text_contains", "包含文本", Search, "包含",
            "检查是否包含查找文本。", "字符串包含 contains", Flag, Text, Match, IgnoreCase),
        new(NodeKind.TextStartsWith, "text_starts_with", "文本开头匹配", Search, "前缀",
            "检查是否以指定文本开头。", "开头 前缀 starts with prefix", Flag, Text, Match, IgnoreCase),
        new(NodeKind.TextEndsWith, "text_ends_with", "文本结尾匹配", Search, "后缀",
            "检查是否以指定文本结尾。", "结尾 后缀 ends with suffix", Flag, Text, Match, IgnoreCase),
        new(NodeKind.TextFind, "text_find", "查找子串", Search, "FIND",
            "返回首次出现的字符索引，从 0 开始，没找到返回 -1。", "查找文本 查找字符串 find substring indexof",
            Result(PinKind.Integer, "索引"), Text, Match, IgnoreCase),
        new(NodeKind.TextReplace, "text_replace", "替换文本", Edit, "替换",
            "替换全部匹配。替换内容留空即可删除匹配部分。", "字符串替换 删除 replace all",
            String, Text, Match, T("replacement", "替换为", lines:true), IgnoreCase),
        new(NodeKind.TextTrim, "text_trim", "去除首尾空白", Edit, "TRIM",
            "去掉开头和末尾的空格、制表符和换行，保留中间内容。", "修剪 去空格 trim strip", String, Text),
        new(NodeKind.TextUpper, "text_upper", "转大写", Edit, "ABC",
            "将英文字母转为大写。", "大写 upper uppercase", String, Text),
        new(NodeKind.TextLower, "text_lower", "转小写", Edit, "abc",
            "将英文字母转为小写。", "小写 lower lowercase", String, Text),
        new(NodeKind.TextLeft, "text_left", "左取文本", Edit, "LEFT",
            "取开头若干字符。长度超过原文时返回原文。", "左截取 截取字符串 left", String, Text, Count),
        new(NodeKind.TextRight, "text_right", "右取文本", Edit, "RIGHT",
            "取末尾若干字符。长度超过原文时返回原文。", "右截取 截取字符串 right", String, Text, Count),
        new(NodeKind.TextMid, "text_mid", "截取文本", Edit, "MID",
            "从指定位置开始截取，索引从 0 开始。起点越过末尾时返回空文本。", "子串 截取字符串 mid substring",
            String, Text, I("start", "起始索引", 0, 0), Count),
        new(NodeKind.TextBetween, "text_between", "提取中间文本", Edit, "之间",
            "提取第一对标记之间的内容，不含标记。未找到时返回空文本和 False。", "取中间 提取 between extract",
            [Out("value","文本",PinKind.String), Out("found","找到",PinKind.Boolean)], Text,T("left","左标记","["),T("right","右标记","]")),
        new(NodeKind.TextSplit, "text_split", "拆分文本", Edit, "SPLIT",
            "按分隔符拆成数组，保留空项。可连接「取数组元素」或「合并文本」。", "分割字符串 字符串拆分 split parse into array",
            Result(PinKind.Array, "数组"), Text, Separator),
        new(NodeKind.TextJoin, "text_join", "合并文本", Edit, "JOIN",
            "将数组中的内容用分隔符连接。数组可来自拆分文本或找图坐标集。", "连接数组 字符串合并 join string array", String, Array, Separator),
        new(NodeKind.TextIsNumeric, "text_is_numeric", "文本是数字", Convert, "数字？",
            "是否可转换为有限浮点数，使用小数点，支持科学计数法。", "是否数字 numeric", Flag, Text),
        new(NodeKind.TextToInt, "text_to_integer", "文本转整数", Convert, "INT",
            "转换成 32 位整数，失败返回 0 和 False。不会截断小数。", "字符串转整数 atoi parse int", ValidNumber(PinKind.Integer), Text),
        new(NodeKind.TextToFloat, "text_to_float", "文本转浮点", Convert, "FLOAT",
            "使用小数点，支持科学计数法。转换失败返回 0 和 False。", "字符串转浮点 小数 atof parse float", ValidNumber(PinKind.Float), Text),
        new(NodeKind.ArrayLength, "array_length", "数组长度", Arrays, "LEN",
            "数组的元素数量。可直接接找图的坐标集。", "数组数量 匹配数量 array count length", Result(PinKind.Integer,"数量"), Array),
        new(NodeKind.ArrayIsValid, "array_is_valid_index", "数组索引有效", Arrays, "有效？",
            "检查 0 ≤ 索引 < 数组长度。", "数组下标 越界 is valid index", Flag, Array, Index),
        new(NodeKind.ArrayGetText, "array_get_text", "取数组元素", Arrays, "[i]",
            "按索引取出一个元素并转成文本。越界返回空文本和 False。", "数组取值 索引 array get item",
            [Out("value","文本",PinKind.String), Out("valid","有效",PinKind.Boolean)], Array, Index),
        new(NodeKind.ArrayRandomText, "array_random_text", "随机数组元素", Arrays, "RAND",
            "随机取一项并转为文本，同时给出索引。空数组返回空文本、-1 和 False。", "数组随机 随机文本 random array item",
            [Out("value", "文本", PinKind.String), Out("index", "索引", PinKind.Integer), Out("valid", "有效", PinKind.Boolean)], Array),
        new(NodeKind.ArrayRandomPoint, "array_random_point", "随机匹配坐标", Arrays, "RAND",
            "从坐标集中随机取一个坐标。空数组或坐标无效时不输出位置，先检查有效引脚。", "随机坐标 随机选点 random array point",
            [Out("value", "坐标", PinKind.Vector2D), Out("index", "索引", PinKind.Integer), Out("valid", "有效", PinKind.Boolean)], Array),
        new(NodeKind.ArrayGetPoint, "array_get_point", "取匹配坐标", Arrays, "XY[i]",
            "从找图的坐标集或 [[10,20],[30,40]] 中取坐标。越界时不输出坐标。", "第几个坐标 数组取坐标 get point match",
            [Out("value","坐标",PinKind.Vector2D), Out("valid","有效",PinKind.Boolean)], Array, Index),
        new(NodeKind.BreakPoint, "break_point", "拆分坐标", Position, "X / Y",
            "将坐标分成 X 和 Y 两个整数；支持负坐标。", "分解坐标 拆分向量 break vector2d xy point",
            [Out("x","X",PinKind.Integer),Out("y","Y",PinKind.Integer)], Location),
        new(NodeKind.OffsetPoint, "offset_point", "偏移坐标", Position, "偏移",
            "分别为 X、Y 加上像素偏移。", "坐标偏移 平移 offset add point", Result(PinKind.Vector2D,"坐标"),
            Location, I("dx","偏移 X"), I("dy","偏移 Y")),
        new(NodeKind.PointDistance, "point_distance", "坐标距离", Position, "距离",
            "两个坐标之间的直线距离，单位像素。", "两点距离 distance 2d", Result(PinKind.Float,"距离"),Point("a","坐标 A"),Point("b","坐标 B")),
        new(NodeKind.PointInRect, "point_in_rect", "坐标在区域内", Position, "区域内",
            "区域格式为 X,Y,宽,高。包含左边和上边，不含右边和下边。", "矩形范围 point in rect",
            Flag, Location, new ValueInput("rect","区域",PinKind.Rect,"0,0,100,100")),
        new(NodeKind.MakeColor, "make_color", "组合颜色", Colors, "RGB",
            "将 0 至 255 的红、绿、蓝通道组合成颜色。也可点击色块同时设置三个通道。", "make color RGB", Result(PinKind.Color,"颜色"),
            I("r","红 R",0,0,255),I("g","绿 G",0,0,255),I("b","蓝 B",0,0,255)),
        new(NodeKind.BreakColor, "break_color", "拆分颜色", Colors, "RGB",
            "点击色块选择颜色，或输入 #RRGGBB、连接颜色变量，输出红、绿、蓝三个整数。", "分解颜色 break color RGB",
            [Out("r","红 R",PinKind.Integer),Out("g","绿 G",PinKind.Integer),Out("b","蓝 B",PinKind.Integer)],
            new ValueInput("color","颜色",PinKind.Color,"#4FA3FF")),
        new(NodeKind.FileName, "path_filename", "取文件名", Paths, "文件名",
            "只处理路径文本，不访问文件。可选择是否保留扩展名。", "路径 后缀 filename path basename", String,
            T("path","路径"),new ValueInput("extension","保留扩展名",PinKind.Boolean,"True")),
        new(NodeKind.PathExtension, "path_extension", "取扩展名", Paths, "扩展名",
            "返回文件后缀，例如 png。可选择包含开头的点。", "文件后缀 扩展名 extension path", String,
            T("path", "路径"), new ValueInput("dot", "包含点号", PinKind.Boolean, "False")),
        new(NodeKind.DirectoryName, "path_directory", "取目录路径", Paths, "目录",
            "从文件路径中取出上一级目录，不访问文件。", "目录 文件夹 dirname directory path", String,T("path","路径")),
        new(NodeKind.CombinePath, "path_combine", "组合路径", Paths, "组合",
            "组合目录和相对路径，不创建或读写文件。", "路径拼接 combine path", String,T("folder","目录"),T("file","相对路径")),
        new(NodeKind.DurationText, "time_seconds_to_string", "格式化时长", "文本/时间", "时长",
            "秒数转为 分:秒.毫秒。接延迟节点的毫秒输出时勾选「输入为毫秒」。", "秒转时间 耗时 格式化时间 duration time seconds to string",
            String, new ValueInput("duration", "时长", PinKind.Float, "0", Number: new("duration","时长",PinKind.Float,0)),
            new ValueInput("milliseconds", "输入为毫秒", PinKind.Boolean, "False")),
        new(NodeKind.ArrayLastIndex, "array_last_index", "数组末尾索引", Arrays, "N − 1",
            "返回最后一项的索引。空数组返回 −1，可直接接 For 范围循环的结束索引。", "数组最后索引 最大索引 数组末尾 last index end index",
            Result(PinKind.Integer, "末尾索引"), Array),
        new(NodeKind.ArrayIsEmpty, "array_is_empty", "数组为空", Arrays, "空？",
            "没有任何元素时返回 True。", "空数组 数组判空 is empty array", Flag, Array),
        .. ArrayToolCatalog.Defaults,
        .. BlueprintValues(),
        new(NodeKind.Now, "current_time", "当前时间", "数据/时间", "NOW",
            "读取本地时间。同一个动作中只读取一次。可接到格式化文本，例如 {时间:HH:mm:ss}。", "日期 时间戳 now datetime",
            Result(PinKind.DateTime,"时间")),
    ];

    private static readonly IReadOnlyDictionary<NodeKind, ValueTool> ByKind = All.ToDictionary(a => a.Kind);
    public static ValueTool? Find(NodeKind kind) => ByKind.GetValueOrDefault(kind);
    internal static ValueTool? Find(NodeKind kind, PinKind? arrayKind, int pins) =>
        ArrayToolCatalog.Supports(kind)
            ? ArrayToolCatalog.For(kind, arrayKind ?? PinKind.StringArray, pins)
            : Find(kind);
}
