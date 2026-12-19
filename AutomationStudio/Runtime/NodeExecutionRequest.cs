using AutomationStudioWpf.Adapters;

namespace AutomationStudioWpf.Runtime;

public sealed record NodeExecutionRequest(
    GraphExecutionPlan Plan,
    GraphRuntimeNode Node,
    RuntimeContext Context,
    string BaseDirectory,
    RuntimeAdapters Adapters,
    CancellationToken CancellationToken)
{
    internal DeviceGate? Gate { get; init; }
    internal Action<string>? Progress { get; init; }
    internal long CompletedInputs { get; private set; }

    internal void Gesture(Action action)
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (Gate == null) action();
        else Gate.Run(Context.Holds, CancellationToken, action, Progress);
    }

    internal void Sent(string? detail = null)
    {
        CompletedInputs++;
        Progress?.Invoke($"已触发 {CompletedInputs} 次{detail}");
    }

    // Called inside the gesture lease. A failed adapter move must not leave a
    // parent drag active when a parallel failure handler resumes execution.
    internal void MovePointer(System.Drawing.Point point)
    {
        try { Adapters.Mouse.MoveTo(point); }
        catch
        {
            if (Context.Holds.Dragging) Context.Holds.Unwind(Adapters, mouseOnly: true);
            throw;
        }
    }
}

