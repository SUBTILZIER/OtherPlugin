using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.GraphCore;

/// <summary>The menu, compact card, live expression and evaluator share the same
/// operator identity. "compare" from older files deliberately isn't an alias.</summary>
internal sealed record BlueprintOperator(NodeKind Kind, PinKind Type, string Key, string Name,
    string Symbol, string Keywords, bool IgnoreCase = false)
{
    internal const string Group = "逻辑/比较";
    internal string TypeLabel => Type switch
    {
        PinKind.String => "字符串",
        PinKind.Float => "浮点",
        _ => VariableBinding.TypeLabel(Type)
    };
    internal string Title => TypeLabel + Name + (IgnoreCase ? "（忽略大小写）" : "") + "  " + Symbol;
    internal string Aliases => $"{Symbol} {Name} {Keywords} {Type} compare 比较 判断 " +
        (Type == PinKind.String ? $"文本{Name} 字符串{Name} string " + (Symbol == "==" ? "文本等于 字符串等于" : "文本不等于 字符串不等于") : "");
    internal string Hint => $"比较两个{TypeLabel}。A {Symbol} B 时输出 True，否则输出 False。" + (Type switch
    {
        PinKind.Float when Symbol is "==" or "!=" => "精确比较；存在舍入误差时使用「近似相等」。",
        PinKind.String => (IgnoreCase ? "忽略大小写。" : "区分大小写。") + "保留前导零、空格和换行，不解析为数字。",
        _ => "输出可直接连接分支的判断条件。",
    });

    internal bool Test(int ordering) => Symbol switch
    {
        ">" => ordering > 0,
        ">=" => ordering >= 0,
        "<" => ordering < 0,
        "<=" => ordering <= 0,
        "==" => ordering == 0,
        "!=" => ordering != 0,
        _ => throw new InvalidOperationException(Symbol)
    };

    private static IEnumerable<BlueprintOperator> Create()
    {
        foreach (var (type, key, gt, ge, lt, le, eq, ne) in new[]
        {
            (PinKind.Integer, "integer", NodeKind.IntegerGreater, NodeKind.IntegerGreaterEqual,
                NodeKind.IntegerLess, NodeKind.IntegerLessEqual, NodeKind.IntegerEqual, NodeKind.IntegerNotEqual),
            (PinKind.Float, "float", NodeKind.FloatGreater, NodeKind.FloatGreaterEqual,
                NodeKind.FloatLess, NodeKind.FloatLessEqual, NodeKind.FloatEqual, NodeKind.FloatNotEqual),
        })
        {
            yield return new(gt, type, key + "_greater", "大于", ">", "greater greaterthan gt 超过");
            yield return new(ge, type, key + "_greater_equal", "大于等于", ">=", "≥ greaterequal gte ge 不小于 大于或等于 至少");
            yield return new(lt, type, key + "_less", "小于", "<", "less lessthan lt 低于");
            yield return new(le, type, key + "_less_equal", "小于等于", "<=", "≤ lessequal lte le 不大于 小于或等于 至多");
            yield return Equal(eq, type, key);
            yield return NotEqual(ne, type, key);
        }
        yield return Equal(NodeKind.TextEqual, PinKind.String, "text");
        yield return NotEqual(NodeKind.TextNotEqual, PinKind.String, "text");
        yield return Equal(NodeKind.TextEqualIgnoreCase, PinKind.String, "text", true);
        yield return NotEqual(NodeKind.TextNotEqualIgnoreCase, PinKind.String, "text", true);
        yield return Equal(NodeKind.BooleanEqual, PinKind.Boolean, "boolean");
        yield return NotEqual(NodeKind.BooleanNotEqual, PinKind.Boolean, "boolean");

        static BlueprintOperator Equal(NodeKind kind, PinKind type, string key, bool fold = false) =>
            new(kind, type, key + "_equal" + (fold ? "_ignore_case" : ""), type == PinKind.String ? "相等" : "等于",
                "==", "= equal equals eq 等于 相等 " + (fold ? "ignorecase" : ""), fold);
        static BlueprintOperator NotEqual(NodeKind kind, PinKind type, string key, bool fold = false) =>
            new(kind, type, key + "_not_equal" + (fold ? "_ignore_case" : ""), type == PinKind.String ? "不相等" : "不等于",
                "!=", "≠ <> notequal ne 不等于 不相等 " + (fold ? "ignorecase" : ""), fold);
    }

    internal static readonly IReadOnlyDictionary<NodeKind, BlueprintOperator> All = Create().ToDictionary(x => x.Kind);
    internal static BlueprintOperator? Find(NodeKind kind) => All.GetValueOrDefault(kind);
}
