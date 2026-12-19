using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Runtime;

public sealed partial class GraphRuntimeExecutor
{
    private NodeExecutionResult ExecuteMultiThreadNode(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct)
    {
        if (FlowFrames.ParallelError(node, context.ParallelAncestors) is { } problem)
            return NodeExecutionResult.Fatal(problem);
        int threadCount = Math.Max(MultiThreadNodeViewModel.MinimumThreadOutputCount, node.ThreadOutputCount);
        var connectedBranches = FlowSemantics.Workers(plan, node)
            .Select(ordinal => new
            {
                PinName = MultiThreadNodeViewModel.ThreadOutputPinName(ordinal),
                Label = MultiThreadNodeViewModel.ThreadOutputPinLabel(ordinal),
            })
            .ToList();

        if (connectedBranches.Count == 0)
        {
            context.Set(node.Id, MultiThreadNodeViewModel.ResultPinName, true);
            Logger.Info($"多线程无连接分支：{NodeLogLabel(node)}，直接进入全部完成。");
            return NodeExecutionResult.Ok("多线程无连接分支。", MultiThreadNodeViewModel.CompletedPinName);
        }

        Logger.Info($"多线程开始：{NodeLogLabel(node)}，连接分支 {connectedBranches.Count}/{threadCount}。");
        using var branchCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationToken branchToken = branchCancellation.Token;
        IReadOnlyDictionary<string, object> baseline = context.SnapshotValues();
        using var pendingSamples = context.Samples.Stage();
        var branchHolds = context.Holds.BeginParallel(branchToken);
        // TryMergeChanges serializes writes to this private snapshot. Check
        // each final branch result immediately, but publish only after join.
        using var mergedContext = context.Fork(baseline);

        var tasks = connectedBranches
            .Select(branch =>
            {
                RuntimeContext branchContext = context.Fork(baseline, node.Id, branch.PinName, branchHolds.BeginParallel());
                branchContext.Samples.Inherit(pendingSamples);
                return Task.Run(() => ExecuteMultiThreadBranchWrapper(
                    plan,
                    node,
                    branch.PinName,
                    branch.Label,
                    branchContext,
                    mergedContext,
                    baseline,
                    baseDirectory,
                    assets,
                    state,
                    branchCancellation,
                    ct,
                    branchToken) with { Actions = branchContext.BranchActions!, Samples = branchContext.Samples }, CancellationToken.None);
            })
            .ToArray();

        Task.WaitAll(tasks);
        ExecutionBudget.Checkpoint(ct);

        // Every attempted draw advances its logical checkpoint. No sample
        // value is visible to the caller until outputs and holds also commit.
        context.Samples.Streams.Join(tasks.Select(t => t.Result.Samples!.Streams));

        // A failed join publishes none of its staged data. Invalidate older
        // outputs of every action actually attempted, even if it was also
        // executed before the fork. Untouched upstream inputs stay available.
        foreach (var task in tasks)
            context.BranchActions?.UnionWith(task.Result.Actions);

        NodeExecutionResult Fail(string message)
        {
            var attempted = tasks.SelectMany(t => t.Result.Actions).ToHashSet(StringComparer.Ordinal);
            context.InvalidateActions(attempted);
            Logger.Error(message);
            if (branchHolds.HasOutstanding)
            {
                try { _globalDeviceGate.Run(branchHolds, ct, () => branchHolds.Unwind(_adapters), cleanup: true); }
                catch (AggregateException error)
                {
                    // Never execute a recovery action under a potentially
                    // stuck modifier/button. The root scope also cleans up.
                    return NodeExecutionResult.Fatal($"{message}；并行分支释放输入失败：{error.Message}");
                }
            }
            return RouteMultiThreadFailure(plan, node, context, message);
        }

        MultiThreadBranchResult? failedBranch = tasks
            .Select(task => task.Result)
            .FirstOrDefault(result => result.Result is { ContinueExecution: false });
        if (failedBranch is not null)
        {
            string detail = failedBranch.Result!.Message;
            string message = failedBranch.Conflict ? detail : $"多线程分支失败：{NodeLogLabel(node)}：{detail}";
            return Fail(message);
        }

        if (tasks.Any(task => task.Result.IsCanceled))
        {
            string message = $"多线程执行失败：{NodeLogLabel(node)}：分支被意外取消。";
            return Fail(message);
        }

        IReadOnlyDictionary<string, object> mergedChanges = mergedContext.GetChangesSince(baseline);
        if (!context.TryMergeChanges(mergedChanges, baseline, out string parentConflictKey))
        {
            string message = BuildConflictMessage(plan, node, "合并", parentConflictKey);
            return Fail(message);
        }

        if (branchHolds.HasOutstanding)
            _globalDeviceGate.Run(branchHolds, ct, branchHolds.CommitToParent, cleanup: true);

        // A successful poll with the same arguments advances the caller.
        // A branch's private variable changes must not replace its sample.
        foreach (var task in tasks) task.Result.Samples?.CopyTo(pendingSamples);
        pendingSamples.Publish(context.Samples);
        context.Set(node.Id, MultiThreadNodeViewModel.ResultPinName, true);
        Logger.Info($"多线程全部完成：{NodeLogLabel(node)}。");
        return NodeExecutionResult.Ok("多线程全部完成。", MultiThreadNodeViewModel.CompletedPinName);
    }

    private MultiThreadBranchResult ExecuteMultiThreadBranchWrapper(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        string pinName,
        string label,
        RuntimeContext branchContext,
        RuntimeContext mergedContext,
        IReadOnlyDictionary<string, object> baseline,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState parentState,
        CancellationTokenSource branchCancellation,
        CancellationToken externalToken,
        CancellationToken branchToken)
    {
        try
        {
            GraphExecutionResult result = ExecuteMultiThreadBranch(
                plan,
                node,
                pinName,
                label,
                branchContext,
                baseDirectory,
                assets,
                parentState.CreateBranchState(),
                branchToken);

            if (!result.ContinueExecution)
            {
                branchCancellation.Cancel();
                return MultiThreadBranchResult.Failed(label, result);
            }

            branchToken.ThrowIfCancellationRequested();
            var changes = branchContext.GetChangesSince(baseline, plan);
            if (!mergedContext.TryMergeChanges(changes, baseline, out string conflictKey))
            {
                // Cancel outside the merge lock. The caller still awaits all
                // workers before unwinding held inputs and running recovery.
                branchCancellation.Cancel();
                return MultiThreadBranchResult.Failed(label,
                    GraphExecutionResult.Fatal(BuildConflictMessage(plan, node, label, conflictKey))) with { Conflict = true };
            }
            branchContext.Holds.CompleteBranch();
            return MultiThreadBranchResult.Completed(label, result);
        }
        catch (OperationCanceledException) when (branchToken.IsCancellationRequested)
        {
            return MultiThreadBranchResult.Canceled(label, externalToken.IsCancellationRequested);
        }
        catch (Exception ex)
        {
            branchCancellation.Cancel();
            string message = $"多线程 {NodeLogLabel(node)} / {label} 异常：{ex.Message}";
            Logger.Error(message);
            return MultiThreadBranchResult.Failed(label, GraphExecutionResult.Fatal(message));
        }
        finally
        {
            branchContext.Dispose();
        }
    }

    private NodeExecutionResult RouteMultiThreadFailure(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        string message)
    {
        context.Set(node.Id, MultiThreadNodeViewModel.ResultPinName, false);
        if (plan.Index.GetExecutionConnection(node.Id, MultiThreadNodeViewModel.FailedPinName) is not null)
            return NodeExecutionResult.HandledFailure(message, MultiThreadNodeViewModel.FailedPinName);

        return NodeExecutionResult.Fatal(message);
    }

    private static string BuildConflictMessage(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        string branchLabel,
        string conflictKey)
    {
        string outputLabel = FormatRuntimeOutputKey(plan, conflictKey);
        return $"多线程分支输出冲突：{NodeLogLabel(node)} / {branchLabel} 写入 {outputLabel}，但该输出已被其他分支写入不同值。";
    }

    private sealed record MultiThreadBranchResult(
        string Label,
        GraphExecutionResult? Result,
        bool IsCanceled,
        bool IsExternalCancellation,
        RandomSamples? Samples = null)
    {
        internal IReadOnlyCollection<string> Actions { get; init; } = [];
        internal bool Conflict { get; init; }

        public static MultiThreadBranchResult Completed(
            string label,
            GraphExecutionResult result) =>
            new(label, result, false, false);

        public static MultiThreadBranchResult Failed(string label, GraphExecutionResult result) =>
            new(label, result, false, false);

        public static MultiThreadBranchResult Canceled(string label, bool externalCancellation) =>
            new(label, null, true, externalCancellation);
    }

    private GraphExecutionResult ExecuteMultiThreadBranch(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        string pinName,
        string label,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState branchState,
        CancellationToken ct)
    {
        Logger.Info($"多线程 {NodeLogLabel(node)} / {label} 开始。");
        GraphExecutionResult result = ExecuteChain(plan, node.Id, pinName, context, baseDirectory, assets, branchState, ct, out _);
        if (!result.ContinueExecution)
            Logger.Error($"多线程 {NodeLogLabel(node)} / {label} 失败：{result.Message}");
        else
            Logger.Info($"多线程 {NodeLogLabel(node)} / {label} 完成。");

        return result;
    }
}
