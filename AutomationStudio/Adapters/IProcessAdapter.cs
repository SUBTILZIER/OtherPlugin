using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Adapters;

public sealed record ProcessStartResult(bool Success, string ProcessName, string Message);

public interface IProcessAdapter
{
    ProcessStartResult StartProgram(
        string programPath,
        int waitTimeoutMs,
        ProgramStartFailureAction failureAction,
        int retryCount,
        CancellationToken ct);

    // Run each foreground-changing launch under the device lease, but do
    // not hold it while polling the child process. A legacy synchronous
    // implementation cannot expose this split and remains one atomic action.
    ProcessStartResult StartProgram(string programPath, int waitTimeoutMs, ProgramStartFailureAction failureAction,
        int retryCount, CancellationToken ct, Action<Action> launch)
    {
        ProcessStartResult? result = null;
        launch(() => result = StartProgram(programPath, waitTimeoutMs, failureAction, retryCount, ct));
        return result ?? throw new InvalidOperationException("启动动作没有完成。");
    }
}

