namespace AutomationStudioWpf.Adapters;

internal static class RuntimeShutdownGate
{
    // Process lifetime; shutdown is irreversible. Signal first, and wake
    // blocked work off the dispatcher (a callback may need that dispatcher).
    private static readonly CancellationTokenSource Shutdown = new();

    public static bool IsShutdownStarted => Shutdown.IsCancellationRequested;
    internal static CancellationToken Token => Shutdown.Token;

    public static void BeginShutdown() => _ = SignalShutdownAsync();

    private static async Task SignalShutdownAsync()
    {
        try { await Shutdown.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException error) { System.Diagnostics.Trace.TraceError(error.ToString()); }
    }

    public static void ThrowIfShutdownStarted()
    {
        if (IsShutdownStarted)
            throw new OperationCanceledException("应用正在退出，已停止运行脚本。", Token);
    }
}
