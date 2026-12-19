namespace AutomationStudioWpf.Runtime;

public enum NodeExecutionStatus
{
    Success,
    WarnButContinue,
    HandledFailure,
    FatalStop,
}

internal enum LoopExitReason { Exhausted, Condition, Break, Return, JumpReturn }

public sealed record NodeExecutionResult(
    NodeExecutionStatus Status,
    string Message,
    string? NextPinName = "exec_out",
    string? JumpTargetNodeId = null,
    bool ReturnAfterJump = false)
{
    public bool ContinueExecution => Status != NodeExecutionStatus.FatalStop;

    public bool Success => Status == NodeExecutionStatus.Success;

    internal LoopExitReason? LoopExit { get; init; }

    public static NodeExecutionResult Ok(string message, string? nextPinName = "exec_out") =>
        new(NodeExecutionStatus.Success, message, nextPinName);

    public static NodeExecutionResult Warn(string message, string? nextPinName = "exec_out") =>
        new(NodeExecutionStatus.WarnButContinue, message, nextPinName);

    public static NodeExecutionResult Jump(string message, string targetNodeId, bool returnAfterJump) =>
        new(NodeExecutionStatus.Success, message, returnAfterJump ? "exec_out" : null, targetNodeId, returnAfterJump);

    public static NodeExecutionResult HandledFailure(string message, string nextPinName = "exec_failed") =>
        new(NodeExecutionStatus.HandledFailure, message, nextPinName);

    public static NodeExecutionResult Fatal(string message) =>
        new(NodeExecutionStatus.FatalStop, message, null);
}
