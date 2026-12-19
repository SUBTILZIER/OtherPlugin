using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

public sealed partial class GraphRuntimeExecutor
{
    private static NodeExecutionResult StepVariable(GraphRuntimeNode node, RuntimeContext context)
    {
        if (node.Variable is not { Type: PinKind.Float or PinKind.Integer } binding)
            return NodeExecutionResult.Fatal("自增和自减需要整数或浮点变量。");
        try
        {
            var old = context.Variables.Read(binding);
            object updated = FlowSemantics.Step(node.NodeKind, binding, old);
            var value = context.Variables.Write(binding, updated, node.Id);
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

            var rule = GateRule.Read(kind, paths, Literal);
            FlowMemory prior = context.FlowStates.GetValueOrDefault(node.Id, rule.Initial);
            int limit = kind == NodeKind.DoN && entry != "exec_reset"
                ? NumericEvaluator.ReadWhole(plan, node, context, "limit", Number("limit"), 0) : 0;
            int choices = rule.Choices(prior, entry);
            var result = rule.Advance(prior, entry, limit, choices > 1 ? Random.Shared.Next(choices) : 0);
            context.FlowStates[node.Id] = result.Memory;
            if (result.Pin != null)
            {
                if (kind == NodeKind.DoN) context.Set(node.Id, "count", result.Memory.Times);
                if (kind == NodeKind.FlipFlop) context.Set(node.Id, "is_a", result.Memory.NextIsB);
                if (result.Index is int selected) context.Set(node.Id, "index", selected);
            }
            return NodeExecutionResult.Ok(result.Message, result.Pin);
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
            foreach (var (i, key) in FlowSemantics.Sequence(plan, node, paths))
            {
                token.ThrowIfCancellationRequested();
                var body = ExecuteChain(plan, node.Id, key, context, directory, assets, state, token, out _);
                if (!body.ContinueExecution) return NodeExecutionResult.Fatal(body.Message);
                executed++;
                if (context.Signal != FlowSignal.Normal)
                    return NodeExecutionResult.Ok($"第 {i + 1} 路提前结束", null);
            }
            return NodeExecutionResult.Ok($"依次执行 {executed} 路");
        }
        finally { context.ActiveSequences.Remove(node.Id); }
    }

    private static NodeExecutionResult WaitUntil(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context,
        bool fallback, int defaultTimeout, int defaultInterval, CancellationToken token)
    {
        int timeout = NumericEvaluator.ReadWhole(plan, node, context, WaitInputs.Timeout, defaultTimeout, 0);
        int interval = NumericEvaluator.ReadWhole(plan, node, context, WaitInputs.Interval, defaultInterval, 10);
        if (timeout == 0 && !fallback && !plan.Index.HasInputConnection(node.Id, "condition"))
            return NodeExecutionResult.Fatal("无限等待需要连接可变化的条件。");
        var timer = new WaitDeadline(timeout);
        using var guard = context.Holds.WatchWait(node.Title);
        int attempts = 0;
        bool matched = false;
        while (!timer.Expired)
        {
            token.ThrowIfCancellationRequested();
            if (attempts > 0) context.BeginDataEvaluation(freshPoll: true);
            bool observed = context.ReadBoolean(plan, node, "condition", fallback);
            attempts++;
            token.ThrowIfCancellationRequested();
            if (timer.Expired) break;
            if (observed) { matched = true; break; }
            if (timeout == 0) guard?.Begin();
            int sleep = timer.Slice(interval);
            if (sleep <= 0) break;
            CancellationWait.WaitOrThrow(sleep, token);
        }
        token.ThrowIfCancellationRequested();
        context.Set(node.Id, "result", matched);
        context.Set(node.Id, WaitInputs.Elapsed, timer.ElapsedMilliseconds);
        return NodeExecutionResult.Ok($"{(matched ? "条件成立" : "已超时")} · 检查 {attempts} 次", FlowSemantics.Wait(matched));
    }
}
