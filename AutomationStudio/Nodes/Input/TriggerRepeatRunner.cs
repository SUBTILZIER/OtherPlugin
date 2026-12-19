using System;
using System.Threading;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Input;

internal static class TriggerRepeatRunner
{
    public static void Run(NodeExecutionRequest request, int triggerIntervalMs, Action trigger, string? detail = null)
    {
        var cancellationToken = request.CancellationToken;
        int count = request.Node.TriggerCount < 0 ? 1 : request.Node.TriggerCount;
        int interval = Math.Max(1, triggerIntervalMs);

        for (int index = 0; count == 0 || index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            request.Gesture(trigger);
            request.Sent(detail);
            cancellationToken.ThrowIfCancellationRequested();

            bool hasNext = count == 0 || index < count - 1;
            if (hasNext)
                Wait(interval, cancellationToken);
        }
    }

    public static void Wait(int intervalMs, CancellationToken cancellationToken)
    {
        int interval = Math.Max(1, intervalMs);
        if (cancellationToken.WaitHandle.WaitOne(interval))
            throw new OperationCanceledException(cancellationToken);
    }

    public static string CountLabel(int triggerCount) =>
        triggerCount == 0 ? "无限次" : $"{Math.Max(1, triggerCount)} 次";
}
