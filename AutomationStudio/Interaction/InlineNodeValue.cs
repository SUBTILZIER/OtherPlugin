using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Interaction;

/// <summary>Only scalar values with an unambiguous editor can be changed on the canvas.</summary>
internal static class InlineNodeValue
{
    public static string? Read(NodeBaseViewModel node) => node switch
    {
        DelayNodeViewModel delay => delay.DelayMs.ToString(),
        ForLoopNodeViewModel loop => loop.LoopCount.ToString(),
        FindImageNodeViewModel find => find.SimilarityThresholdPercent.ToString(),
        IfNodeViewModel branch when !Connected(branch, "condition") => branch.ConditionValue.ToString(),
        PrintLogNodeViewModel log when !Connected(log, "message") && !log.Message.Contains('\n') => log.Message,
        _ => null,
    };

    public static string Hint(NodeBaseViewModel node) => node switch
    {
        DelayNodeViewModel => "双击修改延迟（毫秒）",
        ForLoopNodeViewModel => "双击修改循环次数",
        FindImageNodeViewModel => "双击修改相似度阈值（%）",
        IfNodeViewModel branch when !Connected(branch, "condition") => "双击切换 True / False",
        PrintLogNodeViewModel log when Read(log) is not null => "双击编辑日志内容",
        _ => node.Description,
    };

    public static string? Apply(NodeBaseViewModel node, string text)
    {
        if (Read(node) is null) return "此值由上游节点提供，或需要在属性面板中编辑。";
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
