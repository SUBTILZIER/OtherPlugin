using System.Threading;

namespace AutomationStudioWpf.Adapters;

internal static class RuntimeExecutionInputContext
{
    private static readonly AsyncLocal<Scope?> CurrentExecution = new();

    // Mark only this process's own output so a script cannot retrigger itself or a second script.
    internal static readonly IntPtr OutputTag = new(0x4E4D000000000000L | (uint)Environment.ProcessId);

    public static Guid CurrentExecutionId => CurrentExecution.Value?.Id ?? Guid.Empty;
    internal static CancellationToken RunToken => CurrentExecution.Value?.Token ?? default;
    internal static Runtime.ExecutionHolds? Holds => CurrentExecution.Value?.Holds;

    // Always attempt the rest of the releases, even when a driver rejects
    // one key/button. Report the failure only after cleanup has completed.
    internal static void ReleaseEach<T>(IEnumerable<T> held, Action<T> release)
    {
        List<Exception>? failures = null;
        foreach (var item in held)
        {
            try { release(item); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures != null) throw new AggregateException("释放输入失败。", failures);
    }

    public static IDisposable Enter(Guid executionId, CancellationToken token = default, Runtime.ExecutionHolds? holds = null)
    {
        var scope = new Scope(executionId, token, holds, CurrentExecution.Value);
        CurrentExecution.Value = scope;
        return scope;
    }

    private sealed class Scope(Guid id, CancellationToken token, Runtime.ExecutionHolds? holds, Scope? previous) : IDisposable
    {
        internal Guid Id { get; } = id;
        internal CancellationToken Token { get; } = token;
        internal Runtime.ExecutionHolds? Holds { get; } = holds;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                CurrentExecution.Value = previous;
        }
    }
}

internal interface IExecutionScopedInputAdapter
{
    void ReleaseExecution(Guid executionId);

    void ReleaseAllExecutions();
}
