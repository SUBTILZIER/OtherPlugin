using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.GraphCore;

internal static class IterationCatalog
{
    internal const int Maximum = 1_000_000;
    internal const string ConditionExit = "condition_exit";
    internal static readonly PinDefinition ExitPin =
        new(ConditionExit, "条件退出", PinKind.Boolean, PinDirection.Output);

    internal static IReadOnlyList<NumberInput> RangeInputs { get; } =
    [
        new("first_index", "开始索引", PinKind.Integer, 0),
        new("last_index", "结束索引", PinKind.Integer, 4),
        new("step", "步长", PinKind.Integer, 1)
    ];

    internal static bool IsLoop(NodeKind kind) => kind is NodeKind.ForRange or NodeKind.ForEachLoop
        or NodeKind.ForLoop or NodeKind.WhileLoop;
    internal static bool IsControl(NodeKind kind) => kind is NodeKind.ForRange or NodeKind.ForEachLoop
        or NodeKind.LoopBreak or NodeKind.LoopContinue;

    internal static string Description(NodeKind kind) => kind switch
    {
        NodeKind.ForRange => "从开始索引到结束索引，包含端点。倒序用负步长；方向相反执行 0 次。",
        NodeKind.ForEachLoop => "按顺序遍历进入时的数组快照，索引从 0 开始。空数组直接完成。",
        NodeKind.LoopBreak => "跳出当前最内层循环，从它的「完成」引脚继续。",
        NodeKind.LoopContinue => "跳过本轮余下操作，进入最内层循环的下一轮。",
        NodeKind.ForLoop => "从 0 起按次数执行。如需指定开始、结束与步长，使用「For 范围循环」。",
        _ => ""
    };

    internal static string[] Tags(NodeKind kind) => kind switch
    {
        NodeKind.ForRange => ["范围循环", "for循环", "索引循环", "循环范围", "起始索引", "范围遍历", "倒序", "for", "loop", "forloop", "forrange", "start", "first", "index", "end", "last", "step"],
        NodeKind.ForEachLoop => ["遍历数组", "循环数组", "数组循环", "逐项", "迭代", "foreach", "for", "each", "loop", "foreachloop", "array"],
        NodeKind.LoopBreak => ["退出循环", "终止循环", "break", "loop"],
        NodeKind.LoopContinue => ["继续循环", "下一次", "continue", "loop"],
        NodeKind.ForLoop => ["次数循环", "计次循环", "for", "loop", "forloop"],
        _ => []
    };

    internal static IReadOnlyList<PinDefinition> Pins(NodeKind kind, PinKind array = PinKind.StringArray)
    {
        var pins = new List<PinDefinition> { new("exec_in", "", PinKind.Execution, PinDirection.Input) };
        if (kind is NodeKind.LoopBreak or NodeKind.LoopContinue) return pins;
        if (kind == NodeKind.ForRange)
            pins.AddRange(RangeInputs.Select(x => new PinDefinition(x.Name, x.Label, PinKind.Integer, PinDirection.Input)));
        else pins.Add(new("items", "数组", array, PinDirection.Input));
        pins.Add(new("end_condition", "结束条件", PinKind.Boolean, PinDirection.Input));
        pins.Add(new("exec_loop_body", "循环体", PinKind.Execution, PinDirection.Output));
        if (kind == NodeKind.ForEachLoop)
            pins.Add(new("item", "当前元素", ArrayKinds.Element(array), PinDirection.Output));
        pins.Add(new("index", "索引", PinKind.Integer, PinDirection.Output));
        pins.Add(new("exec_completed", "完成", PinKind.Execution, PinDirection.Output));
        pins.Add(new("count", "执行次数", PinKind.Integer, PinDirection.Output));
        pins.Add(ExitPin);
        return pins;
    }

    // Compute the trip count in Int64 before entering the loop. In particular
    // Int32.MinValue step and single-iteration Int32.MaxValue must not wrap.
    internal static long Count(int first, int last, int step)
    {
        if (step == 0) throw new FormatException("步长不能为 0。正数递增，负数递减。");
        if (step > 0 ? first > last : first < last) return 0;
        return 1 + Math.Abs((long)last - first) / Math.Abs((long)step);
    }
}
