namespace AutomationStudioWpf.Runtime;

// The static interpreter records only finite traversals of otherwise
// unlimited While nodes. A bound is scoped to the exact compiled graph and
// asset library, never a title or a workspace ID shared by another script.
internal sealed class LoopBounds(GraphExecutionPlan main, RuntimeAssetLibrary assets)
{
    private readonly Dictionary<GraphExecutionPlan, Dictionary<string, long>> _limits =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<GraphExecutionPlan, Dictionary<string, int>> _chains =
        new(ReferenceEqualityComparer.Instance);

    internal bool Matches(GraphExecutionPlan plan, RuntimeAssetLibrary library) =>
        ReferenceEquals(plan, main) && ReferenceEquals(library, assets);

    internal void Record(GraphExecutionPlan plan, string node, long iterations)
    {
        if (iterations <= 1) return;
        if (!_limits.TryGetValue(plan, out var nodes)) _limits[plan] = nodes = new(StringComparer.Ordinal);
        nodes[node] = Math.Max(nodes.GetValueOrDefault(node), iterations);
    }

    internal bool Permits(GraphExecutionPlan plan, string node, int completed) =>
        _limits.TryGetValue(plan, out var nodes) && completed < nodes.GetValueOrDefault(node);

    // The visit count is local to one execution chain. A bounded path cannot
    // enter an input-bearing site more times than its distinct states in the
    // proof. Non-terminating input components invalidate the entire proof.
    internal void RecordChain(GraphExecutionPlan plan, IEnumerable<string> ids)
    {
        var visits = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (!plan.Index.CanReenter(id)) continue;
            int total = visits[id] = 1 + visits.GetValueOrDefault(id);
            if (total < 2) continue;
            if (!_chains.TryGetValue(plan, out var sites)) _chains.Add(plan, sites = new(StringComparer.Ordinal));
            sites[id] = Math.Max(sites.GetValueOrDefault(id), total);
        }
    }

    internal bool PermitsEntry(GraphExecutionPlan plan, string node, int occurrence) =>
        _chains.TryGetValue(plan, out var sites) && occurrence <= sites.GetValueOrDefault(node);
}

// One policy per configured invocation. ExecutionContext carries it through the
// WPF await/Task.Run boundary. ExecutionHolds captures it once per graph run;
// child graphs and parallel workers share that run, not any other script.
internal sealed class HotkeyInputGuard : IDisposable
{
    private static readonly AsyncLocal<HotkeyInputGuard?> Ambient = new();
    private readonly HotkeyInputGuard? _previous = Ambient.Value;
    private readonly CancellationTokenSource? _stop;
    private string? _reason;
    private volatile bool _disposed;

    internal static HotkeyInputGuard? Current => Ambient.Value is { _disposed: false } active ? active : null;
    internal string? Reason => Volatile.Read(ref _reason);
    internal CancellationToken Token { get; }

    private readonly Func<GraphExecutionPlan, RuntimeAssetLibrary, LoopBounds?>? _resolve;

    internal Lazy<LoopBounds?>? ForGraph(GraphExecutionPlan plan, RuntimeAssetLibrary assets) =>
        _resolve == null ? null : new(() => _resolve(plan, assets));

    internal HotkeyInputGuard(bool protect, CancellationToken cancellation,
        Func<GraphExecutionPlan, RuntimeAssetLibrary, LoopBounds?>? resolve = null)
    {
        _resolve = resolve;
        if (protect) _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Token = _stop?.Token ?? cancellation;
        // Also mask any enclosing policy for an explicitly started manual run.
        Ambient.Value = protect ? this : null;
    }

    internal void Reject(string title, string reason)
    {
        if (_disposed || _stop == null) return;
        Token.ThrowIfCancellationRequested();
        var message = $"输入保护已停止脚本：「{title}」{reason}。请设置独立的终止热键或按时长运行。";
        // Cancel the root, not just the current worker. A normal node failure
        // could be handled by a fork's failure pin and continue sending input.
        if (Interlocked.CompareExchange(ref _reason, message, null) == null)
            _stop.Cancel();
        throw new OperationCanceledException(message, Token);
    }

    public void Dispose()
    {
        _disposed = true;
        Ambient.Value = _previous;
        _stop?.Dispose();
    }
}
