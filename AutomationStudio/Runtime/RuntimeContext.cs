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

    internal RuntimeVariables Variables { get; private init; } = new();

    internal RuntimeContext CreateChild() => new()
    {
        PureNodeResolver = PureNodeResolver,
        Variables = Variables.Child(),
    };

    internal Func<GraphExecutionPlan, GraphRuntimeNode, RuntimeContext, bool>? PureNodeResolver { get; set; }

    public void Set(string nodeId, string pinName, object value)
    {
        lock (_gate)
        {
            _values[MakeKey(nodeId, pinName)] = value;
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

    internal IReadOnlyDictionary<string, object> SnapshotValues()
    {
        lock (_gate)
        {
            return new Dictionary<string, object>(_values, StringComparer.Ordinal);
        }
    }

    internal RuntimeContext Fork(IReadOnlyDictionary<string, object> snapshot)
    {
        var fork = new RuntimeContext
        {
            PureNodeResolver = PureNodeResolver,
            Variables = Variables.Fork(),
        };

        lock (fork._gate)
        {
            foreach (var pair in snapshot)
                fork._values[pair.Key] = pair.Value;
        }

        return fork;
    }

    internal IReadOnlyDictionary<string, object> GetChangesSince(IReadOnlyDictionary<string, object> baseline)
    {
        lock (_gate)
        {
            var changes = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in _values)
            {
                if (!baseline.TryGetValue(pair.Key, out object? before) || !Equals(before, pair.Value))
                    changes[pair.Key] = pair.Value;
            }

            foreach (string removedKey in baseline.Keys.Where(key => !_values.ContainsKey(key)))
                changes[removedKey] = RemovedValueMarker;

            return changes;
        }
    }

    internal bool TryMergeChanges(
        IReadOnlyDictionary<string, object> changes,
        IReadOnlyDictionary<string, object> baseline,
        out string conflictKey)
    {
        lock (_gate)
        {
            foreach (var pair in changes)
            {
                bool removesValue = ReferenceEquals(pair.Value, RemovedValueMarker);
                bool currentExists = _values.TryGetValue(pair.Key, out object? current);
                bool baselineExists = baseline.TryGetValue(pair.Key, out object? before);
                bool changedSinceFork = currentExists != baselineExists || (currentExists && !Equals(current, before));
                bool matchesBranch = removesValue ? !currentExists : currentExists && Equals(current, pair.Value);
                if (changedSinceFork && !matchesBranch)
                {
                    conflictKey = pair.Key;
                    return false;
                }
            }

            foreach (var pair in changes)
            {
                if (ReferenceEquals(pair.Value, RemovedValueMarker))
                    _values.Remove(pair.Key);
                else
                    _values[pair.Key] = pair.Value;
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
        if (TryResolveRerouteConnectionRaw(plan, connection, out value))
            return true;

        EnsurePureSourceEvaluated(plan, connection);
        return TryGetRaw(connection.SourceNodeId, connection.SourcePinName, out value);
    }

    private bool TryResolveRerouteConnectionRaw(GraphExecutionPlan plan, GraphRuntimeConnection connection, out object value)
    {
        value = default!;
        if (plan.Index.GetNode(connection.SourceNodeId) is not { NodeKind: NodeKind.Reroute } rerouteNode ||
            rerouteNode.RoutedKind == PinKind.Execution)
            return false;

        string guardKey = $"{connection.SourceNodeId}.{connection.SourcePinName}->{connection.TargetNodeId}.{connection.TargetPinName}";
        HashSet<string> activeConnections = _activeResolvedConnections.Value!;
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
        double d => d.ToString("G", System.Globalization.CultureInfo.InvariantCulture),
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
        HashSet<string> activePureNodes = _activePureNodes.Value!;
        if (!activePureNodes.Add(sourceNode.Id))
            throw new PureNodeEvaluationException($"纯运算节点存在数据环路：{sourceNode.Title}。");

        try
        {
            if (!PureNodeResolver(plan, sourceNode, this))
                throw new PureNodeEvaluationException($"纯运算节点求值失败：{sourceNode.Title}。");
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
