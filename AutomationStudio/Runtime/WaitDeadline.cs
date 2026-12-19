using System.Diagnostics;

namespace AutomationStudioWpf.Runtime;

// One monotonic budget per wait action. Never begin a new poll after expiry,
// and recheck after external work so a late hit cannot become a success.
// A timeout of zero is unlimited; the caller remains responsible for cancellation.
internal readonly struct WaitDeadline(TimeSpan timeout)
{
    private readonly long _start = Stopwatch.GetTimestamp();

    internal WaitDeadline(int timeoutMs) : this(TimeSpan.FromMilliseconds(timeoutMs)) { }

    internal double ElapsedMilliseconds => Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
    internal bool Expired => timeout > TimeSpan.Zero && Stopwatch.GetElapsedTime(_start) >= timeout;

    // WaitHandle and the external adapters take whole milliseconds. Round
    // only the remaining fraction up; Expired still uses the precise budget.
    internal int Slice(int maxMs)
    {
        if (timeout == TimeSpan.Zero) return maxMs;
        double remaining = timeout.TotalMilliseconds - ElapsedMilliseconds;
        return remaining <= 0 ? 0 : (int)Math.Min(maxMs, Math.Ceiling(remaining));
    }

    // Only for non-consuming waits (process exit, task completion). A native
    // timeout can wake early, and a late success is not a valid result.
    internal bool WaitFor(Func<int, bool> completed, CancellationToken ct, int maxSliceMs = int.MaxValue)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int slice = Slice(maxSliceMs);
            if (slice <= 0) return false;
            if (!completed(slice)) continue;
            ct.ThrowIfCancellationRequested();
            return !Expired;
        }
    }
}
