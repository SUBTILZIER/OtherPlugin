using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

/// <summary>Only scalar values with an unambiguous editor can be changed on the canvas.</summary>
internal static class InlineNodeValue
{
    public static string? Read(NodeBaseViewModel node) => node switch
    {
        NumberNodeViewModel { IsLiteral: true } n => n.DefaultText("literal"),
        DelayNodeViewModel delay when !Connected(delay, "delay_ms") => delay.DelayMs.ToString(),
        ForLoopNodeViewModel loop when !Connected(loop, "loop_count") => loop.LoopCount.ToString(),
        FindImageNodeViewModel find when !Connected(find, GraphCore.WaitInputs.Threshold) => find.SimilarityThresholdPercent.ToString(),
        IfNodeViewModel branch when !Connected(branch, "condition") => branch.ConditionValue.ToString(),
        PrintLogNodeViewModel log when !Connected(log, "message") && !log.Message.Contains('\n') => log.Message,
        _ => null,
    };

    public static string Hint(NodeBaseViewModel node) => node switch
    {
        ValueToolNodeViewModel { IsFormat: true } => "双击编辑文本模板",
        ValueToolNodeViewModel tool => tool.Spec.Hint,
        NumberNodeViewModel { IsLiteral: true } => "双击编辑常量",
        NumberNodeViewModel math => math.Spec.Hint,
        DelayNodeViewModel d when !Connected(d, "delay_ms") => "双击修改延迟（毫秒）",
        ForLoopNodeViewModel f when !Connected(f, "loop_count") => "双击修改循环次数",
        FindImageNodeViewModel find when Connected(find, GraphCore.WaitInputs.Threshold) => "相似度阈值由上游节点提供",
        FindImageNodeViewModel => "双击修改相似度阈值（%）",
        IfNodeViewModel branch when !Connected(branch, "condition") => "双击切换 True / False",
        PrintLogNodeViewModel log when Read(log) is not null => "双击编辑日志内容",
        _ => node.Description,
    };

    public static string? Apply(NodeBaseViewModel node, string text)
    {
        if (Read(node) is null) return "此值由上游节点提供，或需要在属性面板中编辑。";
        if (node is NumberNodeViewModel { IsLiteral: true } literal)
            return Controls.NumericUpDown.TryParseFinite(text, out double number) && literal.TrySetDefault("literal", number)
                ? null : "数值格式或范围无效。";
        if (node is PrintLogNodeViewModel log)
        {
            log.Message = text;
            return null;
        }
        if (node is IfNodeViewModel branch && bool.TryParse(text, out bool condition))
        {
            branch.ConditionValue = condition;
            return null;
        }
        if (!int.TryParse(text, out int value)) return "请输入整数。";
        switch (node)
        {
            case DelayNodeViewModel delay when value >= 0: delay.DelayMs = value; break;
            case ForLoopNodeViewModel loop when value > 0: loop.LoopCount = value; break;
            case FindImageNodeViewModel find when value is >= 1 and <= 100: find.SimilarityThresholdPercent = value; break;
            case FindImageNodeViewModel: return "相似度范围为 1 到 100。";
            case DelayNodeViewModel: return "延迟必须大于或等于 0。";
            default: return "循环次数必须为正整数。";
        }
        return null;
    }

    private static bool Connected(NodeBaseViewModel node, string pin) => node.FindPin(pin)?.HasConnection == true;
}
