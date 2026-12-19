namespace AutomationStudioWpf.Adapters;

public enum RuntimeMessageChoice { StopRequested, Confirmed }

/// <summary>
/// Runtime-facing UI boundary. Runtime/node code must not depend on WPF.
/// </summary>
public interface IRuntimeUiAdapter
{
    void ShowMessage(string message, string title);

    // A blocking legacy adapter cannot dismiss an already displayed prompt,
    // but it must not hold the script's device reservation after cancellation.
    // Native UI adapters override this overload to dismiss their own window.
    RuntimeMessageChoice ShowMessage(string message, string title, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!cancellationToken.CanBeCanceled)
        {
            ShowMessage(message, title);
            return RuntimeMessageChoice.Confirmed;
        }

        return WaitForConfirmation(Task.Run(() =>
        {
            ShowMessage(message, title);
            return RuntimeMessageChoice.Confirmed;
        }, cancellationToken), cancellationToken);
    }

    internal static RuntimeMessageChoice WaitForConfirmation(Task<RuntimeMessageChoice> prompt, CancellationToken token)
    {
        // Even if the UI thread is not pumping messages, the execution thread
        // must immediately unwind its own keys/buttons. Observe any late fault.
        try { return prompt.WaitAsync(token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = prompt.ContinueWith(static t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
    }
}

internal sealed class NullRuntimeUiAdapter : IRuntimeUiAdapter
{
    public static NullRuntimeUiAdapter Instance { get; } = new();

    private NullRuntimeUiAdapter()
    {
    }

    public void ShowMessage(string message, string title)
    {
        // Headless/runtime tests intentionally do not display UI.
    }

    public RuntimeMessageChoice ShowMessage(string message, string title, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RuntimeMessageChoice.Confirmed;
    }
}
