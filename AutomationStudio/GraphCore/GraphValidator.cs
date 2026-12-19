using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.GraphCore;

public enum GraphValidationSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record GraphValidationIssue(GraphValidationSeverity Severity, string Message)
{
    public string? AssetId { get; init; }
    public string? GraphId { get; init; }
    public string? NodeId { get; init; }
}

internal enum GraphPlanEntryKind
{
    MainEvent,
    Function,
    CustomEvent,
}

public sealed class GraphValidationResult
{
    public GraphValidationResult(IReadOnlyList<GraphValidationIssue> issues)
    {
        Issues = issues;
    }

    public IReadOnlyList<GraphValidationIssue> Issues { get; }

    public bool HasErrors => Issues.Any(issue => issue.Severity == GraphValidationSeverity.Error);
}

public sealed class GraphValidator
{
    public GraphValidationResult Validate(GraphExecutionPlan plan)
        => Validate(plan, GraphPlanEntryKind.MainEvent);

    internal GraphValidationResult Validate(GraphExecutionPlan plan, GraphPlanEntryKind entryKind)
    {
        var issues = new List<GraphValidationIssue>();
        ValidateEntryNodes(plan, entryKind, issues);
        ValidateDuplicateNodeIds(plan, issues);
        ValidateNodeNumbers(plan, issues);
        ValidateConnectionEndpoints(plan, issues);
        ValidateConnectionTypes(plan, issues);
        ValidateDataFlow(plan, issues);
        ValidateConnectionMultiplicity(plan, issues);
        ValidateMultiThreadNodes(plan, issues);
        if (entryKind == GraphPlanEntryKind.MainEvent &&
            plan.Nodes.Count(node => node.NodeKind == NodeKind.Start) == 1 &&
            plan.Nodes.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count() == plan.Nodes.Count)
        {
            ValidateExecutionReachability(plan, issues);
        }
        ValidateRequiredParameters(plan, issues);
        return new GraphValidationResult(issues);
    }

    private static void ValidateEntryNodes(
        GraphExecutionPlan plan,
        GraphPlanEntryKind entryKind,
        List<GraphValidationIssue> issues)
    {
        if (entryKind == GraphPlanEntryKind.MainEvent)
        {
            ValidateStartNodes(plan, issues);
            return;
        }

        if (entryKind == GraphPlanEntryKind.Function)
        {
            int entryCount = plan.Nodes.Count(node => node.NodeKind == NodeKind.FunctionEntry);
            int returnCount = plan.Nodes.Count(node => node.NodeKind == NodeKind.FunctionReturn);
            if (entryCount != 1)
                issues.Add(Error($"函数图必须有且只有一个函数开始节点（当前 {entryCount} 个）。"));
            if (returnCount != 1)
                issues.Add(Error($"函数图必须有且只有一个函数返回节点（当前 {returnCount} 个）。"));
            return;
        }

        if (!plan.Nodes.Any(node => node.NodeKind == NodeKind.CustomEvent))
            issues.Add(Error("辅助事件图缺少自定义事件入口。"));
    }

    private static void ValidateStartNodes(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        int startCount = plan.Nodes.Count(node => node.NodeKind == NodeKind.Start);
        if (startCount == 0)
            issues.Add(Error("图谱没有开始节点，无法执行。"));
        else if (startCount > 1)
            issues.Add(Error($"图谱存在多个开始节点（{startCount} 个），请保留一个。"));
    }

    private static void ValidateDuplicateNodeIds(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        foreach (var group in plan.Nodes.GroupBy(node => node.Id).Where(group => group.Count() > 1))
            issues.Add(Error($"节点 ID 重复：{group.Key}。"));
    }

    private static void ValidateNodeNumbers(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        foreach (var group in plan.Nodes
                     .Where(node => NodeTraits.ShouldAssignNodeNumber(node.NodeKind) && !string.IsNullOrWhiteSpace(node.NodeNumber))
                     .GroupBy(node => node.NodeNumber, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
        {
            issues.Add(Error($"节点编号重复：{group.Key}。"));
        }
    }

    private static void ValidateConnectionEndpoints(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        var nodeIds = plan.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var connection in plan.Connections)
        {
            if (!nodeIds.Contains(connection.SourceNodeId))
                issues.Add(Error($"连线源节点不存在：{connection.SourceNodeId}。"));
            if (!nodeIds.Contains(connection.TargetNodeId))
                issues.Add(Error($"连线目标节点不存在：{connection.TargetNodeId}。"));
        }
    }

    internal static void ValidateDataFlow(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        ValidateVariables(plan, issues);
        foreach (var edge in plan.Connections.Where(e => e.SourcePinKind == PinKind.Array && ArrayKinds.IsTyped(e.TargetPinKind)))
        {
            var origin = edge;
            for (int i=0; i<256 && plan.Index.GetNode(origin.SourceNodeId)?.NodeKind == NodeKind.Reroute; i++)
            {
                if (plan.Index.GetInputConnection(origin.SourceNodeId,"in") is not { } upstream) break;
                origin = upstream;
            }
            var kind = ArrayKinds.Contract(plan.Index.GetNode(origin.SourceNodeId)?.NodeKind, origin.SourcePinName,origin.SourcePinKind);
            if (ArrayKinds.IsTyped(kind) && kind != edge.TargetPinKind)
                issues.Add(Error($"数组类型不匹配：{VariableBinding.TypeLabel(kind)} → {VariableBinding.TypeLabel(edge.TargetPinKind)}。") with { NodeId = edge.TargetNodeId });
        }
        var analysis = new NumericInputAnalysis(plan);
        ValidateToDoTargets(plan, issues);
        IterationValidation.Check(plan, analysis, issues);
        CheckParallelReentry(plan, issues);
        CheckConditionRoutes(plan, issues);
        foreach (var node in plan.Nodes)
        {
            if (!node.Disabled && node.NodeKind is NodeKind.MouseClick or NodeKind.MouseMove &&
                node.HasManualPosition && !plan.Index.HasInputConnection(node.Id, "position") &&
                !PixelCoordinates.TryCreate(node.PositionX, node.PositionY, out _))
                issues.Add(Error($"「{node.Title}」{PixelCoordinates.Error}") with { NodeId = node.Id });
            analysis.CheckConsumer(node, issues);
            foreach (var parameter in node.Parameters.Concat(node.OutputParameters))
            {
                if (!Enum.IsDefined(parameter.Type))
                    issues.Add(Error($"参数「{parameter.Name}」的类型不受当前版本支持。") with { NodeId = node.Id });
                var type = GraphParameterDefinition.PinFor(parameter.Type);
                if (GraphParameterDefinition.UsesVariableParser(type))
                {
                    try { _ = RuntimeVariables.Parse(new(parameter.Name, Type: type, Literal: parameter.DefaultValue)); }
                    catch (FormatException e)
                    {
                        string message = type == PinKind.Vector2D ? PixelCoordinates.Error : e.Message;
                        issues.Add(Error($"参数「{parameter.Name}」：{message}") with { NodeId = node.Id });
                    }
                }
                if (parameter.Type is GraphParameterType.Integer or GraphParameterType.Real &&
                    !GraphParameterDefinition.TryNumber(parameter.Type, parameter.DefaultValue, out _))
                    issues.Add(Error($"「{parameter.Name}」的默认{GraphParameterDefinition.Label(parameter.Type)}无效。") with { NodeId = node.Id });
            }
            if (FlowCatalog.Find(node.NodeKind) is { } flow && flow.Validate(plan,node) is { } flowError)
                issues.Add(Error($"{node.Title}：{flowError}") with { NodeId = node.Id });
            if (ValueToolCatalog.Find(node.NodeKind, node.ArrayKind, node.ValueInputs?.Count ?? 0) is { } tool &&
                ValueToolEvaluator.Validate(plan, node, tool) is { } problem)
                issues.Add(Error($"{node.Title}：{problem}") with { NodeId = node.Id });
            if (NumericCatalog.Find(node.NodeKind) is not { } spec) continue;
            var error = spec.Check(key => analysis.Literal(node, key));
            if (error is not null) issues.Add(Error($"{node.Title}：{error}") with { NodeId = node.Id });
        }

        // Only data dependencies that require immediate evaluation participate.
        // Loop indices and action outputs are values, not recursive calls.
        var computed = plan.Nodes.Where(n => NodeTraits.IsPure(n.NodeKind) ||
            n.NodeKind == NodeKind.Reroute && n.RoutedKind != PinKind.Execution)
            .Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        if (computed.Count == 0) return;
        var targets = plan.Connections.Where(c => c.TargetPinKind != PinKind.Execution &&
            computed.Contains(c.SourceNodeId) && computed.Contains(c.TargetNodeId))
            .ToLookup(c => c.SourceNodeId, c => c.TargetNodeId, StringComparer.Ordinal);
        var incoming = computed.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var group in targets)
            foreach (var target in group) incoming[target]++;
        var ready = new Queue<string>(computed.Where(id => incoming[id] == 0));
        while (ready.TryDequeue(out var id))
        {
            foreach (var target in targets[id])
                if (--incoming[target] == 0) ready.Enqueue(target);
        }
        if (incoming.FirstOrDefault(p => p.Value > 0).Key is { } blocked)
        {
            // Walk back from a blocked consumer to an actual member of the cycle.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (seen.Add(blocked))
                blocked = plan.Index.GetNonExecutionInputs(blocked)
                    .First(c => incoming.GetValueOrDefault(c.SourceNodeId) > 0).SourceNodeId;
            issues.Add(Error($"纯运算存在数据环路：{plan.Index.GetNode(blocked)?.Title}。请断开循环引用。")
                with { NodeId = blocked });
        }
    }

    // Only flag a concrete split: one incoming execution route produces the
    // condition and another reaches an entry without it. Calls, arbitrary jumps
    // and parallel joins are checked at runtime rather than guessed here.
    private static void CheckConditionRoutes(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        if (plan.Nodes.Any(n => n.NodeKind is NodeKind.ToDo or NodeKind.MultiThread)) return;
        ILookup<string, GraphRuntimeConnection>? incoming = null;
        foreach (var node in plan.Nodes)
        {
            if (node.Disabled) continue;
            string? pin = node.NodeKind switch
            {
                NodeKind.If or NodeKind.WhileLoop or NodeKind.WaitUntil => "condition",
                NodeKind.ForLoop or NodeKind.ForRange or NodeKind.ForEachLoop => "end_condition",
                _ => null
            };
            if (pin == null) continue;
            var edge = plan.Index.GetInputConnection(node.Id, pin);
            for (int i = 0; edge != null && i < 128; i++)
            {
                var link = plan.Index.GetNode(edge.SourceNodeId);
                if (link?.NodeKind is not (NodeKind.Reroute or NodeKind.BooleanNot)) break;
                edge = plan.Index.GetInputConnection(link.Id, link.NodeKind == NodeKind.Reroute ? "in" : "value");
            }
            if (edge == null || plan.Index.GetNode(edge.SourceNodeId) is not { } source ||
                source.Id == node.Id || NodeTraits.IsPure(source.NodeKind) ||
                source.NodeKind is NodeKind.FunctionEntry or NodeKind.CustomEvent or NodeKind.Reroute) continue;

            incoming ??= plan.Connections.Where(c => c.TargetPinKind == PinKind.Execution)
                .ToLookup(c => c.TargetNodeId, StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(node.Id);
            bool supplied = false, skipped = false;
            while (pending.TryPop(out var id) && !(supplied && skipped))
            {
                if (!visited.Add(id)) continue;
                if (id == source.Id) { supplied = true; continue; }
                if (plan.Index.GetNode(id)?.NodeKind is NodeKind.Start or NodeKind.CustomEvent or NodeKind.FunctionEntry)
                {
                    skipped = true;
                    continue;
                }
                foreach (var wire in incoming[id]) pending.Push(wire.SourceNodeId);
            }
            if (supplied && skipped)
                issues.Add(Warning($"有执行路径跳过「{source.Title}」后进入「{node.Title}」。条件缺值时将停止，请调整执行线或显式使用变量。")
                    with { NodeId = node.Id });
            else if (skipped && !supplied && !incoming.Contains(source.Id))
                issues.Add(Error($"「{node.Title}」的条件来自「{source.Title}」，但其执行输入未接线。")
                    with { NodeId = node.Id });
        }
    }

    private static void ValidateVariables(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        var types = new Dictionary<string, PinKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in plan.Variables)
        {
            try
            {
                if (declaration is null) throw new FormatException("变量定义为空。");
                RuntimeVariables.ValidateName(declaration);
                if (!types.TryAdd($"{declaration.Scope}:{declaration.Name}", declaration.Type))
                    throw new FormatException($"变量「{declaration.Name}」重复定义。");
                _ = RuntimeVariables.Parse(declaration);
            }
            catch (FormatException ex) { issues.Add(Error(ex.Message)); }
        }
        foreach (var node in plan.Nodes.Where(n => !n.Disabled && n.NodeKind is (NodeKind.GetVariable or NodeKind.SetVariable or NodeKind.Increment or NodeKind.Decrement)))
        {
            try
            {
                var variable = node.Variable ?? throw new FormatException("缺少变量定义。");
                if (node.NodeKind is NodeKind.Increment or NodeKind.Decrement && variable.Type is not (PinKind.Integer or PinKind.Float))
                    throw new FormatException("自增和自减仅适用于整数或浮点变量。");
                RuntimeVariables.ValidateName(variable);
                string key = $"{variable.Scope}:{variable.Name}";
                if (types.TryGetValue(key, out var kind) && kind != variable.Type)
                    throw new FormatException($"同一作用域中的变量「{variable.Name}」类型不一致。");
                types[key] = variable.Type;
                if (node.NodeKind == NodeKind.GetVariable || !IsInputConnected(plan, node.Id, "input"))
                    RuntimeVariables.Parse(variable);
            }
            catch (FormatException ex) { issues.Add(Error(ex.Message) with { NodeId = node.Id }); }
        }
    }

    private static void ValidateConnectionTypes(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        foreach (var connection in plan.Connections)
        {
            if (PinCompatibility.Accepts(connection.SourcePinKind, connection.TargetPinKind))
                continue;

            issues.Add(Error(
                $"非法连线类型：{connection.SourceNodeId}.{connection.SourcePinName}({connection.SourcePinKind}) -> " +
                $"{connection.TargetNodeId}.{connection.TargetPinName}({connection.TargetPinKind})。"));
        }
    }

    private static void ValidateConnectionMultiplicity(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        var duplicateExecutionOutputs = plan.Connections
            .Where(connection => connection.SourcePinKind == PinKind.Execution)
            .GroupBy(connection => (connection.SourceNodeId, connection.SourcePinName))
            .Where(group => group.Count() > 1);

        foreach (var group in duplicateExecutionOutputs)
            issues.Add(Error($"执行输出引脚存在多条连线：{group.Key.SourceNodeId}.{group.Key.SourcePinName}。"));

        var duplicateDataInputs = plan.Connections
            .Where(connection => connection.TargetPinKind != PinKind.Execution)
            .GroupBy(connection => (connection.TargetNodeId, connection.TargetPinName))
            .Where(group => group.Count() > 1);

        foreach (var group in duplicateDataInputs)
            issues.Add(Error($"数据输入引脚存在多条入线：{group.Key.TargetNodeId}.{group.Key.TargetPinName}。"));
    }

    private static void CheckParallelReentry(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        if (plan.Index.FirstNode(NodeKind.MultiThread) == null) return;
        var edges = IterationValidation.ExecutionRoutes(plan).ToLookup(e => e.SourceNodeId, StringComparer.Ordinal);
        foreach (var fork in plan.Nodes.Where(n => n.NodeKind == NodeKind.MultiThread))
        {
            // Completed/failed resume in the parent and may legally loop.
            // A thread trying to enter its waiting ancestor instead recurses.
            var pending = new Queue<string>(edges[fork.Id]
                .Where(e => e.SourcePinName.StartsWith("exec_thread_", StringComparison.Ordinal))
                .Select(e => e.TargetNodeId));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (pending.TryDequeue(out string? id))
            {
                if (id == fork.Id)
                {
                    issues.Add(Error($"「{fork.Title}」的并行分支回接自身。请从「全部完成」后再循环。") with { NodeId = id });
                    break;
                }
                if (!seen.Add(id)) continue;
                if (plan.Index.GetNode(id) is { NodeKind: NodeKind.FunctionReturn } ret)
                {
                    issues.Add(Error($"「{fork.Title}」的线程分支直接进入「函数返回」。请将返回节点接到「全部完成」或「执行失败」之后。")
                        with { NodeId = ret.Id });
                    break;
                }
                foreach (var edge in edges[id]) pending.Enqueue(edge.TargetNodeId);
            }
        }
    }

    private static void ValidateMultiThreadNodes(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        foreach (var node in plan.Nodes.Where(node => node.NodeKind == NodeKind.MultiThread))
        {
            if (node.ThreadOutputCount < MultiThreadNodeViewModel.MinimumThreadOutputCount)
                issues.Add(Error($"多线程节点输出数量无效：{node.Title}。至少需要 {MultiThreadNodeViewModel.MinimumThreadOutputCount} 个线程输出。") with { NodeId = node.Id });
        }
    }

    private static void ValidateExecutionReachability(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        GraphRuntimeNode? start = plan.Nodes.FirstOrDefault(node => node.NodeKind == NodeKind.Start);
        if (start is null)
            return;

        var reachable = new HashSet<string>(StringComparer.Ordinal) { start.Id };
        var queue = new Queue<string>();
        queue.Enqueue(start.Id);
        foreach (var customEvent in plan.Nodes.Where(node => node.NodeKind == NodeKind.CustomEvent))
        {
            if (reachable.Add(customEvent.Id))
                queue.Enqueue(customEvent.Id);
        }

        var execEdges = plan.Connections
            .Where(connection => connection.SourcePinKind == PinKind.Execution && connection.TargetPinKind == PinKind.Execution)
            .GroupBy(connection => connection.SourceNodeId)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var nodesById = plan.Nodes
            .GroupBy(node => node.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        while (queue.Count > 0)
        {
            string nodeId = queue.Dequeue();
            if (!execEdges.TryGetValue(nodeId, out var outgoing))
                outgoing = [];

            foreach (var connection in outgoing)
            {
                if (reachable.Add(connection.TargetNodeId))
                    queue.Enqueue(connection.TargetNodeId);
            }

            if (nodesById.TryGetValue(nodeId, out var node) && node.NodeKind == NodeKind.ToDo)
            {
                foreach (var target in FindStaticToDoTargets(plan, node))
                {
                    if (reachable.Add(target.Id))
                        queue.Enqueue(target.Id);
                }
            }
        }

        // Isolated nodes are valid scratch/backup nodes on the canvas; do not log them as warnings.
    }

    private static void ValidateToDoTargets(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        foreach (var node in plan.Nodes.Where(node => node.NodeKind == NodeKind.ToDo))
        {
            var targetKey = plan.Index.StaticJump(node);
            if (targetKey is null) continue;
            if (targetKey.Value.Title.Length == 0 || targetKey.Value.NodeNumber.Length == 0)
            {
                issues.Add(Error($"ToDo 节点缺少目标节点名或编号：{node.Title}。") with { NodeId = node.Id });
                continue;
            }

            var matches = FindStaticToDoTargets(plan, node).ToList();
            if (matches.Count == 0)
                issues.Add(Error($"ToDo 目标不存在：{node.Title} -> {targetKey.Value.Title} {targetKey.Value.NodeNumber}。") with { NodeId = node.Id });
            else if (matches.Count > 1)
                issues.Add(Error($"ToDo 目标不唯一：{node.Title} -> {targetKey.Value.Title} {targetKey.Value.NodeNumber}。") with { NodeId = node.Id });
            else if (matches[0].Id == node.Id)
                issues.Add(Error($"ToDo 不能跳转到自身：{node.Title}。") with { NodeId = node.Id });
        }
    }

    private static void ValidateRequiredParameters(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        foreach (var node in plan.Nodes)
        {
            if (node.Disabled) continue;
            switch (node.NodeKind)
            {
                case NodeKind.FindImage:
                    if (!IsInputConnected(plan, node.Id, "image_path") && string.IsNullOrWhiteSpace(node.ImagePath))
                        issues.Add(Warning($"找图未设置图片路径：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
                    if (!IsInputConnected(plan,node.Id,WaitInputs.Region) && node.UseFindImageRegion &&
                        (node.FindImageRegionWidth <= 0 || node.FindImageRegionHeight <= 0))
                        issues.Add(Warning($"找图区域宽高无效：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
                    break;
                case NodeKind.MouseClick:
                    WarnIfMissingPoint(plan, issues, node, "position", node.HasManualPosition, "鼠标点击");
                    break;
                case NodeKind.MouseMove:
                    WarnIfMissingPoint(plan, issues, node, "position", node.HasManualPosition, "鼠标移动");
                    break;
                case NodeKind.Keyboard when KeyboardKeys.KeyError(node.Key) is { } keyError:
                    issues.Add(Error($"{node.Title}：{keyError}") with { NodeId = node.Id });
                    break;
                case NodeKind.KeyChord when KeyboardKeys.ParseChord(node.Text, out _) is { } chordError:
                    issues.Add(Error($"{node.Title}：{chordError}") with { NodeId = node.Id });
                    break;
                case NodeKind.Keyboard when string.IsNullOrWhiteSpace(node.Key):
                    issues.Add(Warning($"键盘未设置按键：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
                    break;
                case NodeKind.KeyChord when string.IsNullOrWhiteSpace(node.Text):
                    issues.Add(Warning($"组合键未设置按键组合：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
                    break;
                case NodeKind.StartProgram when string.IsNullOrWhiteSpace(node.ProgramPath):
                    issues.Add(Warning($"启动程序未设置程序路径：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
                    break;
                case NodeKind.SelectWindow:
                    WarnIfMissingString(plan, issues, node, "process_name", node.ProcessName, "选中窗口");
                    break;
                case NodeKind.PrintLog:
                    WarnIfMissingString(plan, issues, node, "message", node.PrintLogMessage, "打印 log");
                    break;
                case NodeKind.WaitImage:
                case NodeKind.WaitImageDisappear:
                    WarnIfMissingString(plan, issues, node, "image_path", node.Text, "图像");
                    break;
                case NodeKind.WaitWindow:
                case NodeKind.CloseWindow:
                case NodeKind.WindowExists:
                    WarnIfMissingString(plan, issues, node, "process_name", node.Text, "窗口");
                    break;
                case NodeKind.SaveScreenshot:
                    if (string.Equals(node.Text2, "Manual", StringComparison.OrdinalIgnoreCase))
                        WarnIfMissingString(plan, issues, node, "path", node.Text, "截图保存");
                    break;
            }
        }
    }

    // A connected image result is a valid position input. A missing match is
    // only knowable at execution time; both mouse executors skip in that case.
    private static void WarnIfMissingPoint(
        GraphExecutionPlan plan,
        List<GraphValidationIssue> issues,
        GraphRuntimeNode node,
        string pinName,
        bool hasManualPosition,
        string nodeName)
    {
        var wire = plan.Index.GetInputConnection(node.Id, pinName);
        if (wire is null)
        {
            if (!hasManualPosition)
                issues.Add(Warning($"{nodeName}节点没有有效坐标：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
            return;
        }

        // Local image coordinates, unlike screen coordinates, may need conversion.
        // Follow pass-through pins, bounded even for malformed imported cycles.
        for (int i = 0; i < plan.Nodes.Count && wire is not null; i++)
        {
            var source = plan.Index.GetNode(wire.SourceNodeId);
            if (source is null || source.Disabled) return;
            if (source.NodeKind == NodeKind.Reroute)
            {
                wire = plan.Index.GetInputConnection(source.Id, "in");
                continue;
            }

            bool local = source.NodeKind switch
            {
                NodeKind.FindImage => source.ImageSearchSourceMode == ImageSearchSourceMode.ManualImage,
                NodeKind.WaitImage => Enum.TryParse(source.Text2, true, out ImageSearchSourceMode mode)
                    && mode == ImageSearchSourceMode.ManualImage,
                _ => false,
            };
            if (local && wire.SourcePinName == "center")
                issues.Add(Warning($"「{source.Title}」返回的是图内坐标，请确认与「{node.Title}」使用的屏幕坐标一致。")
                    with { NodeId = source.Id });
            return;
        }
    }

    private static void WarnIfMissingString(
        GraphExecutionPlan plan,
        List<GraphValidationIssue> issues,
        GraphRuntimeNode node,
        string pinName,
        string? value,
        string nodeName)
    {
        if (!IsInputConnected(plan, node.Id, pinName) && string.IsNullOrWhiteSpace(value))
            issues.Add(Warning($"{nodeName}节点未设置必要文本：{node.Title}。运行时会跳过并继续。") with { NodeId = node.Id });
    }

    private static bool IsInputConnected(GraphExecutionPlan plan, string nodeId, string pinName)
    {
        return plan.Connections.Any(connection =>
            connection.TargetNodeId == nodeId &&
            connection.TargetPinName == pinName);
    }

    internal static IReadOnlyList<GraphRuntimeNode> FindStaticToDoTargets(GraphExecutionPlan plan, GraphRuntimeNode node)
    {
        if (plan.Index.StaticJump(node) is not { } key) return [];
        return plan.Index.FindNodesByTitleAndNumber(key.Title, key.NodeNumber)
            .Where(candidate => NodeTraits.IsToDoTarget(candidate.NodeKind)).ToList();
    }

    private static GraphValidationIssue Warning(string message) =>
        new(GraphValidationSeverity.Warning, message);

    private static GraphValidationIssue Error(string message) =>
        new(GraphValidationSeverity.Error, message);
}
