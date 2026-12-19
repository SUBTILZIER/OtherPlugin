using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr ClientMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    // RaiseEvent does not establish a WPF mouse input source. Prime just this
    // off-screen smoke window using the client notification WPF normally sees
    // before mouse-down. Do not move the cursor, activate a window, synthesize
    // a desktop click, or substitute a mock for real WPF mouse capture.
    private static void PreparePointerSource(FrameworkElement target)
    {
        if (ApplicationPaths.ReleaseTestRoot == null ||
            PresentationSource.FromVisual(target) is not HwndSource source ||
            source.RootVisual is not Window { ShowActivated: false, ShowInTaskbar: false, Opacity: 0 } window)
            throw new InvalidOperationException("Pointer test requires an isolated off-screen window.");
        // A modal close may have deactivated the HWND mouse provider.
        // Prime the window, never the handle whose capture is being tested.
        if (Mouse.PrimaryDevice.ActiveSource != source && window.CaptureMouse())
            window.ReleaseMouseCapture();
        const uint WM_MOUSEMOVE = 0x0200;
        var center = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), window);
        var client = source.CompositionTarget.TransformToDevice.Transform(center);
        ClientMessage(source.Handle, WM_MOUSEMOVE, IntPtr.Zero, new IntPtr(((int)client.Y << 16) | (ushort)client.X));
        Require(Mouse.PrimaryDevice.ActiveSource == source,
            $"The test window did not acquire a WPF input source at {client}, target visible={target.IsVisible}.");
    }
}
