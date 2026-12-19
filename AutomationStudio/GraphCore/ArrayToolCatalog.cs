using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.GraphCore;

/// <summary>One palette entry per operation, with a concrete typed pin set per instance.</summary>
internal static class ArrayToolCatalog
{
    internal const int MaximumPins = 64;
    internal static bool ValidIndex(NodeKind kind, int index, int count) =>
        (uint)index < (uint)count || kind == NodeKind.ArrayInsert && index == count;

    private const string Category = "数据/数组";
    private static readonly Dictionary<PinKind, Dictionary<NodeKind, ValueTool>> Specs =
        ArrayKinds.Typed.ToDictionary(k => k, k => Build(k).ToDictionary(s => s.Kind));
    internal static IEnumerable<ValueTool> Defaults => Specs[PinKind.StringArray].Values;
    internal static bool Supports(NodeKind kind) => Specs[PinKind.StringArray].ContainsKey(kind);
    internal static ValueTool For(NodeKind kind, PinKind arrayKind, int pins = 2)
    {
        if (!Specs.TryGetValue(arrayKind, out var tools)) throw new FormatException("未知的数组元素类型。");
        var spec = tools[kind];
        if (kind != NodeKind.MakeArray || pins is 0 or 2) return spec;
        if (pins is < 1 or > MaximumPins) throw new FormatException($"组合数组支持 1～{MaximumPins} 个引脚。");
        return spec with { Arguments = Enumerable.Range(0, pins).Select(i => Element(arrayKind, $"item_{i}", $"[{i}]")).ToArray() };
    }

    private static ValueInput Element(PinKind type, string key, string label)
    {
        var element = ArrayKinds.Element(type);
        return new(key, label, element, VariableBinding.Default(element), element == PinKind.String,
            element is PinKind.Integer or PinKind.Float ? new(key, label, element, 0) : null);
    }

    private static IEnumerable<ValueTool> Build(PinKind type)
    {
        PinDefinition Out(string key, string label, PinKind kind) => new(key, label, kind, PinDirection.Output);
        var array = new ValueInput("items", "数组", type, "[]", true);
        var item = Element(type, "item", "元素");
        var index = new ValueInput("index", "索引", PinKind.Integer, "0", Number: new("index", "索引", PinKind.Integer, 0));
        var arrayOut = Out("value", "数组", type);
        var elementOut = Out("value", "元素", item.Kind);
        var valid = Out("valid", "有效", PinKind.Boolean);
        var position = Out("index", "索引", PinKind.Integer);
        yield return new(NodeKind.ArrayLiteral, "array_literal", "数组常量", Category, "[ ]",
            "点击编辑元素逐项填写，也可粘贴 JSON。空数组写作 []。", "数组列表 初始化 列表 常数 array literal list",
            [arrayOut], array);
        yield return new(NodeKind.MakeArray, "make_array", "组合数组", Category, "MAKE",
            "将多个输入按顺序组合成数组。点卡片上的 + 或 − 调整数量。", "创建数组 构造数组 制作数组 make array create",
            [arrayOut], Element(type, "item_0", "[0]"), Element(type, "item_1", "[1]"));
        yield return new(NodeKind.ArrayGet, "array_get", "按索引取值", Category, "[ i ]",
            "从 0 开始。输出原始类型，不转成文本。越界时「有效」为假，不输出元素。", "数组取值 数组获取 取数组元素 get array item at",
            [elementOut, valid], array, index);
        yield return new(NodeKind.ArrayRandom, "array_random", "随机取值", Category, "RAND",
            "元素和索引来自同一次抽样。空数组返回索引 −1、「有效」为假。", "随机选取 随机数组 random array item",
            [elementOut, position, valid], array);
        yield return new(NodeKind.ArrayAdd, "array_add", "添加数组元素", Category, "＋",
            "在数组末尾追加元素，返回新数组和新索引。保存改动请接「设置变量」。", "追加元素 数组添加 入栈 add push array",
            [arrayOut, position], array, item);
        yield return new(NodeKind.ArrayAppend, "array_append", "合并数组", Category, "A + B",
            "依次连接两个相同类型的数组，返回新数组。", "追加数组 数组合并 append array concat",
            [arrayOut], array with { Label = "数组 A" }, array with { Name = "other", Label = "数组 B" });
        yield return new(NodeKind.ArrayInsert, "array_insert", "插入数组元素", Category, "INSERT",
            "在指定索引之前插入。索引等于长度时追加，越界返回原数组和假。", "数组插入 insert array item",
            [arrayOut, valid], array, index, item);
        yield return new(NodeKind.ArraySet, "array_set", "设置数组元素", Category, "SET",
            "替换已有元素。越界不扩展，返回原数组和假。保存改动请接「设置变量」。", "数组修改 数组赋值 替换 写入 set array elem",
            [arrayOut, valid], array, index, item with { Label = "新值" });
        yield return new(NodeKind.ArrayRemoveAt, "array_remove_at", "移除数组元素", Category, "REMOVE",
            "按索引移除一项，后续元素向前移动。越界时返回原数组和假。", "删除元素 数组删除 remove at index",
            [arrayOut, valid], array, index);
        yield return new(NodeKind.ArrayFind, "array_find", "查找数组元素", Category, "FIND",
            "返回首个相等元素的索引，未找到返回 −1。文本区分大小写。", "查数组 查找索引 index of find item",
            [Out("value", "索引", PinKind.Integer)], array, item);
        yield return new(NodeKind.ArrayContains, "array_contains", "数组包含", Category, "HAS",
            "检查数组是否包含指定元素。文本区分大小写。", "是否包含 contains item in array",
            [Out("value", "结果", PinKind.Boolean)], array, item);
        yield return new(NodeKind.ArrayReverse, "array_reverse", "反转数组", Category, "REV",
            "从最后一项到第一项生成新数组，保留输入数组。", "逆序 倒序 reverse array", [arrayOut], array);
        yield return new(NodeKind.ArraySlice, "array_slice", "截取数组", Category, "SLICE",
            "从指定索引起取若干个。起点越过末尾时返回空数组。", "切片 数组范围 slice subarray",
            [arrayOut], array, new ValueInput("start", "开始索引", PinKind.Integer, "0", Number: new("start", "开始索引", PinKind.Integer, 0, LowerBound: 0)),
            new ValueInput("count", "数量", PinKind.Integer, "1", Number: new("count", "数量", PinKind.Integer, 1, LowerBound: 0)));
        yield return new(NodeKind.ArrayClear, "array_clear", "清空数组", Category, "CLEAR",
            "返回同类型空数组。连接「设置变量」才能清空变量。", "清除 数组清空 clear empty array", [arrayOut], array);
        var other = array with { Name = "other", Label = "数组 B" };
        yield return new(NodeKind.SelectArray, "select_array", "选择数组", "逻辑/选择", "?:",
            "条件为真取 A，否则取 B。只读取选中的数组。两侧元素类型相同。", "选择数组 select array 条件 二选一",
            [arrayOut], new("condition", "条件", PinKind.Boolean, "True"), array with { Label = "真 · A" }, other with { Label = "假 · B" });
        yield return new(NodeKind.ArrayAddUnique, "array_add_unique", "不重复添加", Category, "ADD UNIQUE",
            "已有相同元素时返回原数组和原索引，否则追加到新数组并返回新索引。", "添加唯一元素 去重 add unique array",
            [arrayOut,position,Out("added","新增",PinKind.Boolean)], array, item);
        yield return new(NodeKind.ArrayRemoveItem, "array_remove_item", "按值移除", Category, "REMOVE",
            "移除全部相等元素，返回新数组和移除数量。不修改输入。", "按值删除 移除元素 remove item array",
            [arrayOut,Out("removed","移除数",PinKind.Integer)], array, item);
        yield return new(NodeKind.ArraySwap, "array_swap", "交换数组元素", Category, "SWAP",
            "交换两个索引处的元素，越界返回原数组和 False。", "交换位置 swap array",
            [arrayOut,valid], array, index with { Label = "索引 A" },
            new("second", "索引 B", PinKind.Integer, "1", Number:new("second","索引 B",PinKind.Integer,1)));
        yield return new(NodeKind.ArrayShuffle, "array_shuffle", "打乱数组", Category, "SHUFFLE",
            "随机重排副本。勾选固定种子后，每次运行产生相同序列。", "洗牌 shuffle array 随机排列",
            [arrayOut], array, new("seeded","固定种子",PinKind.Boolean,"False"),
            new("seed","种子",PinKind.Integer,"42",Number:new("seed","种子",PinKind.Integer,42)));
        yield return new(NodeKind.ArraySort, "array_sort", "数组排序", Category, "SORT",
            "数值按大小、文本按字符序、坐标与矩形按 X/Y 再按宽高、颜色按 RGB、日期按时间排序。返回新数组。", "升序 降序 sort array",
            [arrayOut], array, new("descending","降序",PinKind.Boolean,"False"));
        yield return new(NodeKind.ArrayUnique, "array_unique", "数组去重", Category, "UNIQUE",
            "保留每个元素首次出现的位置和原有顺序，返回新数组。文本区分大小写。", "distinct unique array", [arrayOut], array);
        yield return new(NodeKind.ArrayEqual, "array_equal", "数组相等", Category, "==",
            "类型、长度、内容和顺序都一致时为真，文本区分大小写。", "数组等于 == identical array equal",
            [Out("value","结果",PinKind.Boolean)], array with { Label = "数组 A" }, other);
    }
}
