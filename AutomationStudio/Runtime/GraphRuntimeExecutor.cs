using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes;
using DrawingPoint = System.Drawing.Point;

namespace AutomationStudioWpf.Runtime;

/// <summary>
/// Graph execution scheduler. Concrete node behavior lives in node executors and adapters.
/// </summary>
public sealed partial class GraphRuntimeExecutor
{
    private const int MaxChainSteps = 10000;
    private const int MaxNestedToDoReturnJumps = 256;

    private readonly RuntimeAdapters _adapters;
    private readonly NodeRegistry _nodeRegistry;
    private readonly DeviceGate _globalDeviceGate = new();
    internal ExecutionJournal? Journal { get; init; }

    public GraphRuntimeExecutor()
        : this(new RuntimeAdapters(), NodeRegistry.CreateDefault())
    {
    }

    public GraphRuntimeExecutor(RuntimeAdapters adapters, NodeRegistry nodeRegistry)
    {
        _adapters = adapters;
        _nodeRegistry = nodeRegistry;
    }

    public GraphExecutionResult Execute(GraphExecutionPlan plan, string baseDirectory, CancellationToken ct = default)
        => Execute(plan, baseDirectory, new RuntimeAssetLibrary(
            new Dictionary<string, GraphExecutionPlan>(),
            new Dictionary<string, RuntimeCustomEventTarget>()), ct);

    public GraphExecutionResult Execute(GraphExecutionPlan plan, string baseDirectory, RuntimeAssetLibrary assets, CancellationToken ct = default)
        => Execute(plan, baseDirectory, assets, ct, null);

    internal GraphExecutionResult Execute(GraphExecutionPlan plan, string baseDirectory, RuntimeAssetLibrary assets,
        CancellationToken ct, ManualDebugSession? debug)
    {
        ct.ThrowIfCancellationRequested();
        using var context = CreateRuntimeContext();
        using var reservation = _globalDeviceGate.BeginRun(context.Holds);
        using IDisposable inputScope = _adapters.BeginExecutionInputScope();

        GraphRuntimeNode? startNode = plan.Index.FirstNode(NodeKind.Start);
        if (startNode is null)
        {
            Logger.Error("执行失败：图中没有开始节点。");
            return GraphExecutionResult.Fatal("执行失败：图中没有开始节点。");
        }

        try { context.Variables.Initialize(plan.Variables); }
        catch (FormatException e) { return GraphExecutionResult.Fatal(e.Message); }
        var state = new RuntimeExecutionState { Trace = Journal?.Begin(plan.GraphId), Debug = debug };
        GraphExecutionResult result;
        if (debug?.Launch.NodeId is { } startId)
        {
            if (ManualDebugSession.ValidateEntry(plan, debug.Launch) is { } issue)
                return GraphExecutionResult.Fatal(issue);
            result = ExecuteFromNode(plan, plan.Index.GetNode(startId), context, baseDirectory, assets, state, ct, out _);
        }
        else
        {
            if (state.Trace is { } trace)
                trace.Exit(trace.Enter(plan, startNode), NodeExecutionResult.Ok("开始运行"), TimeSpan.Zero);
            result = ExecuteChain(plan, startNode.Id, "exec_out", context, baseDirectory, assets, state, ct, out _);
        }

        ct.ThrowIfCancellationRequested();
        return result;
    }

    public void ReleaseAllInputs() => _adapters.ReleaseAllInputs();

    public void ReleaseAllKeys() => ReleaseAllInputs();

    private GraphExecutionResult ExecuteChain(
        GraphExecutionPlan plan,
        string startNodeId,
        string startPinName,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct,
        out GraphRuntimeNode? terminalNode,
        string? stopBeforeNodeId = null)
    {
        return ExecuteFromNode(
            plan,
            GetNextExecutionNode(plan, startNodeId, startPinName, out var incoming),
            context,
            baseDirectory,
            assets,
            state,
            ct,
            out terminalNode,
            stopBeforeNodeId, incoming);
    }

    private GraphExecutionResult ExecuteFromNode(
        GraphExecutionPlan plan,
        GraphRuntimeNode? firstNode,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct,
        out GraphRuntimeNode? terminalNode,
        string? stopBeforeNodeId = null,
        GraphRuntimeConnection? incoming = null)
    {
        terminalNode = null;
        GraphRuntimeNode? currentNode = firstNode;
        int stepCount = 0;
        Dictionary<string, long>? visits = null;
        using var path = new RuntimeContext.ExecutionPath(context);

        while (currentNode is not null)
        {
            ct.ThrowIfCancellationRequested();

            if (stopBeforeNodeId is not null && string.Equals(currentNode.Id, stopBeforeNodeId, StringComparison.Ordinal))
            {
                terminalNode = currentNode;
                return GraphExecutionResult.Completed("执行完成。");
            }

            stepCount++;
            if (stepCount > MaxChainSteps)
            {
                Logger.Error($"执行链超过安全步数 {MaxChainSteps}，疑似执行环路，已停止。");
                return GraphExecutionResult.Fatal("执行失败：执行链疑似存在环路。");
            }

            if (plan.Index.CanReenter(currentNode.Id) || state.Debug?.Launch.NodeId == currentNode.Id)
            {
                visits ??= new(StringComparer.Ordinal);
                if (visits.TryGetValue(currentNode.Id, out long prior))
                {
                    context.DiscardSince(prior);
                    // Forget inner joins, otherwise they could erase freshly
                    // produced values from the beginning of this new pass.
                    foreach (var pair in visits)
                        if (pair.Value >= prior) visits.Remove(pair.Key);
                }
                visits[currentNode.Id] = context.MarkOutputBoundary();
            }

            if (plan.Index.IsJoin(currentNode.Id) || currentNode.NodeKind == NodeKind.MultiThread)
                path.Enter(currentNode.Id);
            NodeExecutionResult result = ExecuteNode(plan, currentNode, context, baseDirectory, assets, state, ct, incoming);
            if (!result.ContinueExecution)
                return GraphExecutionResult.Fatal(result.Message);
            if (context.Returned || context.LoopSignal is not null)
            {
                terminalNode = currentNode;
                break;
            }

            if (result.JumpTargetNodeId is not null)
            {
                GraphRuntimeNode? jumpTarget = plan.Index.GetNode(result.JumpTargetNodeId);
                if (jumpTarget is null)
                    return GraphExecutionResult.Fatal($"执行失败：ToDo 目标节点不存在：{result.JumpTargetNodeId}。");

                if (result.ReturnAfterJump)
                {
                    GraphExecutionResult jumpResult = ExecuteReturnJump(plan, currentNode, jumpTarget, context, baseDirectory, assets, state, ct);
                    if (!jumpResult.ContinueExecution || context.LoopSignal is not null || context.Returned)
                        return jumpResult;

                    if (result.NextPinName is null)
                    {
                        terminalNode = currentNode;
                        break;
                    }

                    currentNode = GetNextExecutionNode(plan, currentNode.Id, result.NextPinName, out incoming);
                    continue;
                }

                currentNode = jumpTarget;
                incoming = null;
                continue;
            }

            if (result.NextPinName is null)
            {
                terminalNode = currentNode;
                break;
            }

            currentNode = GetNextExecutionNode(plan, currentNode.Id, result.NextPinName, out incoming);
        }

        return GraphExecutionResult.Completed("执行完成。");
    }

    private GraphExecutionResult ExecuteReturnJump(
        GraphExecutionPlan plan,
        GraphRuntimeNode sourceNode,
        GraphRuntimeNode jumpTarget,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct)
    {
        if (state.ActiveToDoReturnJumps.Count >= MaxNestedToDoReturnJumps)
        {
            string tooDeepMessage = $"执行失败：ToDo 返回跳转嵌套超过安全上限 {MaxNestedToDoReturnJumps}，已停止。";
            Logger.Error(tooDeepMessage);
            return GraphExecutionResult.Fatal(tooDeepMessage);
        }

        string jumpKey = MakeToDoReturnJumpKey(plan, sourceNode.Id, jumpTarget.Id);
        if (!state.ActiveToDoReturnJumps.Add(jumpKey))
        {
            string loopMessage = $"执行失败：检测到 ToDo 返回跳转环路：{sourceNode.Title} -> {jumpTarget.Title} {jumpTarget.NodeNumber}。";
            Logger.Error(loopMessage);
            return GraphExecutionResult.Fatal(loopMessage);
        }

        long start = context.BeginReturnTarget(jumpTarget.Id);
        try
        {
            return ExecuteFromNode(plan, jumpTarget, context, baseDirectory, assets, state, ct, out _, sourceNode.Id);
        }
        finally
        {
            context.EndReturnTarget(jumpTarget.Id, start);
            state.ActiveToDoReturnJumps.Remove(jumpKey);
        }
    }

    private NodeExecutionResult ExecuteNode(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct, GraphRuntimeConnection? incoming)
    {
        context.BranchActions?.Add(node.Id);
        context.BeginDataEvaluation();
        if (node.NodeKind == NodeKind.CustomEvent)
        {
            context.RemoveNodeOutputs(node.Id);
            ApplyParameterDefaults(node, context, node.Id);
        }
        else if (node.NodeKind != NodeKind.FunctionEntry)
        {
            context.RemoveNodeOutputs(node.Id);
        }
        var stopwatch = new Stopwatch();
        using var messages = new Logger.NodeLogScope();
        var row = state.Trace?.Enter(plan, node, incoming, context.IterationNumber);
        using var inputs = state.Debug is not null && row is not null
            ? new DebugInputCapture(context, node.Id, state.Trace!) : null;
        NodeExecutionResult? result = null;
        try
        {
            if (state.Debug is { } debug)
            {
                debug.Before(plan, node,
                    () => state.Trace?.Update(row, StepState.Paused, DebugValues.Capture(plan, node, context, before: true)), ct);
                if (row?.Value.State == StepState.Paused) state.Trace?.Update(row, StepState.Running);
            }
            stopwatch.Start();
            if (node.Disabled)
            {
                // Do not leave a previous iteration's output available downstream.
                context.Set(node.Id, "result", false);
                result = NodeExecutionResult.Ok("节点已禁用，跳过。", "exec_out");
                return result;
            }
            result = node.NodeKind switch
            {
                NodeKind.Start => NodeExecutionResult.Ok(string.Empty, "exec_out"),
                NodeKind.Reroute => NodeExecutionResult.Ok(string.Empty, node.RoutedKind == PinKind.Execution ? "out" : null),
                NodeKind.If => ExecuteIfNode(plan, node, context),
                NodeKind.Increment or NodeKind.Decrement => StepVariable(node, context),
                _ when GraphCore.FlowCatalog.Find(node.NodeKind) is { } flow =>
                    ExecuteFlow(plan, node, flow, incoming?.TargetPinName ?? "exec_in", context, baseDirectory, assets, state, ct),
                NodeKind.ForLoop or NodeKind.WhileLoop or NodeKind.ForRange or NodeKind.ForEachLoop =>
                    ExecuteLoop(plan, node, context, baseDirectory, assets, state, ct),
                NodeKind.LoopBreak or NodeKind.LoopContinue => SignalLoop(node, context),
                NodeKind.ToDo => ExecuteToDoNode(plan, node, context),
                NodeKind.MultiThread => ExecuteMultiThreadNode(plan, node, context, baseDirectory, assets, state, ct),
                NodeKind.FunctionEntry => NodeExecutionResult.Ok(string.Empty, "exec_out"),
                NodeKind.FunctionReturn => ExecuteFunctionReturn(plan, node, context),
                NodeKind.FunctionCall => ExecuteFunctionCall(plan, node, context, baseDirectory, assets, state, ct),
                NodeKind.CustomEvent => NodeExecutionResult.Ok(string.Empty, "exec_out"),
                NodeKind.CustomEventCall => ExecuteCustomEventCall(plan, node, context, baseDirectory, assets, state, ct),
                _ => ExecuteRegisteredNode(plan, node, context, baseDirectory, assets, ct,
                    row == null ? null : text => state.Trace!.Progress(row, text)),
            };
            ct.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException)
        {
            result = null;
            throw;
        }
        catch (PureNodeEvaluationException ex)
        {
            result = NodeExecutionResult.Fatal(ex.Message);
            return result;
        }
        finally
        {
            stopwatch.Stop();
            if (result is not null)
                StoreStandardExecutionOutputs(node, result, context);
            state.Trace?.Exit(row, result, stopwatch.Elapsed, ct.IsCancellationRequested,
                inputs is null || result is null ? null : DebugValues.Capture(plan, node, context, before: false), node.Disabled);
            if (result is not null) ReportNodeProblem(node, result, messages);
        }
    }

    private static NodeExecutionResult ExecuteToDoNode(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        string targetTitle = context.ResolveStringInput(plan, node, "target_title", node.TargetNodeTitle).Trim();
        string targetNumber = context.ResolveStringInput(plan, node, "target_number", node.TargetNodeNumber).Trim();
        if ((string.IsNullOrWhiteSpace(targetTitle) || string.IsNullOrWhiteSpace(targetNumber)) &&
            !context.HasInputConnection(plan, node, "target_title") &&
            !context.HasInputConnection(plan, node, "target_number") &&
            !string.IsNullOrWhiteSpace(node.TargetNodeId) &&
            plan.Index.GetNode(node.TargetNodeId!) is { } target)
        {
            targetTitle = target.Title;
            targetNumber = target.NodeNumber;
        }

        if (string.IsNullOrWhiteSpace(targetTitle) || string.IsNullOrWhiteSpace(targetNumber))
            return NodeExecutionResult.Fatal($"ToDo 跳转失败：{node.Title} 缺少目标节点名或编号。");

        var matches = plan.Index
            .FindNodesByTitleAndNumber(targetTitle, targetNumber)
            .Where(candidate => NodeTraits.IsToDoTarget(candidate.NodeKind))
            .ToList();
        if (matches.Count == 0)
            return NodeExecutionResult.Fatal($"ToDo 跳转失败：找不到目标 {targetTitle} {targetNumber}。");
        if (matches.Count > 1)
            return NodeExecutionResult.Fatal($"ToDo 跳转失败：目标不唯一 {targetTitle} {targetNumber}。");
        if (matches[0].Id == node.Id)
            return NodeExecutionResult.Fatal($"ToDo 跳转失败：{node.Title} 不能跳转到自身。");

        Logger.Info(node.ReturnAfterTarget
            ? $"ToDo 跳转：{node.Title} -> {targetTitle} {targetNumber}，完成后返回。"
            : $"ToDo 跳转：{node.Title} -> {targetTitle} {targetNumber}。");
        return NodeExecutionResult.Jump($"ToDo 跳转：{targetTitle} {targetNumber}", matches[0].Id, node.ReturnAfterTarget);
    }

    private NodeExecutionResult ExecuteRegisteredNode(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        CancellationToken ct, Action<string>? progress)
    {
        if (!_nodeRegistry.TryGetExecutor(node.NodeKind, out INodeExecutor executor))
        {
            Logger.Warn($"已跳过未注册节点：{node.Title}");
            return NodeExecutionResult.Warn($"已跳过未注册节点：{node.Title}", null);
        }

        var request = new NodeExecutionRequest(plan, node, context, baseDirectory, _adapters, ct)
            { Gate = _globalDeviceGate, Progress = progress };
        try
        {
            if (RequiresGlobalDeviceLock(node.NodeKind))
            {
                NodeExecutionResult? result = null;
                request.Gesture(() => result = executor.Execute(request));
                return result!;
            }

            return executor.Execute(request);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            context.Set(node.Id, "result", false);
            Logger.Error($"{node.Title} 执行失败：{ex.Message}");
            string partial = request.CompletedInputs > 0 ? $"（已触发 {request.CompletedInputs} 次）" : "";
            return NodeExecutionResult.Fatal($"执行失败：{node.Title}：{ex.Message}{partial}");
        }
    }

    private static bool RequiresGlobalDeviceLock(NodeKind kind) => kind is
        NodeKind.MouseMove or
        NodeKind.StartProgram or
        NodeKind.SelectWindow or
        NodeKind.CloseWindow;

    private static NodeExecutionResult ExecuteIfNode(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        bool condition = context.ReadBoolean(plan, node, "condition", node.ConditionValue);

        string nextPin = condition ? "exec_true" : "exec_false";
        Logger.Info($"分支：{(condition ? "True" : "False")}");
        return NodeExecutionResult.Ok($"分支：{(condition ? "True" : "False")}", nextPin);
    }

    private NodeExecutionResult ExecuteForLoopNode(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct)
    {
        int count = NumericEvaluator.ReadWhole(plan, node, context, "loop_count", Math.Max(1, node.LoopCount), 1);

        Logger.Info($"For 循环开始：{count} 次");
        int executedCount = 0;
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();

            if (ShouldExitLoop(plan, node, context, i, i == 0 ? null : i - 1))
                return FinishLoop(node, executedCount, LoopExitReason.Condition);

            GraphExecutionResult bodyResult = ExecuteChain(plan, node.Id, "exec_loop_body", context, baseDirectory, assets, state, ct, out _);
            if (!bodyResult.ContinueExecution)
                return NodeExecutionResult.Fatal(bodyResult.Message);
            executedCount++;
            if (ConsumeBreak(context)) return InterruptedLoop(node, executedCount, context);
        }

        return FinishLoop(node, executedCount, LoopExitReason.Exhausted);
    }

    private NodeExecutionResult ExecuteWhileLoopNode(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        string baseDirectory,
        RuntimeAssetLibrary assets,
        RuntimeExecutionState state,
        CancellationToken ct)
    {
        WhileLoopMode loopMode = node.WhileLoopMode;
        int maxIterations = loopMode == WhileLoopMode.Infinite ? int.MaxValue :
            NumericEvaluator.ReadWhole(plan, node, context, "max_iterations", node.MaxIterations > 0 ? node.MaxIterations : 10000, 1);
        string modeLabel = loopMode == WhileLoopMode.Infinite ? "无限" : $"最多 {maxIterations} 次";
        Logger.Info($"While 循环开始：{modeLabel}");

        int iteration = 0;
        while (iteration < maxIterations)
        {
            ct.ThrowIfCancellationRequested();

            if (ShouldExitLoop(plan, node, context, iteration, iteration == 0 ? null : iteration - 1))
                return FinishLoop(node, iteration, LoopExitReason.Condition);

            GraphExecutionResult bodyResult = ExecuteChain(plan, node.Id, "exec_loop_body", context, baseDirectory, assets, state, ct, out _);
            if (!bodyResult.ContinueExecution)
                return NodeExecutionResult.Fatal(bodyResult.Message);

            iteration++;
            if (ConsumeBreak(context))
                return InterruptedLoop(node, iteration, context);
        }

        if (loopMode != WhileLoopMode.Infinite && iteration >= maxIterations)
        {
            Logger.Error($"While 循环超过最大迭代次数 {maxIterations}，强制终止。");
            return NodeExecutionResult.Fatal("执行失败：While 循环超过最大迭代次数。");
        }

        Logger.Info($"While 循环完成：{iteration} 次");
        return NodeExecutionResult.Ok($"While 循环完成：{iteration} 次", "exec_completed");
    }

    private static GraphRuntimeNode? GetNextExecutionNode(GraphExecutionPlan plan, string sourceNodeId, string sourcePinName, out GraphRuntimeConnection? connection)
    {
        connection = plan.Index.GetExecutionConnection(sourceNodeId, sourcePinName);

        return connection is null
            ? null
            : plan.Index.GetNode(connection.TargetNodeId);
    }

    private static string MakeToDoReturnJumpKey(GraphExecutionPlan plan, string sourceNodeId, string targetNodeId) =>
        $"{RuntimeHelpers.GetHashCode(plan)}:{sourceNodeId}->{targetNodeId}";

    private static RuntimeContext CreateRuntimeContext()
    {
        return new RuntimeContext
        {
            PureNodeResolver = EvaluatePureNode,
        };
    }

    private static bool EvaluatePureNode(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        context.RemoveNodeOutputs(node.Id);
        bool evaluated = node.NodeKind switch
        {
            _ when GraphCore.ValueToolCatalog.Find(node.NodeKind, node.ArrayKind, node.ValueInputs?.Count ?? 0) is { } tool =>
                ValueToolEvaluator.Evaluate(plan, node, context, tool),
            _ when GraphCore.NumericCatalog.Find(node.NodeKind) is { } spec =>
                NumericEvaluator.Evaluate(plan, node, context, spec),
            NodeKind.Compare => EvaluateComparePure(plan, node, context),
            NodeKind.BooleanAnd => EvaluateBooleanPure(plan, node, context, "and"),
            NodeKind.BooleanOr => EvaluateBooleanPure(plan, node, context, "or"),
            NodeKind.BooleanNot => EvaluateBooleanPure(plan, node, context, "not"),
            NodeKind.StringConcat => EvaluateStringConcatPure(plan, node, context),
            NodeKind.GetVariable => ReadVariable(node, context),
            _ => false,
        };
        if (evaluated)
            StorePureEvaluationOutputs(node, context);

        return evaluated;
    }

    private static bool ReadVariable(GraphRuntimeNode node, RuntimeContext context)
    {
        if (node.Variable is null) return false;
        try
        {
            context.Set(node.Id, "value", context.Variables.Read(node.Variable));
            return true;
        }
        catch (FormatException ex) { throw new PureNodeEvaluationException(ex.Message); }
    }

    private static void StorePureEvaluationOutputs(GraphRuntimeNode node, RuntimeContext context)
    {
        context.Set(node.Id, "__executed", true);
        context.Set(node.Id, "__status", "PureEvaluated");
        context.Set(node.Id, "__success", true);
        context.Set(node.Id, "__message", "纯运算完成。");
        context.Set(node.Id, "__next_pin", string.Empty);
    }

    private static bool EvaluateComparePure(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        string Argument(string key, string? literal)
        {
            if (context.TryResolveStringInput(plan, node, key, out var value, out bool connected)) return value;
            if (connected) throw new PureNodeEvaluationException($"「{node.Title}」的{(key == "left" ? "左值" : "右值")}已连接，但上游没有输出。");
            return literal ?? string.Empty;
        }
        context.Set(node.Id, "result", GraphCore.ValueComparison.Evaluate(
            Argument("left", node.Text), Argument("right", node.Text2), node.Text3));
        return true;
    }

    private static bool EvaluateBooleanPure(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context, string mode)
    {
        bool result = mode switch
        {
            "and" => ResolveVariadicBoolInputs(plan, node, context, andMode: true),
            "or" => ResolveVariadicBoolInputs(plan, node, context, andMode: false),
            "not" => !context.ReadBoolean(plan, node, "value", node.Flag),
            _ => false,
        };
        context.Set(node.Id, "result", result);
        return true;
    }

    private static bool EvaluateStringConcatPure(GraphExecutionPlan plan, GraphRuntimeNode node, RuntimeContext context)
    {
        var values = new List<string>();
        foreach (var pinName in GetVariadicInputNames(node))
        {
            string fallback = GetVariadicStringDefault(node, pinName);
            if (context.TryResolveStringInput(plan, node, pinName, out string input, out bool hasConnection))
            {
                values.Add(input);
            }
            else if (hasConnection)
            {
                throw new PureNodeEvaluationException($"纯运算节点输入无值：{node.Title}.{pinName}");
            }
            else
            {
                values.Add(fallback);
            }
        }

        context.Set(node.Id, "value", string.Concat(values));
        return true;
    }

    private static bool ResolveVariadicBoolInputs(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        RuntimeContext context,
        bool andMode)
    {
        bool result = andMode;
        foreach (var pinName in GetVariadicInputNames(node))
        {
            bool value = context.ReadBoolean(plan, node, pinName, GetVariadicBoolDefault(node, pinName));
            result = andMode ? result && value : result || value;
        }

        return result;
    }

    private static IEnumerable<string> GetVariadicInputNames(GraphRuntimeNode node)
    {
        int count = Math.Max(2, node.VariadicInputCount);
        for (int i = 1; i <= count; i++)
            yield return CommonNodeViewModel.VariadicInputName(i);
    }

    private static string GetVariadicStringDefault(GraphRuntimeNode node, string pinName)
    {
        if (node.VariadicInputDefaults.TryGetValue(pinName, out string? value))
            return value;

        return pinName switch
        {
            "left" => node.Text ?? string.Empty,
            "right" => node.Text2 ?? string.Empty,
            _ => string.Empty,
        };
    }

    private static bool GetVariadicBoolDefault(GraphRuntimeNode node, string pinName)
    {
        if (node.VariadicInputDefaults.TryGetValue(pinName, out string? value))
            return bool.TryParse(value, out bool parsedDefault) && parsedDefault;

        return pinName switch
        {
            "left" => node.Flag,
            "right" => bool.TryParse(node.Text, out bool parsed) && parsed,
            _ => false,
        };
    }

    private sealed class RuntimeExecutionState
    {
        public ExecutionJournal.Run? Trace { get; init; }
        public ManualDebugSession? Debug { get; init; }
        public HashSet<string> CallStack { get; } = new(StringComparer.Ordinal);

        public HashSet<string> ActiveToDoReturnJumps { get; } = new(StringComparer.Ordinal);

        public RuntimeExecutionState CreateBranchState()
        {
            var state = new RuntimeExecutionState { Trace = Trace, Debug = Debug };
            foreach (string key in CallStack)
                state.CallStack.Add(key);
            foreach (string key in ActiveToDoReturnJumps)
                state.ActiveToDoReturnJumps.Add(key);
            return state;
        }
    }
}
