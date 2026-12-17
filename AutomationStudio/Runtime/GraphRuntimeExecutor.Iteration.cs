using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;

namespace AutomationStudioWpf.Runtime;

public sealed partial class GraphRuntimeExecutor
{
    // Loop signals belong to a single chain, not the shared execution state.
    // Child calls and parallel branches have their own context and cannot
    // accidentally break an enclosing caller's loop.
    private NodeExecutionResult ExecuteLoop(GraphExecutionPlan plan, GraphRuntimeNode node,
        RuntimeContext context, string directory, RuntimeAssetLibrary assets, RuntimeExecutionState state,
        CancellationToken ct)
    {
        if (context.ActiveLoops.Count >= 64 || !context.ActiveLoops.Add(node.Id))
            return NodeExecutionResult.Fatal($"「{node.Title}」重复进入或循环嵌套过深。循环体结束后会自动进入下一轮，请勿回连循环入口。");
        context.EnterLoop(node.Id);
        try
        {
            return node.NodeKind switch
            {
                NodeKind.ForLoop => ExecuteForLoopNode(plan, node, context, directory, assets, state, ct),
                NodeKind.WhileLoop => ExecuteWhileLoopNode(plan, node, context, directory, assets, state, ct),
                _ => ExecuteIndexedLoop(plan, node, context, directory, assets, state, ct)
            };
        }
        catch (FormatException e) { return NodeExecutionResult.Fatal($"「{node.Title}」{e.Message}"); }
        finally
        {
            context.LeaveLoop();
            context.ActiveLoops.Remove(node.Id);
            context.LoopSignal = null;
        }
    }

    private static bool ShouldExitLoop(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context,
        int index, int? previousIndex, object? element = null, object? previousElement = null)
    {
        string pin = node.NodeKind == NodeKind.WhileLoop ? "condition" : "end_condition";
        context.PrepareIteration(plan.Index.HasInputConnection(node.Id, pin));
        context.Set(node.Id, "index", index);
        if (element != null) context.Set(node.Id, "item", element);
        bool exit = context.ReadBoolean(plan, node, pin, node.ConditionValue);
        context.FinishCondition(exit);
        if (!exit) return false;
        // The test index was never executed. Expose only the last completed body.
        if (previousIndex.HasValue) context.Set(node.Id, "index", previousIndex.Value);
        else context.Remove(node.Id, "index");
        if (previousElement != null) context.Set(node.Id, "item", previousElement);
        else context.Remove(node.Id, "item");
        return true;
    }

    private static NodeExecutionResult SignalLoop(GraphRuntimeNode node, RuntimeContext context)
    {
        if (context.ActiveLoops.Count == 0)
            return NodeExecutionResult.Fatal($"「{node.Title}」需要放在同一图表的循环体内。");
        context.LoopSignal = node.NodeKind;
        return NodeExecutionResult.Ok(node.NodeKind == NodeKind.LoopBreak ? "跳出循环" : "跳过本轮", null);
    }

    private static bool ConsumeBreak(RuntimeContext context)
    {
        bool stop = context.LoopSignal == NodeKind.LoopBreak;
        context.LoopSignal = null;
        return stop;
    }

    private static (ArrayValue? Values, int First, int Step, int Count) ResolveLoop(
        GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        ArrayValue? array = null;
        int first = 0, step = 1, count;
        // Read all entry arguments once, in the same data evaluation. A body
        // that writes to the source variable does not mutate the enumeration.
        if (node.NodeKind == NodeKind.ForRange)
        {
            int Bound(NumberInput input) => NumericEvaluator.ReadWhole(plan, node, context, input.Name,
                (int)(node.NumericInputs?.GetValueOrDefault(input.Name, input.Initial) ?? input.Initial), int.MinValue);
            first = Bound(IterationCatalog.RangeInputs[0]);
            int last = Bound(IterationCatalog.RangeInputs[1]);
            step = Bound(IterationCatalog.RangeInputs[2]);
            long length = IterationCatalog.Count(first, last, step);
            if (length > IterationCatalog.Maximum)
                throw new FormatException($"范围包含 {length} 项，超过单次范围循环上限 {IterationCatalog.Maximum}。");
            count = (int)length;
        }
        else
        {
            var kind = node.ArrayKind ?? PinKind.StringArray;
            if (context.TryResolveInputRaw(plan, node, "items", out var raw, out bool wired))
                array = ArrayValue.Require(kind, raw);
            else if (wired)
                throw new FormatException("遍历数组的输入已连接，但上游没有提供数组。");
            else
                array = context.ArrayLiteral(kind, node.ValueInputs?.GetValueOrDefault("items") ?? "[]");
            count = array.Count;
        }

        return (array, first, step, count);
    }

    internal static string PreviewLoop(GraphExecutionPlan plan, string id, CancellationToken token)
    {
        if (plan.Index.GetNode(id) is not { NodeKind: NodeKind.ForEachLoop or NodeKind.ForRange } node)
            throw new InvalidOperationException("请选择范围循环或遍历数组节点。");
        using var context = CreateRuntimeContext();
        bool defaults = false;
        foreach (var input in plan.Index.GetNonExecutionInputs(node.Id))
        {
            if (input.TargetPinName == "end_condition") continue;
            PreviewRoot(plan, input.SourceNodeId, token, context, out bool initial);
            defaults |= initial;
        }
        context.BeginDataEvaluation();
        var (array, first, step, count) = ResolveLoop(plan, node, context);
        bool condition = plan.Index.HasInputConnection(id, "end_condition");
        if (!condition && node.ConditionValue) return "结束条件为真，执行 0 次。";
        if (count == 0) return "0 次 · 直接进入「完成」";
        string summary = (defaults ? "按初始值 · " : "") + (condition ? "最多 " : "") + count + " 次";
        var sample = Enumerable.Range(0, Math.Min(count, array is null ? 7 : 4))
            .Select(i => array is null ? (first + (long)i * step).ToString() : $"[{i}] {DebugValues.Preview(array[i])}");
        string line = string.Join(array is null ? " → " : "　", sample);
        if (array is null && count > 7) line += " → … → " + (first + (count - 1L) * step);
        if (array is not null && count > 4) line += " …";
        return summary + "\n" + line;
    }

    private NodeExecutionResult ExecuteIndexedLoop(GraphExecutionPlan plan, GraphRuntimeNode node,
        RuntimeContext context, string directory, RuntimeAssetLibrary assets, RuntimeExecutionState state,
        CancellationToken ct)
    {
        var (array, first, step, count) = ResolveLoop(plan, node, context);
        int completed = 0;
        bool interrupted = false;
        context.Set(node.Id, "count", 0);
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            int index = (int)(first + (long)i * step);
            if (ShouldExitLoop(plan, node, context, index, i == 0 ? null : (int)(index - (long)step),
                    array?[i], i == 0 ? null : array?[i - 1]))
            {
                interrupted = true;
                break;
            }

            context.Set(node.Id, "count", ++completed);
            var body = ExecuteChain(plan, node.Id, "exec_loop_body", context, directory, assets, state, ct, out _);
            if (!body.ContinueExecution) return NodeExecutionResult.Fatal(body.Message);
            if (ConsumeBreak(context)) { interrupted = true; break; }
        }
        return NodeExecutionResult.Ok($"{(interrupted ? "提前结束" : "循环完成")}：{completed} 次", "exec_completed");
    }
}
