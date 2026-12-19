using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Logging;
using WpfApplication = System.Windows.Application;

namespace AutomationStudioWpf.Interaction;

/// <summary>
/// WPF bridge for runtime notifications. Runtime services only see interfaces.
/// </summary>
internal sealed class WpfRuntimeUiAdapter(Window owner) : IRuntimeUiAdapter, IUserNotificationSink
{
    // ShowDialog pumps the dispatcher. Without a lane another worker can open
    // a modal window owned by the first prompt, so cancelling the parent would
    // also dismiss a different script's prompt. Queue per dispatcher instead.
    private static readonly ConditionalWeakTable<Dispatcher, SemaphoreSlim> Lanes = new();
    private SemaphoreSlim Lane => Lanes.GetValue(owner.Dispatcher, static _ => new SemaphoreSlim(1, 1));

    private Window? ResolveOwner()
    {
        if (owner.Dispatcher.HasShutdownStarted || owner.Dispatcher.HasShutdownFinished)
            return null;

        return WpfApplication.Current?.Windows
                   .OfType<Window>()
                   .FirstOrDefault(window => window.IsActive)
               ?? owner;
    }

    public void ShowMessage(string message, string title) => ShowMessage(message, title, CancellationToken.None);

    public RuntimeMessageChoice ShowMessage(string message, string title, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (owner.Dispatcher.CheckAccess())
        {
            // A synchronous call on the UI thread cannot wait for a modal
            // owner which itself depends on this dispatcher returning.
            var lane = Lane;
            if (!lane.Wait(0, cancellationToken)) throw new InvalidOperationException("已有运行提示等待确认。");
            try { return Present(message, title, null, cancellationToken); }
            finally { lane.Release(); }
        }

        var prompt = QueueAsync(message, title, null, cancellationToken);
        return IRuntimeUiAdapter.WaitForConfirmation(prompt, cancellationToken);
    }

    private RuntimeMessageChoice Present(string message, string title, MessageBoxImage? notification, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialogOwner = ResolveOwner() ?? throw new OperationCanceledException("界面正在关闭。", token);
        if (notification is { } image)
        {
            ThemedDialog.Show(dialogOwner, message, title, MessageBoxButton.OK, image);
            return RuntimeMessageChoice.Confirmed;
        }
        return ThemedDialog.ShowRuntime(dialogOwner, message, title, token) == MessageBoxResult.OK
            ? RuntimeMessageChoice.Confirmed : RuntimeMessageChoice.StopRequested;
    }

    private async Task<RuntimeMessageChoice> QueueAsync(string message, string title, MessageBoxImage? notification, CancellationToken token)
    {
        var lane = Lane;
        await lane.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Abort pending dispatcher work before it can become a stale popup.
            // If presentation has started, hold the lane until ShowDialog exits
            // even when the worker has already observed cancellation.
            return await owner.Dispatcher.InvokeAsync(() => Present(message, title, notification, token),
                DispatcherPriority.Normal, token).Task.ConfigureAwait(false);
        }
        finally { lane.Release(); }
    }

    public void Notify(string title, string message, NotificationSeverity severity) =>
        _ = NotifyAsync(title, message, severity);

    private async Task NotifyAsync(string title, string message, NotificationSeverity severity)
    {
        var image = severity switch
        {
            NotificationSeverity.Error => MessageBoxImage.Error,
            NotificationSeverity.Warning => MessageBoxImage.Warning,
            _ => MessageBoxImage.Information,
        };
        try { await QueueAsync(message, title, image, CancellationToken.None).ConfigureAwait(false); }
        catch (OperationCanceledException) { } // The dispatcher has shut down.
        catch (Exception error) { Logger.Warn($"显示通知失败：{error.Message}"); }
    }
}
