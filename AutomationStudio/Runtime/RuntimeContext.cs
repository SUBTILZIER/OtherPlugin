using System.Drawing;
using System.Threading;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

/// <summary>
/// Runtime value bag for node outputs and connected input resolution.
/// Keeps key formatting centralized instead of scattering "{node}:{pin}" strings.
/// </summary>
public sealed class RuntimeContext : IDisposable
{
    private static readonly object RemovedValueMarker = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, object> _values = [];
    private readonly ThreadLocal<HashSet<string>> _activePureNodes = new(() => new HashSet<string>(StringComparer.Ordinal));
    private readonly ThreadLocal<HashSet<string>> _activeResolvedConnections = new(() => new HashSet<string>(StringComparer.Ordinal));
    private bool _disposed;
    // Derived values are recalculated on each action. Only the random draw
    // itself can be reused by different actions with the same inputs.
    private HashSet<string>? _evaluated;
    // Branches inherit a draw on first read. Later polls/back edges must
    // advance that same stream, not restart a new generator from its seed.
    private readonly RandomStreams _streams;
    private readonly RandomSamples _rootSamples;
    public RuntimeContext() : this(new RandomStreams(), new FlowScope()) { }
    private RuntimeContext(RandomStreams streams, FlowScope flow)
    {
        _streams = streams;
        _rootSamples = new RandomSamples(streams);
        _flow = flow;
    }
    // Bound/count/array inputs are evaluated on entry, before the first
    // iteration. They belong to the enclosing pass, not to the first guard.
    internal RandomSamples Samples => _iteration switch
    {
        { Number: > 0 } active => active.Samples,
        { Parent: { } outer } => outer.Samples,
        _ => _rootSamples
    };
    private int? _branchIteration;
    internal int? IterationNumber => _iteration?.Number ?? _branchIteration;

    internal void BeginDataEvaluation(bool freshPoll = false)
    {
        Samples.ResampleReads = freshPoll;
        _evaluated ??= new(StringComparer.Ordinal);
        _evaluated.Clear();
    }

    internal bool WasEvaluated(string id) => _evaluated?.Contains(id) == true;
    internal DebugInputCapture? Observation { get; set; }
    internal Action<string>? PreviewRead { get; set; }
    internal bool UsedInitialVariable { get; set; }

    internal RuntimeVariables Variables { get; private init; } = new();
    internal HashSet<string> ActiveLoops { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> ActiveSequences { get; } = new(StringComparer.Ordinal);
    // A port has one owner per invocation. Forks run independently, but the
    // next visit to that port in a loop resumes its own gates after the join.
    private sealed class FlowScope
    {
        internal readonly Dictionary<string, FlowMemory> Gates = new(StringComparer.Ordinal);
        private Dictionary<(string Node, string Port), FlowScope>? _branches;
        internal FlowScope Branch(string node, string port)
        {
            _branches ??= [];
            if (!_branches.TryGetValue((node, port), out var branch))
                _branches.Add((node, port), branch = new());
            return branch;
        }
    }
    private readonly FlowScope _flow;
    internal Dictionary<string, FlowMemory> FlowStates => _flow.Gates;
    internal bool Returned { get; set; }
    internal NodeKind? LoopSignal { get; set; }

    // Only values produced in the body expire. Inputs evaluated before the loop
    // and the variable store belong to the enclosing execution context.
    private sealed class IterationFrame(string loopId, IterationFrame? parent, RandomSamples samples)
    {
        internal string Id { get; } = loopId;
        internal IterationFrame? Parent { get; } = parent;
        internal int Number { get; set; }
        internal RandomSamples Samples { get; } = samples;
        internal HashSet<string> Writes { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, object>? Previous { get; set; }
    }

    private IterationFrame? _iteration;

    // Track the producer of a value, not merely which keys were touched on
    // the previous pass. A Sequence may enter the same loop from two chains.
    // An intervening write outside it must survive the second entry.
    private sealed record Origin(string Id, Origin? Parent, bool IsJoin = false)
    {
        internal bool Includes(string id, bool join)
        {
            for (Origin? p = this; p != null; p = p.Parent)
                if (p.Id == id && p.IsJoin == join) return true;
            return false;
        }
    }
    private Origin? _scope;
    // Shared by forks only to skip unnecessary scans on a first visit.
    // Actual output ownership and invalidation remain local to each path.
    private System.Collections.Concurrent.ConcurrentDictionary<string, byte> SeenEntries { get; init; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Origin> _owners = new(StringComparer.Ordinal);
    private sealed class OutputMap : Dictionary<string, object>
    {
        internal readonly object Identity = new();
        internal readonly Dictionary<string, Origin> Owners = new(StringComparer.Ordinal);
    }
    private HashSet<string>? _forkWrites;
    internal HashSet<string>? BranchActions { get; private init; }
    private object? _mergeIdentity;
    private HashSet<string>? _mergedKeys;

    // A backwards execution wire or ToDo can also form a loop without a
    // loop node. Start tracking lazily at potential return points, not on
    // ordinary straight-line scripts. Stamps are local to this context.
    private long _clock;
    private Dictionary<string, long>? _writes;
    private Dictionary<string, (long Start, long End)>? _jumpResults;

    private void Store(string key, object value, Origin? owner)
    {
        _values[key] = value;
        if (owner is null) _owners.Remove(key);
        else _owners[key] = owner;
        _forkWrites?.Add(key);
        if (_writes != null) _writes[key] = ++_clock;
    }

    internal long MarkOutputBoundary()
    {
        _writes ??= new(StringComparer.Ordinal);
        return ++_clock;
    }

    internal void DiscardSince(long start, long end = long.MaxValue)
    {
        // An execution wire or a returning ToDo can revisit an action
        // without going through a For/While node.
        Samples.Clear();
        lock (_gate)
        {
            if (_writes == null) return;
            foreach (var pair in _writes)
            {
                if (pair.Value <= start || pair.Value > end) continue;
                _values.Remove(pair.Key);
                _writes.Remove(pair.Key);
            }
        }
    }

    internal long BeginReturnTarget(string id)
    {
        _jumpResults ??= new(StringComparer.Ordinal);
        if (_jumpResults.Remove(id, out var prior)) DiscardSince(prior.Start, prior.End);
        return MarkOutputBoundary();
    }

    internal void EndReturnTarget(string id, long start) => _jumpResults![id] = (start, _clock);

    private void Invalidate(string id, bool join)
    {
        lock (_gate)
        {
            foreach (var (key, owner) in _owners)
            {
                if (!owner.Includes(id, join)) continue;
                _values.Remove(key);
                _owners.Remove(key);
            }
        }
    }

    // Sequence paths run in separate ExecuteFromNode calls. Their input
    // values survive, but revisiting a shared entry invalidates everything
    // that its previous invocation produced, including forked outputs.
    internal readonly struct ExecutionPath(RuntimeContext context) : IDisposable
    {
        private readonly Origin? _caller = context._scope;
        internal void Enter(string id)
        {
            if (context.SeenEntries.TryAdd(id, 0))
            {
                context._scope = new Origin(id, context._scope, true);
                return;
            }
            var outer = context._scope;
            for (var p = outer; p != null && !ReferenceEquals(p, _caller); p = p.Parent)
                if (p.IsJoin && p.Id == id) { outer = p.Parent; break; }
            context.Invalidate(id, true);
            context._scope = new Origin(id, outer, true);
        }
        public void Dispose() => context._scope = _caller;
    }

    internal void EnterLoop(string id)
    {
        Invalidate(id, false);
        _scope = new Origin(id, _scope);
        _iteration = new IterationFrame(id, _iteration, Samples.FreshPass());
    }

    internal void LeaveLoop()
    {
        var inner = _iteration!;
        _scope = _scope!.Parent;
        _iteration = inner.Parent;
        // A completion consumer can inspect the last check. If this was
        // nested, the enclosing pass instead resumes with its own samples.
        if (_iteration == null) inner.Samples.CopyTo(_rootSamples);
        // The final inner results are valid in this outer pass, never the next one.
        _iteration?.Writes.UnionWith(inner.Writes);
    }

    internal void PrepareIteration(bool hasCondition)
    {
        var frame = _iteration!;
        frame.Number++;
        frame.Samples.Clear();
        BeginDataEvaluation();
        lock (_gate)
        {
            // Do not let a condition itself read the previous body's transient
            // values. Only retain a copy when a condition could end the loop here.
            foreach (var key in frame.Writes)
                if (_values.Remove(key, out var value) && hasCondition)
                    (frame.Previous ??= new(StringComparer.Ordinal))[key] = value;
            frame.Writes.Clear();
        }
    }

    internal void FinishCondition(bool exit)
    {
        var frame = _iteration!;
        if (frame.Previous is not { Count: > 0 } prior) return;
        lock (_gate)
        {
            // When no new body runs, completion still exposes the last actual pass.
            if (exit)
                foreach (var (key, value) in prior)
                    if (_values.TryAdd(key, value)) frame.Writes.Add(key);
            prior.Clear();
        }
    }

    // Only immutable literal lists are cached. Wired arrays (including reads
    // of variables written by the loop body) are still resolved for each step.
    private Dictionary<(PinKind Type, string Text), ArrayValue>? _arrays;
    internal ArrayValue ArrayLiteral(PinKind type, string text)
    {
        _arrays ??= [];
        if (_arrays.TryGetValue((type, text), out var value)) return value;
        var parsed = ArrayValue.Parse(type, text);
        if (_arrays.Count < 64) _arrays[(type, text)] = parsed;
        return parsed;
    }

    internal RuntimeContext CreateChild() => new()
    {
        PureNodeResolver = PureNodeResolver,
        Variables = Variables.Child(),
        Holds = Holds,
    };

    // Device actions are serialized by the executor. Functions and branches
    // share this run's holds, not those of other scripts.
    internal ExecutionHolds Holds { get; private init; } = new();
    internal HashSet<string> ParallelAncestors { get; private init; } = new(StringComparer.Ordinal);

    internal Func<GraphExecutionPlan, GraphRuntimeNode, RuntimeContext, bool>? PureNodeResolver { get; set; }

    public void Set(string nodeId, string pinName, object value)
    {
        lock (_gate)
        {
            var key = MakeKey(nodeId, pinName);
            Store(key, value, _scope);
            if (_iteration is { } frame)
            {
                // The loop controls its own index, element and count. A nested
                // loop's control pins are outputs of its parent's body.
                (nodeId == frame.Id ? frame.Parent : frame)?.Writes.Add(key);
            }
        }
    }

    public bool TryGetRaw(string nodeId, string pinName, out object value)
    {
        lock (_gate)
        {
            return _values.TryGetValue(MakeKey(nodeId, pinName), out value!);
        }
    }

    public bool TryGet<T>(string nodeId, string pinName, out T value)
    {
        lock (_gate)
        {
            if (_values.TryGetValue(MakeKey(nodeId, pinName), out object? raw) && raw is T typed)
            {
                value = typed;
                return true;
            }
        }

        value = default!;
        return false;
    }

    internal void Remove(string nodeId, string pinName)
    {
        lock (_gate)
            _values.Remove(MakeKey(nodeId, pinName));
    }

    internal void RemoveNodeOutputs(string nodeId)
    {
        string prefix = $"{nodeId}:";
        lock (_gate)
        {
            foreach (string key in _values.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                _values.Remove(key);
        }
    }

    internal void InvalidateActions(IReadOnlySet<string> actions)
    {
        lock (_gate)
        {
            foreach (string key in _values.Keys)
            {
                int separator = key.LastIndexOf(':');
                if (separator <= 0 || !actions.Contains(key[..separator])) continue;
                _values.Remove(key);
                _owners.Remove(key);
            }
        }
    }

    internal IReadOnlyDictionary<string, object> SnapshotValues()
    {
        lock (_gate)
        {
            var snapshot = new OutputMap();
            foreach (var (key, value) in _values) snapshot.Add(key, value);
            return snapshot;
        }
    }

    internal RuntimeContext Fork(IReadOnlyDictionary<string, object> snapshot, string? node = null, string? port = null,
        ExecutionHolds? branchHolds = null)
    {
        var fork = new RuntimeContext(_streams, node != null && port != null ? _flow.Branch(node, port) : new FlowScope())
        {
            PureNodeResolver = PureNodeResolver,
            Variables = Variables.Fork(),
            SeenEntries = SeenEntries,
            Holds = branchHolds ?? Holds,
            ParallelAncestors = new(ParallelAncestors, StringComparer.Ordinal),
            _branchIteration = IterationNumber,
            _scope = _scope,
            _forkWrites = new(StringComparer.Ordinal),
            BranchActions = node == null ? null : new(StringComparer.Ordinal),
        };
        if (node != null) fork.ParallelAncestors.Add(node);
        fork._rootSamples.Inherit(Samples);

        lock (fork._gate)
        {
            foreach (var pair in snapshot)
                fork._values[pair.Key] = pair.Value;
            foreach (var pair in _owners)
                if (snapshot.ContainsKey(pair.Key)) fork._owners[pair.Key] = pair.Value;
        }

        return fork;
    }

    internal IReadOnlyDictionary<string, object> GetChangesSince(
        IReadOnlyDictionary<string, object> baseline, GraphExecutionPlan? branchPlan = null)
    {
        // Evaluating an expression changes its scratch values, not shared program
        // state. Two branches may legitimately read different random samples.
        bool Transient(string key)
        {
            if (branchPlan is null) return false;
            int separator = key.LastIndexOf(':');
            // Status, message, jump metadata and captured return fields
            // belong to the action's own trace, not to public output pins.
            if (separator >= 0 && key.AsSpan(separator + 1).StartsWith("__", StringComparison.Ordinal))
                return true;
            return separator > 0 && branchPlan.Index.GetNode(key[..separator]) is { } node &&
                   NodeTraits.IsPure(node.NodeKind);
        }
        lock (_gate)
        {
            var changes = new OutputMap();
            foreach (var pair in _values)
            {
                if (_forkWrites?.Contains(pair.Key) != true &&
                    baseline.TryGetValue(pair.Key, out object? before) && SameOutput(before, pair.Value)) continue;
                if (Transient(pair.Key)) continue;
                changes[pair.Key] = pair.Value;
                if (_owners.TryGetValue(pair.Key, out var owner)) changes.Owners[pair.Key] = owner;
            }

            foreach (string removedKey in baseline.Keys.Where(key => !_values.ContainsKey(key) && !Transient(key)))
                changes[removedKey] = RemovedValueMarker;

            return changes;
        }
    }

    private static bool SameOutput(object? a, object? b) => (a, b) switch
    {
        _ when ReferenceEquals(a, b) => true,
        (ArrayValue left, ArrayValue right) => left.SameItems(right),
        (Point[] left, Point[] right) => left.AsSpan().SequenceEqual(right),
        (System.Text.Json.JsonElement left, System.Text.Json.JsonElement right) =>
            System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(left.GetRawText()),
                System.Text.Json.Nodes.JsonNode.Parse(right.GetRawText())),
        _ => Equals(a, b)
    };

    internal bool TryMergeChanges(
        IReadOnlyDictionary<string, object> changes,
        IReadOnlyDictionary<string, object> baseline,
        out string conflictKey)
    {
        lock (_gate)
        {
            // A branch writing back the baseline is still a writer. Track
            // agreement within a join without retaining previous snapshots.
            object identity = baseline is OutputMap snapshot ? snapshot.Identity : baseline;
            if (!ReferenceEquals(_mergeIdentity, identity))
            {
                _mergeIdentity = identity;
                (_mergedKeys ??= new(StringComparer.Ordinal)).Clear();
            }
            foreach (var pair in changes)
            {
                bool removesValue = ReferenceEquals(pair.Value, RemovedValueMarker);
                bool currentExists = _values.TryGetValue(pair.Key, out object? current);
                bool baselineExists = baseline.TryGetValue(pair.Key, out object? before);
                bool changedSinceFork = currentExists != baselineExists || (currentExists && !SameOutput(current, before));
                bool matchesBranch = removesValue ? !currentExists : currentExists && SameOutput(current, pair.Value);
                if ((changedSinceFork || _mergedKeys!.Contains(pair.Key)) && !matchesBranch)
                {
                    conflictKey = pair.Key;
                    return false;
                }
            }

            foreach (var pair in changes)
            {
                _mergedKeys!.Add(pair.Key);
                if (ReferenceEquals(pair.Value, RemovedValueMarker))
                {
                    _values.Remove(pair.Key);
                    _owners.Remove(pair.Key);
                }
                else
                {
                    Store(pair.Key, pair.Value, (changes as OutputMap)?.Owners.GetValueOrDefault(pair.Key) ?? _scope);
                    _iteration?.Writes.Add(pair.Key);
                }
            }
        }

        conflictKey = string.Empty;
        return true;
    }

    public IReadOnlyDictionary<string, object> GetNodeOutputs(string nodeId)
    {
        string prefix = $"{nodeId}:";
        lock (_gate)
        {
            return _values
                .Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                .ToDictionary(
                    pair => pair.Key[prefix.Length..],
                    pair => pair.Value,
                    StringComparer.Ordinal);
        }
    }

    public bool HasInputConnection(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName)
    {
        return plan.Index.HasInputConnection(node.Id, pinName);
    }

    public bool TryResolveInputRaw(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        string pinName,
        out object value,
        out bool hasConnection)
    {
        GraphRuntimeConnection? connection = plan.Index.GetInputConnection(node.Id, pinName);
        hasConnection = connection is not null;
        if (connection is not null && TryResolveConnectionRaw(plan, connection, out value))
            return true;

        value = default!;
        return false;
    }

    public bool TryResolveInputRaw(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        string pinName,
        PinKind sourceKind,
        out object value,
        out bool hasConnection)
    {
        GraphRuntimeConnection? connection = FindInputConnection(plan, node, pinName, sourceKind);
        hasConnection = connection is not null;
        if (connection is not null && TryResolveConnectionRaw(plan, connection, out value))
            return true;

        value = default!;
        return false;
    }

    public bool TryResolveConnectionRaw(GraphExecutionPlan plan, GraphRuntimeConnection connection, out object value)
    {
        PreviewRead?.Invoke(connection.SourceNodeId);
        if (plan.Index.GetNode(connection.SourceNodeId)?.NodeKind == NodeKind.Reroute)
        {
            if (!TryResolveRerouteConnectionRaw(plan, connection, out value)) return false;
        }
        else
        {
            EnsurePureSourceEvaluated(plan, connection);
            if (connection.SourcePinName == "value" &&
                plan.Index.GetNode(connection.SourceNodeId) is { NodeKind: NodeKind.TextToInt or NodeKind.TextToFloat
                    or NodeKind.TextToBoolean or NodeKind.TextToColor or NodeKind.TextToPoint or NodeKind.TextToDate } parser &&
                TryGet<bool>(parser.Id, "valid", out bool valid) && !valid)
                throw new PureNodeEvaluationException($"「{parser.Title}」转换失败，不能直接使用结果。请先用「成功」接分支或选择节点。");
            if (!TryGetRaw(connection.SourceNodeId, connection.SourcePinName, out value))
            {
                if (connection.SourcePinName == GraphCore.IterationCatalog.ConditionExit &&
                    plan.Index.GetNode(connection.SourceNodeId) is { } loop && GraphCore.IterationCatalog.IsLoop(loop.NodeKind))
                    throw new PureNodeEvaluationException($"「{loop.Title}」的「条件退出」只能从「完成」后读取。");
                return false;
            }
        }
        if (connection.SourcePinKind == PinKind.Integer && connection.TargetPinKind == PinKind.Float)
            value = value switch { int i => (double)i, long l => (double)l, _ => value };
        if (ArrayKinds.IsTyped(connection.TargetPinKind) && connection.SourcePinKind == PinKind.Array)
        {
            try { value = ArrayValue.Require(connection.TargetPinKind, value); }
            catch (FormatException e) { throw new PureNodeEvaluationException(e.Message); }
        }
        Observation?.Read(connection, value);
        return true;
    }

    private bool TryResolveRerouteConnectionRaw(GraphExecutionPlan plan, GraphRuntimeConnection connection, out object value)
    {
        value = default!;
        if (plan.Index.GetNode(connection.SourceNodeId) is not { NodeKind: NodeKind.Reroute } rerouteNode ||
            rerouteNode.RoutedKind == PinKind.Execution)
            return false;

        string guardKey = $"{connection.SourceNodeId}.{connection.SourcePinName}->{connection.TargetNodeId}.{connection.TargetPinName}";
        HashSet<string> activeConnections = _activeResolvedConnections.Value!;
        if (activeConnections.Count >= 256) throw new PureNodeEvaluationException("数据转接链过深。");
        if (!activeConnections.Add(guardKey))
            throw new PureNodeEvaluationException($"数据转接点存在环路：{rerouteNode.Title}。");

        try
        {
            GraphRuntimeConnection? incoming = plan.Index.GetInputConnection(rerouteNode.Id, "in");
            if (incoming is null)
                incoming = plan.Index.GetNonExecutionInputs(rerouteNode.Id).FirstOrDefault();

            return incoming is not null && TryResolveConnectionRaw(plan, incoming, out value);
        }
        finally
        {
            activeConnections.Remove(guardKey);
        }
    }

    public bool TryResolvePointInput(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, out Point point, out bool hasConnection)
    {
        if (TryResolveInputRaw(plan, node, pinName, PinKind.Vector2D, out object raw, out hasConnection) && raw is Point typedPoint)
        {
            point = typedPoint;
            return true;
        }

        point = default;
        return false;
    }

    internal bool ReadBoolean(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, bool fallback)
    {
        if (!TryResolveInputRaw(plan, node, pinName, out object raw, out bool wired))
        {
            if (!wired) return fallback;
            var source = plan.Index.GetInputConnection(node.Id, pinName);
            var producer = source == null ? null : plan.Index.GetNode(source.SourceNodeId);
            string label = pinName switch
            {
                "condition" when node.NodeKind != NodeKind.WhileLoop => "判断条件",
                "condition" or "end_condition" => "结束条件",
                _ => "布尔输入"
            };
            throw new PureNodeEvaluationException($"「{node.Title}」的{label}已连接，但「{producer?.Title ?? "上游"}」本次未提供布尔值。请检查执行顺序、分支与循环连线。");
        }
        return raw is bool value ? value :
            throw new PureNodeEvaluationException($"「{node.Title}」的输入 {pinName} 不是布尔值。");
    }

    public bool TryResolveBoolInput(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, out bool value)
    {
        if (TryResolveInputRaw(plan, node, pinName, PinKind.Boolean, out object raw, out _) && raw is bool typedValue)
        {
            value = typedValue;
            return true;
        }

        value = default;
        return false;
    }

    public bool TryResolveBoolInput(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, out bool value, out bool hasConnection)
    {
        if (TryResolveInputRaw(plan, node, pinName, PinKind.Boolean, out object raw, out hasConnection) && raw is bool typedValue)
        {
            value = typedValue;
            return true;
        }

        value = default;
        return false;
    }

    public string ResolveStringInput(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, string? fallback)
    {
        if (TryResolveStringInput(plan, node, pinName, out string value, out bool hasConnection))
            return value;

        if (hasConnection)
            return string.Empty;

        return fallback ?? string.Empty;
    }

    public bool TryResolveStringInput(GraphExecutionPlan plan, GraphRuntimeNode node, string pinName, out string value, out bool hasConnection)
    {
        if (TryResolveInputRaw(plan, node, pinName, out object raw, out hasConnection))
        {
            value = FormatValue(raw);
            return true;
        }

        value = string.Empty;
        return false;
    }

    public static string FormatValue(object? value) => value switch
    {
        null => "null",
        bool b => b ? "True" : "False",
        Point p => $"({p.X}, {p.Y})",
        Point[] points => System.Text.Json.JsonSerializer.Serialize(points.Select(p => new[] { p.X, p.Y })),
        Rectangle r => $"{r.X},{r.Y},{r.Width},{r.Height}",
        Color c => $"#{c.R:X2}{c.G:X2}{c.B:X2}",
        DateTimeOffset t => t.ToString("O"),
        double d => NumberText.Float(d),
        float f => NumberText.Float(f),
        int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
        long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static GraphRuntimeConnection? FindInputConnection(
        GraphExecutionPlan plan,
        GraphRuntimeNode node,
        string pinName,
        PinKind sourceKind)
    {
        return plan.Index.GetInputConnection(node.Id, pinName, sourceKind);
    }

    private void EnsurePureSourceEvaluated(GraphExecutionPlan plan, GraphRuntimeConnection? connection)
    {
        if (connection is null)
            return;
        if (PureNodeResolver is null || plan.Index.GetNode(connection.SourceNodeId) is not { } sourceNode)
            return;
        if (!NodeTraits.IsPure(sourceNode.NodeKind))
            return;
        if (WasEvaluated(sourceNode.Id)) return;
        HashSet<string> activePureNodes = _activePureNodes.Value!;
        if (activePureNodes.Count >= 128)
            throw new PureNodeEvaluationException($"纯运算依赖超过 128 层：{sourceNode.Title}。");
        if (!activePureNodes.Add(sourceNode.Id))
            throw new PureNodeEvaluationException($"纯运算节点存在数据环路：{sourceNode.Title}。");

        try
        {
            if (!PureNodeResolver(plan, sourceNode, this))
                throw new PureNodeEvaluationException($"纯运算节点求值失败：{sourceNode.Title}。");
            _evaluated?.Add(sourceNode.Id);
            Observation?.Computed(sourceNode);
        }
        finally
        {
            activePureNodes.Remove(sourceNode.Id);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _activePureNodes.Dispose();
        _activeResolvedConnections.Dispose();
    }

    private static string MakeKey(string nodeId, string pinName) => $"{nodeId}:{pinName}";
}
