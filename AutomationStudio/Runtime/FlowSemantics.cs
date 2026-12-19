using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

internal enum FlowSignal { Normal, Break, Continue, Return, JumpReturn, Waiting }

internal readonly record struct FlowMemory(bool Closed = false, int Times = 0, bool NextIsB = false, uint Used = 0);
internal readonly record struct GateResult(FlowMemory Memory, string? Pin, string Message, int? Index = null);

// Pure transitions. The executor supplies one actual input/choice; the checker
// explores the same transitions for each possible value without executing IO.
internal static class FlowSemantics
{
    internal const int MaxChainSteps = 10000;
    internal const string Out = "exec_out";
    internal const string Body = "exec_loop_body";
    internal const string Completed = "exec_completed";
    internal static string Branch(bool condition) => condition ? "exec_true" : "exec_false";
    internal static string Wait(bool matched) => matched ? Out : "exec_timeout";
    internal static string Condition(NodeKind kind) => kind == NodeKind.WhileLoop ? "condition" : "end_condition";
    internal static FlowSignal Signal(NodeKind action) => action switch
    {
        NodeKind.LoopBreak => FlowSignal.Break,
        NodeKind.LoopContinue => FlowSignal.Continue,
        NodeKind.FunctionReturn => FlowSignal.Return,
        _ => FlowSignal.Normal
    };

    // Each frame consumes only its own signal. In particular, neither a
    // sequence nor an intervening loop may consume a return to the source ToDo.
    internal static bool EndsLoop(FlowSignal signal) =>
        signal is FlowSignal.Break or FlowSignal.Return or FlowSignal.JumpReturn;
    internal static FlowSignal LeaveLoop(FlowSignal signal) =>
        signal is FlowSignal.Break or FlowSignal.Continue ? FlowSignal.Normal : signal;
    internal static FlowSignal LeaveJump(FlowSignal signal) =>
        signal == FlowSignal.JumpReturn ? FlowSignal.Normal : signal;
    internal static bool MayBlock(NodeKind kind) => kind is NodeKind.ShowMessage or NodeKind.WaitUntil ||
        WaitInputs.IsWait(kind);

    // Used by both the executor and the failure-edge interpreter. A checked
    // increment can fail *after* earlier gates have already advanced.
    internal static object Step(NodeKind kind, VariableBinding binding, object old)
    {
        int delta = kind == NodeKind.Increment ? 1 : -1;
        if (binding.Type == PinKind.Integer) return checked((int)(long)old + delta);
        double next = (double)old + delta;
        if (!double.IsFinite(next) || next == (double)old)
            throw new FormatException($"变量「{binding.Name}」超出可逐一递增或递减的浮点范围。");
        return next;
    }

    internal static bool IsUnlimited(GraphRuntimeNode n) => n.NodeKind switch
    {
        NodeKind.ScrollWheel => n.ScrollDuration == 0 && n.ScrollAction is ScrollWheelAction.ScrollForward or ScrollWheelAction.ScrollBackward,
        NodeKind.Keyboard or NodeKind.MouseClick or NodeKind.KeyChord => n.TriggerCount == 0,
        _ => false
    };

    // A missing connection means that the current chain has finished. Only
    // an ordered sequence or a fork skips unconnected child ports entirely.
    internal static GraphRuntimeConnection? Edge(GraphExecutionPlan plan, string node, string pin) =>
        plan.Index.GetExecutionConnection(node, pin);

    internal static IEnumerable<(int Index, string Pin)> Sequence(GraphExecutionPlan plan, GraphRuntimeNode node, int count)
    {
        for (int i = 0; i < count; i++)
        {
            string pin = FlowSpec.Path(i);
            if (Edge(plan, node.Id, pin) != null) yield return (i, pin);
        }
    }

    internal static IEnumerable<int> Workers(GraphExecutionPlan plan, GraphRuntimeNode node)
    {
        int count = Math.Max(MultiThreadNodeViewModel.MinimumThreadOutputCount, node.ThreadOutputCount);
        for (int i = 1; i <= count; i++)
            if (Edge(plan, node.Id, MultiThreadNodeViewModel.ThreadOutputPinName(i)) != null) yield return i;
    }
}

internal readonly record struct GateRule(NodeKind Kind, bool Closed, int Paths, int Start, bool Random, bool Loop)
{
    internal static GateRule Read(NodeKind kind, int paths, Func<string, string> literal)
    {
        bool Flag(string key) => bool.Parse(literal(key));
        return kind == NodeKind.MultiGate
            ? new(kind, false, paths, int.Parse(literal("start"), System.Globalization.CultureInfo.InvariantCulture),
                Flag("random"), Flag("loop"))
            : new(kind, kind is NodeKind.DoOnce or NodeKind.Gate && Flag("closed"), 0, 0, false, false);
    }

    internal FlowMemory Initial => new(Closed);
    internal int Choices(FlowMemory state, string entry)
    {
        if (!Random || entry == "exec_reset") return 1;
        int used = state.Times;
        if (used == Paths && !Loop) return 1;
        if (used == Paths) used = 0;
        return used == 0 && Start >= 0 ? 1 : Paths - used;
    }

    internal GateResult Advance(FlowMemory state, string entry, int limit, int choice = 0)
    {
        if (entry == "exec_reset") return new(default, null, "已重置");
        switch (Kind)
        {
            case NodeKind.DoOnce:
                return state.Closed ? new(state, null, "已关闭，等待重置") :
                    new(state with { Closed = true }, FlowSemantics.Out, "首次通过");
            case NodeKind.DoN:
                return state.Times >= limit ? new(state, null, $"已达上限 {limit}") :
                    new(state with { Times = state.Times + 1 }, FlowSemantics.Out, $"通过 {state.Times + 1} / {limit}");
            case NodeKind.FlipFlop:
                bool isA = !state.NextIsB;
                return new(state with { NextIsB = isA }, isA ? "exec_a" : "exec_b", isA ? "A" : "B");
            case NodeKind.Gate:
                if (entry == "exec_in")
                    return state.Closed ? new(state, null, "门已关闭") : new(state, FlowSemantics.Out, "已通过");
                bool closed = entry switch
                {
                    "exec_open" => false,
                    "exec_close" => true,
                    "exec_toggle" => !state.Closed,
                    _ => throw new FormatException("未知门控入口。")
                };
                return new(new(closed), null, closed ? "已关闭" : "已打开");
            case NodeKind.MultiGate:
                if (state.Times == Paths)
                {
                    if (!Loop) return new(state, null, "已用完所有出口");
                    state = default;
                }
                int index = (Math.Max(Start, 0) + state.Times) % Paths;
                if (Random && (Start < 0 || state.Times != 0))
                {
                    for (index = 0; index < Paths; index++)
                        if ((state.Used & (1u << index)) == 0 && choice-- == 0) break;
                }
                var next = state with { Times = state.Times + 1, Used = state.Used | (1u << index) };
                return new(next, FlowSpec.Path(index), $"出口 {index}", index);
            default:
                throw new FormatException("未知流程节点。");
        }
    }
}
