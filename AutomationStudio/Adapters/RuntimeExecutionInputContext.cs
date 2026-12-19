using System.Threading;

namespace AutomationStudioWpf.Adapters;

internal static class RuntimeExecutionInputContext
{
    private static readonly AsyncLocal<Guid?> CurrentExecution = new();

    // Mark only this process's own output so a script cannot retrigger itself or a second script.
    internal static readonly IntPtr OutputTag = new(0x4E4D000000000000L | (uint)Environment.ProcessId);

    public static Guid CurrentExecutionId => CurrentExecution.Value ?? Guid.Empty;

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

    public static IDisposable Enter(Guid executionId)
    {
        Guid? previous = CurrentExecution.Value;
        CurrentExecution.Value = executionId;
        return new Scope(previous);
    }

    private sealed class Scope(Guid? previous) : IDisposable
    {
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
