using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

public sealed record GraphExecutionPlan(
    IReadOnlyList<GraphRuntimeNode> Nodes,
    IReadOnlyList<GraphRuntimeConnection> Connections)
{
    internal string GraphId { get; init; } = string.Empty;
    internal IReadOnlyList<VariableBinding> Variables { get; init; } = [];
    private GraphExecutionIndex? _index;

    internal GraphExecutionIndex Index => _index ??= new GraphExecutionIndex(Nodes, Connections);
}

internal sealed class GraphExecutionIndex
{
    private readonly Dictionary<string, GraphRuntimeNode> _nodesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GraphRuntimeNode> _nodesByNumber = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<NodeTitleNumberKey, List<GraphRuntimeNode>> _nodesByTitleAndNumber = [];
    private readonly Dictionary<NodeKind, GraphRuntimeNode> _firstNodeByKind = [];
    private readonly Dictionary<string, GraphRuntimeNode> _customEventsById = new(StringComparer.Ordinal);
    internal readonly record struct JumpFilter(string? Title, string? Number)
    {
        internal bool Exact => Title != null && Number != null;
    }
    private readonly Dictionary<string, JumpFilter> _jumpKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<JumpFilter, GraphRuntimeNode[]> _jumpTargets = [];
    private readonly Dictionary<ConnectionKey, GraphRuntimeConnection> _executionBySource = [];
    // A chain can re-enter through a merge, a ToDo jump, or a selected debug entry.
    private readonly HashSet<string> _joins = new(StringComparer.Ordinal);
    internal bool IsJoin(string id) => _joins.Contains(id);
    internal bool HasJoins => _joins.Count != 0;
    internal bool CanReenter(string id) => _joins.Contains(id) || _firstNodeByKind.ContainsKey(NodeKind.ToDo);
    private readonly Dictionary<ConnectionKey, GraphRuntimeConnection> _inputByTarget = [];
    private readonly Dictionary<TypedConnectionKey, GraphRuntimeConnection> _inputByTargetAndSourceKind = [];
    private readonly Dictionary<string, List<GraphRuntimeConnection>> _nonExecutionInputsByTargetNode = new(StringComparer.Ordinal);

    public GraphExecutionIndex(IReadOnlyList<GraphRuntimeNode> nodes, IReadOnlyList<GraphRuntimeConnection> connections)
    {
        foreach (var node in nodes)
        {
            _nodesById.TryAdd(node.Id, node);
            if (NodeTraits.ShouldAssignNodeNumber(node.NodeKind) && !string.IsNullOrWhiteSpace(node.NodeNumber))
            {
                _nodesByNumber.TryAdd(node.NodeNumber, node);
                var key = new NodeTitleNumberKey(node.Title, node.NodeNumber);
                if (!_nodesByTitleAndNumber.TryGetValue(key, out var matchingNodes))
                {
                    matchingNodes = [];
                    _nodesByTitleAndNumber[key] = matchingNodes;
                }

                matchingNodes.Add(node);
            }

            _firstNodeByKind.TryAdd(node.NodeKind, node);
            if (node.NodeKind == NodeKind.CustomEvent && !string.IsNullOrWhiteSpace(node.CustomEventId))
            {
                _customEventsById.TryAdd(node.CustomEventId, node);
            }
        }

        var incoming = new HashSet<string>(StringComparer.Ordinal);
        foreach (var connection in connections)
        {
            if (connection.TargetPinKind == PinKind.Execution)
            {
                if (!incoming.Add(connection.TargetNodeId)) _joins.Add(connection.TargetNodeId);
                _executionBySource.TryAdd(new ConnectionKey(connection.SourceNodeId, connection.SourcePinName), connection);
                continue;
            }

            var targetKey = new ConnectionKey(connection.TargetNodeId, connection.TargetPinName);
            _inputByTarget.TryAdd(targetKey, connection);
            _inputByTargetAndSourceKind.TryAdd(new TypedConnectionKey(connection.TargetNodeId, connection.TargetPinName, connection.SourcePinKind), connection);
            if (!_nonExecutionInputsByTargetNode.TryGetValue(connection.TargetNodeId, out var nodeInputs))
            {
                nodeInputs = [];
                _nonExecutionInputsByTargetNode[connection.TargetNodeId] = nodeInputs;
            }

            nodeInputs.Add(connection);
        }

        // A jump is also an incoming execution edge. Register even the first
        // ordinary visit, since a later Sequence path can jump back to it.
        GraphRuntimeNode[]? legal = null;
        ILookup<string, GraphRuntimeNode>? titles = null, numbers = null;
        foreach (var jump in nodes.Where(n => n.NodeKind == NodeKind.ToDo))
        {
            var key = ReadJump(jump);
            _jumpKeys[jump.Id] = key;
            if (_jumpTargets.ContainsKey(key)) continue;
            GraphRuntimeNode[] candidates;
            if (key is { Title: { } title, Number: { } number })
                candidates = FindNodesByTitleAndNumber(title, number)
                    .Where(n => NodeTraits.IsToDoTarget(n.NodeKind)).ToArray();
            else
            {
                // Do not discard the known half of a wired jump. The same
                // exact, ordinal matching is used by the runtime lookup.
                legal ??= nodes.Where(n => NodeTraits.IsToDoTarget(n.NodeKind) &&
                    !string.IsNullOrWhiteSpace(n.NodeNumber)).ToArray();
                candidates = key switch
                {
                    { Title: { } t } => (titles ??= legal.ToLookup(n => n.Title, StringComparer.Ordinal))[t].ToArray(),
                    { Number: { } i } => (numbers ??= legal.ToLookup(n => n.NodeNumber, StringComparer.Ordinal))[i].ToArray(),
                    _ => legal
                };
            }
            _jumpTargets.Add(key, candidates);
            foreach (var target in candidates) _joins.Add(target.Id);
        }
    }

    internal JumpFilter FilterFor(GraphRuntimeNode jump) => _jumpKeys[jump.Id];
    internal IReadOnlyList<GraphRuntimeNode> PossibleTargets(GraphRuntimeNode jump) => _jumpTargets[FilterFor(jump)];

    // Null means dynamic, not missing. Only fold text literals and transparent
    // reroutes; never consume a variable, random stream or device during F7.
    internal (string Title, string NodeNumber)? StaticJump(GraphRuntimeNode jump)
    {
        var key = FilterFor(jump);
        return key is { Title: { } title, Number: { } number } ? (title, number) : null;
    }

    private JumpFilter ReadJump(GraphRuntimeNode jump)
    {
        string? Read(string pin, string fallback)
        {
            var wire = GetInputConnection(jump.Id, pin);
            if (wire == null) return fallback.Trim();
            for (int depth = 0; depth < 128; depth++)
            {
                var source = GetNode(wire.SourceNodeId);
                if (source is null) return null;
                if (source.NodeKind == NodeKind.TextLiteral && wire.SourcePinName == "value")
                {
                    if (GetInputConnection(source.Id, "text") is not { } text)
                        return (source.ValueInputs?.GetValueOrDefault("text") ?? "").Trim();
                    wire = text;
                }
                else if (source.NodeKind == NodeKind.Reroute && GetInputConnection(source.Id, "in") is { } input)
                    wire = input;
                else return null;
            }
            return null;
        }
        var title = Read("target_title", jump.TargetNodeTitle);
        var number = Read("target_number", jump.TargetNodeNumber);
        if ((title?.Length == 0 || number?.Length == 0) && !HasInputConnection(jump.Id, "target_title") &&
            !HasInputConnection(jump.Id, "target_number") && jump.TargetNodeId is { } id && GetNode(id) is { } target)
            return new(target.Title, target.NodeNumber);
        return new(title, number);
    }

    public GraphRuntimeNode? FirstNode(NodeKind kind) =>
        _firstNodeByKind.TryGetValue(kind, out var node) ? node : null;

    public GraphRuntimeNode? GetNode(string nodeId) =>
        _nodesById.TryGetValue(nodeId, out var node) ? node : null;

    public GraphRuntimeNode? GetNodeByNumber(string nodeNumber) =>
        _nodesByNumber.TryGetValue(nodeNumber, out var node) ? node : null;

    public IReadOnlyList<GraphRuntimeNode> FindNodesByTitleAndNumber(string title, string nodeNumber) =>
        _nodesByTitleAndNumber.TryGetValue(new NodeTitleNumberKey(title, nodeNumber), out var nodes) ? nodes : [];

    public GraphRuntimeNode? GetCustomEvent(string customEventId) =>
        _customEventsById.TryGetValue(customEventId, out var node) ? node : null;

    public GraphRuntimeConnection? GetExecutionConnection(string sourceNodeId, string sourcePinName) =>
        _executionBySource.TryGetValue(new ConnectionKey(sourceNodeId, sourcePinName), out var connection) ? connection : null;

    public bool HasInputConnection(string targetNodeId, string targetPinName) =>
        _inputByTarget.ContainsKey(new ConnectionKey(targetNodeId, targetPinName));

    public GraphRuntimeConnection? GetInputConnection(string targetNodeId, string targetPinName) =>
        _inputByTarget.TryGetValue(new ConnectionKey(targetNodeId, targetPinName), out var connection) ? connection : null;

    public GraphRuntimeConnection? GetInputConnection(string targetNodeId, string targetPinName, PinKind sourceKind) =>
        _inputByTargetAndSourceKind.TryGetValue(new TypedConnectionKey(targetNodeId, targetPinName, sourceKind), out var connection) ? connection : null;

    public IReadOnlyList<GraphRuntimeConnection> GetNonExecutionInputs(string targetNodeId) =>
        _nonExecutionInputsByTargetNode.TryGetValue(targetNodeId, out var connections) ? connections : [];

    private readonly record struct ConnectionKey(string NodeId, string PinName);

    private readonly record struct TypedConnectionKey(string NodeId, string PinName, PinKind SourceKind);

    private readonly record struct NodeTitleNumberKey(string Title, string NodeNumber);
}

public sealed record GraphRuntimeConnection(
    string SourceNodeId,
    string SourcePinName,
    PinKind SourcePinKind,
    string TargetNodeId,
    string TargetPinName,
    PinKind TargetPinKind);

public sealed record RuntimeAssetLibrary(
    IReadOnlyDictionary<string, GraphExecutionPlan> Functions,
    IReadOnlyDictionary<string, RuntimeCustomEventTarget> CustomEvents);

public sealed record RuntimeCustomEventTarget(
    string Id,
    string Name,
    string GraphId,
    GraphExecutionPlan Plan,
    string EntryNodeId);

public sealed record GraphRuntimeParameter(
    string Id,
    string Name,
    GraphParameterType Type,
    string DefaultValue);

/// <summary>
/// 运行时节点数据模型 - 扁平化设计用于执行引擎
/// </summary>
public sealed record GraphRuntimeNode(
    string Id,
    string Title,
    NodeKind NodeKind,
    // FindImage
    string? ImagePath,
    int SimilarityThresholdPercent,
    // MouseClick / Keyboard
    PressReleaseMode OperationMode,
    MouseButton MouseButton,
    // Position (MouseClick, MouseMove)
    double PositionX,
    double PositionY,
    // Delay
    int DelayMs,
    // Keyboard
    string? Key,
    // ScrollWheel
    ScrollWheelAction ScrollAction,
    int ScrollSpeed,
    int ScrollInterval,
    int ScrollDuration,
    // ForLoop
    int LoopCount,
    // If / WhileLoop
    bool ConditionValue,
    // Reroute
    PinKind RoutedKind,
    // StartProgram
    ProgramStartFailureAction FailureAction,
    int RetryCount,
    // SelectWindow
    string? ProcessName)
{
    public VariableBinding? Variable { get; init; }
    public PinKind? ArrayKind { get; init; }
    public IReadOnlyDictionary<string, string>? ValueInputs { get; init; }
    internal GraphCore.TextPattern? Pattern { get; init; }
    public IReadOnlyDictionary<string, double>? NumericInputs { get; init; }
    internal IReadOnlyDictionary<string, string>? PinLabels { get; init; }
    public bool Disabled { get; init; }
    public bool Breakpoint { get; init; }

    public bool UseFindImageRegion { get; init; }

    public string? SourceImagePath { get; init; }

    public ImageSearchSourceMode ImageSearchSourceMode { get; init; } = ImageSearchSourceMode.RealtimeScreenshot;

    public double FindImageRegionX { get; init; }

    public double FindImageRegionY { get; init; }

    public double FindImageRegionWidth { get; init; }

    public double FindImageRegionHeight { get; init; }
    public ImageMatchAlgorithm FindImageAlgorithm { get; init; }
    public bool FindImageMultiScale { get; init; }
    public int FindImageMaxMatches { get; init; } = 1;

    public string? ProgramPath { get; init; }

    public int WaitTimeoutMs { get; init; }

    public string? PrintLogMessage { get; init; }

    public WhileLoopMode WhileLoopMode { get; init; } = WhileLoopMode.Finite;

    public int MaxIterations { get; init; }

    public string? Text { get; init; }

    public string? Text2 { get; init; }

    public string? Text3 { get; init; }

    public double Number { get; init; }

    public double Number2 { get; init; }

    public double Number3 { get; init; }

    public double Number4 { get; init; }

    public bool Flag { get; init; }

    public int VariadicInputCount { get; init; } = 2;

    public IReadOnlyDictionary<string, string> VariadicInputDefaults { get; init; } = new Dictionary<string, string>();

    public int ThreadOutputCount { get; init; } = 2;

    public int TriggerCount { get; init; } = 1;

    public int TriggerIntervalMs { get; init; } = 1000;

    public bool HasManualPosition { get; init; }

    public string? FunctionId { get; init; }

    public string? CustomEventId { get; init; }

    public string NodeNumber { get; init; } = string.Empty;

    public string TargetNodeTitle { get; init; } = string.Empty;

    public string TargetNodeNumber { get; init; } = string.Empty;

    public string? TargetNodeId { get; init; }

    public bool ReturnAfterTarget { get; init; }

    public IReadOnlyList<GraphRuntimeParameter> Parameters { get; init; } = [];

    public IReadOnlyList<GraphRuntimeParameter> OutputParameters { get; init; } = [];

    public static GraphRuntimeNode ForStart(string id, string title) =>
        new(id, title, NodeKind.Start, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null);

    public static GraphRuntimeNode ForFindImage(
        string id,
        string title,
        string imagePath,
        string sourceImagePath,
        ImageSearchSourceMode sourceMode,
        int similarityThresholdPercent,
        bool useRegion,
        double regionX,
        double regionY,
        double regionWidth,
        double regionHeight) =>
        new(id, title, NodeKind.FindImage, imagePath, similarityThresholdPercent, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            SourceImagePath = sourceImagePath,
            ImageSearchSourceMode = sourceMode,
            UseFindImageRegion = useRegion,
            FindImageRegionX = regionX,
            FindImageRegionY = regionY,
            FindImageRegionWidth = regionWidth,
            FindImageRegionHeight = regionHeight,
        };

    public static GraphRuntimeNode ForMouseClick(string id, string title, PressReleaseMode operationMode, MouseButton mouseButton, double positionX, double positionY, bool hasManualPosition, int triggerCount, int triggerIntervalMs) =>
        new(id, title, NodeKind.MouseClick, null, 0, operationMode, mouseButton, positionX, positionY, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            HasManualPosition = hasManualPosition,
            TriggerCount = triggerCount < 0 ? 1 : triggerCount,
            TriggerIntervalMs = Math.Max(1, triggerIntervalMs),
        };

    public static GraphRuntimeNode ForDelay(string id, string title, int delayMs) =>
        new(id, title, NodeKind.Delay, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, delayMs, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null);

    public static GraphRuntimeNode ForMouseMove(string id, string title, double positionX, double positionY, bool hasManualPosition) =>
        new(id, title, NodeKind.MouseMove, null, 0, PressReleaseMode.Press, MouseButton.Left, positionX, positionY, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            HasManualPosition = hasManualPosition,
        };

    public static GraphRuntimeNode ForKeyboard(string id, string title, PressReleaseMode operationMode, string key, int triggerCount, int triggerIntervalMs) =>
        new(id, title, NodeKind.Keyboard, null, 0, operationMode, MouseButton.Left, 0, 0, 0, key, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            TriggerCount = triggerCount < 0 ? 1 : triggerCount,
            TriggerIntervalMs = Math.Max(1, triggerIntervalMs),
        };

    public static GraphRuntimeNode ForKeyChord(string id, string title, string chord, PressReleaseMode operationMode, int triggerCount, int triggerIntervalMs) =>
        new(id, title, NodeKind.KeyChord, null, 0, operationMode, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            Text = chord,
            TriggerCount = triggerCount < 0 ? 1 : triggerCount,
            TriggerIntervalMs = Math.Max(1, triggerIntervalMs),
        };

    public static GraphRuntimeNode ForScrollWheel(string id, string title, ScrollWheelAction scrollAction, int scrollSpeed, int scrollInterval, int scrollDuration) =>
        new(id, title, NodeKind.ScrollWheel, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, scrollAction, scrollSpeed, scrollInterval, scrollDuration, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null);

    public static GraphRuntimeNode ForIf(string id, string title, bool conditionValue) =>
        new(id, title, NodeKind.If, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, conditionValue, PinKind.Execution, ProgramStartFailureAction.None, 0, null);

    public static GraphRuntimeNode ForForLoop(string id, string title, int loopCount, bool endConditionValue) =>
        new(id, title, NodeKind.ForLoop, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, loopCount, endConditionValue, PinKind.Execution, ProgramStartFailureAction.None, 0, null);

    public static GraphRuntimeNode ForWhileLoop(string id, string title, bool conditionValue, WhileLoopMode loopMode,
        int maxIterations) =>
        new(id, title, NodeKind.WhileLoop, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0,
            0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0,
            conditionValue, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            WhileLoopMode = loopMode,
            MaxIterations = maxIterations,
        };

    public static GraphRuntimeNode ForReroute(string id, string title, PinKind routedKind) =>
        new(id, title, NodeKind.Reroute, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, routedKind, ProgramStartFailureAction.None, 0, null);

    public static GraphRuntimeNode ForToDo(
        string id,
        string title,
        string targetNodeTitle,
        string targetNodeNumber,
        string? targetNodeId,
        bool returnAfterTarget) =>
        new(id, title, NodeKind.ToDo, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            TargetNodeTitle = targetNodeTitle,
            TargetNodeNumber = targetNodeNumber,
            TargetNodeId = targetNodeId,
            ReturnAfterTarget = returnAfterTarget,
        };

    public static GraphRuntimeNode ForMultiThread(string id, string title, int threadOutputCount) =>
        new(id, title, NodeKind.MultiThread, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            ThreadOutputCount = Math.Max(2, threadOutputCount),
        };

    public static GraphRuntimeNode ForPrintLog(string id, string title, string message) =>
        new(id, title, NodeKind.PrintLog, null, 0, PressReleaseMode.Press, MouseButton.Left,
            0, 0, 0, null, ScrollWheelAction.ScrollForward, 0, 100, 1000,
            0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            PrintLogMessage = message,
        };

    public static GraphRuntimeNode ForStartProgram(string id, string title, string programPath, int waitTimeoutMs,
        ProgramStartFailureAction failureAction, int retryCount) =>
        new(id, title, NodeKind.StartProgram, null, 0, PressReleaseMode.Press, MouseButton.Left,
            0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000,
            0, false, PinKind.Execution, failureAction, retryCount, null)
        {
            ProgramPath = programPath,
            WaitTimeoutMs = waitTimeoutMs,
        };

    public static GraphRuntimeNode ForSelectWindow(string id, string title, string processName) =>
        new(id, title, NodeKind.SelectWindow, null, 0, PressReleaseMode.Press, MouseButton.Left,
            0, 0, 0, null, ScrollWheelAction.ScrollForward, 0, 100, 1000,
            0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, processName);

    public static GraphRuntimeNode ForCommon(
        string id,
        string title,
        NodeKind kind,
        string text,
        string text2,
        string text3,
        double number,
        double number2,
        double number3,
        double number4,
        bool flag,
        int variadicInputCount = 2,
        IReadOnlyDictionary<string, string>? variadicInputDefaults = null) =>
        new(id, title, kind, null, 0, PressReleaseMode.Press, MouseButton.Left,
            0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000,
            0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            Text = text,
            Text2 = text2,
            Text3 = text3,
            Number = number,
            Number2 = number2,
            Number3 = number3,
            Number4 = number4,
            Flag = flag,
            VariadicInputCount = Math.Max(2, variadicInputCount),
            VariadicInputDefaults = variadicInputDefaults?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) ?? new Dictionary<string, string>(),
        };

    public static GraphRuntimeNode ForAssetNode(
        string id,
        string title,
        NodeKind kind,
        IEnumerable<GraphParameterDefinition>? parameters = null) =>
        new(id, title, kind, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            Parameters = ToRuntimeParameters(parameters),
        };

    public static GraphRuntimeNode ForFunctionCall(
        string id,
        string title,
        string functionId,
        IEnumerable<GraphParameterDefinition>? parameters = null,
        IEnumerable<GraphParameterDefinition>? outputParameters = null) =>
        new(id, title, NodeKind.FunctionCall, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            FunctionId = functionId,
            Parameters = ToRuntimeParameters(parameters),
            OutputParameters = ToRuntimeParameters(outputParameters),
        };

    public static GraphRuntimeNode ForCustomEvent(
        string id,
        string title,
        string customEventId,
        IEnumerable<GraphParameterDefinition>? parameters = null) =>
        new(id, title, NodeKind.CustomEvent, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            CustomEventId = customEventId,
            Parameters = ToRuntimeParameters(parameters),
        };

    public static GraphRuntimeNode ForCustomEventCall(
        string id,
        string title,
        string customEventId,
        IEnumerable<GraphParameterDefinition>? parameters = null) =>
        new(id, title, NodeKind.CustomEventCall, null, 0, PressReleaseMode.Press, MouseButton.Left, 0, 0, 0, null, ScrollWheelAction.ScrollForward, 120, 100, 1000, 0, false, PinKind.Execution, ProgramStartFailureAction.None, 0, null)
        {
            CustomEventId = customEventId,
            Parameters = ToRuntimeParameters(parameters),
        };

    private static IReadOnlyList<GraphRuntimeParameter> ToRuntimeParameters(IEnumerable<GraphParameterDefinition>? parameters) =>
        parameters?
            .Select(parameter => new GraphRuntimeParameter(parameter.Id, parameter.Name, parameter.Type, parameter.DefaultValue))
            .ToList()
        ?? [];
}

public enum GraphExecutionStatus
{
    Completed,
    FatalStop,
}

public sealed record GraphExecutionResult
{
    public GraphExecutionResult(GraphExecutionStatus status, string message)
    {
        Status = status;
        Message = message;
    }

    public GraphExecutionResult(bool success, string message, bool continueExecution = true)
        : this(ToStatus(success, continueExecution), message)
    {
    }

    public GraphExecutionStatus Status { get; }

    public string Message { get; }

    public bool Success => Status == GraphExecutionStatus.Completed;

    public bool ContinueExecution => Status != GraphExecutionStatus.FatalStop;

    // Cleanup can fail after a stop has already been acknowledged. Preserve
    // that distinction without matching localized diagnostic strings.
    internal bool InputFailure { get; private init; }

    internal static GraphExecutionResult InputFault(string message) =>
        new(GraphExecutionStatus.FatalStop, message) { InputFailure = true };

    public static GraphExecutionResult Completed(string message) =>
        new(GraphExecutionStatus.Completed, message);

    public static GraphExecutionResult Fatal(string message) =>
        new(GraphExecutionStatus.FatalStop, message);

    private static GraphExecutionStatus ToStatus(bool success, bool continueExecution)
    {
        if (success != continueExecution)
        {
            throw new ArgumentException(
                "Graph execution success and continuation flags must describe the same terminal state.");
        }

        return success ? GraphExecutionStatus.Completed : GraphExecutionStatus.FatalStop;
    }
}
