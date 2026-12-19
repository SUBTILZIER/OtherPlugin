using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;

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
        if (FlowSemantics.IsUnlimited(Node))
            Context.Holds.RejectUnboundedInput(Node.Title);
        if (Gate == null) action();
        else Gate.Run(Context.Holds, CancellationToken, action, Progress);
    }

    internal void Sent(string? detail = null)
    {
        CompletedInputs++;
        // Chords and down/up events are counted by the holds registry;
        // movement is counted only after the adapter really moved.
        if (Node.NodeKind == NodeKind.Keyboard && Node.OperationMode == PressReleaseMode.Click ||
            Node.NodeKind == NodeKind.ScrollWheel)
            Context.Holds.RecordInput();
        Progress?.Invoke($"已触发 {CompletedInputs} 次{detail}");
    }

    // Resolving a missing coordinate is not a gesture. Don't acquire another
    // run's device or reject a zero-count repeat that will never be started.
    // Only a real drag needs an exclusive cleanup lane.
    internal bool EndInvalidDrag()
    {
        if (!Context.Holds.Dragging) return false;
        if (Gate == null) Context.Holds.Unwind(Adapters, mouseOnly: true);
        else Gate.Run(Context.Holds, CancellationToken.None, () => Context.Holds.Unwind(Adapters, mouseOnly: true),
            cleanup: true);
        return true;
    }

    // Called inside the gesture lease. A failed adapter move must not leave a
    // parent drag active when a parallel failure handler resumes execution.
    internal void MovePointer(System.Drawing.Point point)
    {
        try
        {
            Adapters.Mouse.MoveTo(point);
            Context.Holds.RecordInput();
        }
        catch
        {
            if (Context.Holds.Dragging) Context.Holds.Unwind(Adapters, mouseOnly: true);
            throw;
        }
    }
}

