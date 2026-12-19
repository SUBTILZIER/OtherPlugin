using System.Diagnostics;
using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

// Not an output: throwing away a previous iteration's values must not reopen a
// DoOnce gate. Each graph invocation and each parallel path owns its gates.
internal sealed class FlowMemory
{
    internal bool Closed;
    internal int Times;
    internal bool NextIsB;
    internal uint Used;
}

public sealed partial class GraphRuntimeExecutor
{
    private static NodeExecutionResult StepVariable(GraphRuntimeNode node, RuntimeContext context)
    {
        if (node.Variable is not { Type: PinKind.Float or PinKind.Integer } binding)
            return NodeExecutionResult.Fatal("自增和自减需要整数或浮点变量。");
        try
        {
            int step = node.NodeKind == NodeKind.Increment ? 1 : -1;
            var old = context.Variables.Read(binding);
            object updated;
            if (binding.Type == PinKind.Integer)
                updated = checked((int)(long)old + step);
            else
            {
                var d = (double)old + step;
                if (!double.IsFinite(d) || d == (double)old)
                    return NodeExecutionResult.Fatal($"变量「{binding.Name}」超出可逐一递增或递减的浮点范围。");
                updated = d;
            }
            var value = context.Variables.Write(binding, updated);
            context.Set(node.Id, "value", value);
            return NodeExecutionResult.Ok($"{binding.Name}：{RuntimeContext.FormatValue(old)} → {RuntimeContext.FormatValue(value)}");
        }
        catch (OverflowException) { return NodeExecutionResult.Fatal($"变量「{binding.Name}」超出 32 位整数范围，未写入。"); }
        catch (FormatException e) { return NodeExecutionResult.Fatal(e.Message); }
    }

    private NodeExecutionResult ExecuteFlow(GraphExecutionPlan plan, GraphRuntimeNode node, FlowSpec spec, string entry,
        RuntimeContext context, string directory, RuntimeAssetLibrary assets, RuntimeExecutionState state, CancellationToken token)
    {
        try
        {
            if (spec.Validate(plan, node) is { } problem) return NodeExecutionResult.Fatal($"「{node.Title}」{problem}");
            int paths = spec.Count(node.ValueInputs);
            string Literal(string name)
            {
                // Connected inputs do not consume a stale local draft even if
                // the original file was edited by hand.
                if (plan.Index.HasInputConnection(node.Id, name) &&
                    spec.Settings.FirstOrDefault(f => f.Wired && f.Name == name) is { } connected)
                    return connected.Initial;
                return node.ValueInputs?.GetValueOrDefault(name) ?? spec.Fields(paths).First(f => f.Name == name).Initial;
            }
            int Number(string name) => int.Parse(Literal(name), CultureInfo.InvariantCulture);
            bool Flag(string name) => bool.Parse(Literal(name));
            var kind = node.NodeKind;
            if (kind == NodeKind.Sequence)
                return ExecuteSequence(plan, node, paths, context, directory, assets, state, token);
            if (kind == NodeKind.WaitUntil)
                return WaitUntil(plan, node, context, Flag("condition"), Number(WaitInputs.Timeout), Number(WaitInputs.Interval), token);

            if (spec.IsSwitch)
            {
                bool integer = kind == NodeKind.SwitchInteger;
                int choice = integer ? NumericEvaluator.ReadWhole(plan, node, context, "selection", Number("selection"), int.MinValue) : 0;
                string text = integer ? choice.ToString(CultureInfo.InvariantCulture) : Literal("selection");
                if (!integer && context.TryResolveStringInput(plan, node, "selection", out string read, out _)) text = read;
                else if (!integer && plan.Index.HasInputConnection(node.Id, "selection"))
                    return NodeExecutionResult.Fatal($"「{node.Title}」选择值已连接，但上游没有输出。");
                var match = spec.Match(paths, Literal, integer ? choice : null, text);
                string label = match.Index is int index ? $"匹配 {index + 1}" : "默认";
                return NodeExecutionResult.Ok($"{label}：{DebugValues.Preview(text)}", match.Pin);
            }

            if (!context.FlowStates.TryGetValue(node.Id, out var gate))
            {
                gate = new FlowMemory { Closed = kind is NodeKind.DoOnce or NodeKind.Gate && Flag("closed") };
                context.FlowStates.Add(node.Id, gate);
            }
            if (entry == "exec_reset")
            {
                context.FlowStates[node.Id] = new FlowMemory();
                return NodeExecutionResult.Ok("已重置", null);
            }
            switch (kind)
            {
                case NodeKind.DoOnce:
                    if (gate.Closed) return NodeExecutionResult.Ok("已关闭，等待重置", null);
                    gate.Closed = true;
                    return NodeExecutionResult.Ok("首次通过");
                case NodeKind.DoN:
                    int n = NumericEvaluator.ReadWhole(plan, node, context, "limit", Number("limit"), 0);
                    if (gate.Times >= n) return NodeExecutionResult.Ok($"已达上限 {n}", null);
                    context.Set(node.Id, "count", ++gate.Times);
                    return NodeExecutionResult.Ok($"通过 {gate.Times} / {n}");
                case NodeKind.FlipFlop:
                    bool isA = !gate.NextIsB;
                    gate.NextIsB = isA;
                    context.Set(node.Id, "is_a", isA);
                    return NodeExecutionResult.Ok(isA ? "A" : "B", isA ? "exec_a" : "exec_b");
                case NodeKind.Gate:
                    if (entry == "exec_in") return gate.Closed
                        ? NodeExecutionResult.Ok("门已关闭", null) : NodeExecutionResult.Ok("已通过");
                    gate.Closed = entry switch
                    {
                        "exec_open" => false,
                        "exec_close" => true,
                        "exec_toggle" => !gate.Closed,
                        _ => throw new FormatException("未知门控入口。")
                    };
                    return NodeExecutionResult.Ok(gate.Closed ? "已关闭" : "已打开", null);
                case NodeKind.MultiGate:
                    return NextPath(node, context, gate, paths, Number("start"), Flag("random"), Flag("loop"));
                default:
                    return NodeExecutionResult.Fatal("未知流程节点。");
            }
        }
        catch (FormatException e) { return NodeExecutionResult.Fatal($"「{node.Title}」{e.Message}"); }
        catch (OverflowException) { return NodeExecutionResult.Fatal($"「{node.Title}」整数参数越界。"); }
    }

    private NodeExecutionResult ExecuteSequence(GraphExecutionPlan plan, GraphRuntimeNode node, int paths,
        RuntimeContext context, string directory, RuntimeAssetLibrary assets, RuntimeExecutionState state, CancellationToken token)
    {
        if (context.ActiveSequences.Count >= 64 || !context.ActiveSequences.Add(node.Id))
            return NodeExecutionResult.Fatal("顺序执行重复进入或嵌套超过 64 层，请勿将步骤接回同一节点。");
        try
        {
            int executed = 0;
            for (int i = 0; i < paths; i++)
            {
                token.ThrowIfCancellationRequested();
                string key = FlowSpec.Path(i);
                if (plan.Index.GetExecutionConnection(node.Id, key) is null) continue;
                var body = ExecuteChain(plan, node.Id, key, context, directory, assets, state, token, out _);
                if (!body.ContinueExecution) return NodeExecutionResult.Fatal(body.Message);
                executed++;
                if (context.LoopSignal != null || context.Returned)
                    return NodeExecutionResult.Ok($"第 {i + 1} 路提前结束", null);
            }
            return NodeExecutionResult.Ok($"依次执行 {executed} 路");
        }
        finally { context.ActiveSequences.Remove(node.Id); }
    }

    private static NodeExecutionResult NextPath(GraphRuntimeNode node, RuntimeContext context,
        FlowMemory gate, int paths, int start, bool random, bool loop)
    {
        if (gate.Times == paths)
        {
            if (!loop) return NodeExecutionResult.Ok("已用完所有出口", null);
            gate.Times = 0;
            gate.Used = 0;
        }
        int index;
        if (!random || (start >= 0 && gate.Times == 0))
            index = (Math.Max(start, 0) + gate.Times) % paths;
        else
        {
            int skip = Random.Shared.Next(paths - gate.Times);
            index = 0;
            for (; index < paths; index++)
                if ((gate.Used & (1u << index)) == 0 && skip-- == 0) break;
        }
        gate.Times++;
        gate.Used |= 1u << index;
        context.Set(node.Id, "index", index);
        return NodeExecutionResult.Ok($"出口 {index}", FlowSpec.Path(index));
    }

    private static NodeExecutionResult WaitUntil(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context,
        bool fallback, int defaultTimeout, int defaultInterval, CancellationToken token)
    {
        int timeout = NumericEvaluator.ReadWhole(plan, node, context, WaitInputs.Timeout, defaultTimeout, 0);
        int interval = NumericEvaluator.ReadWhole(plan, node, context, WaitInputs.Interval, defaultInterval, 10);
        if (timeout == 0 && !fallback && !plan.Index.HasInputConnection(node.Id, "condition"))
            return NodeExecutionResult.Fatal("无限等待需要连接可变化的条件。");
        var timer = Stopwatch.StartNew();
        int attempts = 0;
        bool matched;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (attempts > 0) context.BeginDataEvaluation(freshPoll: true);
            matched = context.ReadBoolean(plan, node, "condition", fallback);
            attempts++;
            if (matched || timeout > 0 && timer.ElapsedMilliseconds >= timeout) break;
            int sleep = timeout == 0 ? interval : (int)Math.Clamp(timeout - timer.ElapsedMilliseconds, 0, interval);
            CancellationWait.WaitOrThrow(sleep, token);
        }
        context.Set(node.Id, "result", matched);
        context.Set(node.Id, WaitInputs.Elapsed, timer.Elapsed.TotalMilliseconds);
        return NodeExecutionResult.Ok($"{(matched ? "条件成立" : "已超时")} · 检查 {attempts} 次", matched ? "exec_out" : "exec_timeout");
    }
}
