namespace AutomationStudioWpf.Runtime;

internal static class CancellationWait
{
    public static void WaitOrThrow(int milliseconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (milliseconds <= 0) return;

        // A native wait can time out on a timer tick just *before* the
        // requested interval. Never use that wake-up as permission to probe
        // or send another input. Recheck the same monotonic clock as polls.
        var deadline = new WaitDeadline(milliseconds);
        var wake = cancellationToken.WaitHandle;
        int remaining;
        while ((remaining = deadline.Slice(milliseconds)) > 0)
            if (wake.WaitOne(remaining)) throw new OperationCanceledException(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }
}
