using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Interaction;

/// <summary>Brief, non-activating annotations, never installed while sampling.</summary>
internal sealed class ImageHitMarker : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.8) };

    internal ImageHitMarker(Window owner, ImageHit hit, bool primary)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = IsHitTestVisible = false;
        Topmost = true;
        Width = Height = 1;
        Content = new Border
        {
            BorderBrush = primary ? System.Windows.Media.Brushes.SpringGreen : System.Windows.Media.Brushes.DeepSkyBlue,
            BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(3),
        };
        var handle = new WindowInteropHelper(this).EnsureHandle();
        const int style = -20, transparent = 0x20, noActivate = 0x08000000;
        SetWindowLong(handle, style, GetWindowLong(handle, style) | transparent | noActivate);
        Show();
        SetWindowPos(handle, new IntPtr(-1), hit.X - 3, hit.Y - 3, hit.Width + 6, hit.Height + 6, 0x0010);
        _timer.Tick += (_, _) => Close();
        Closed += (_, _) => _timer.Stop();
        _timer.Start();
    }

    internal static void Clear(Window owner)
    {
        foreach (var w in owner.OwnedWindows.OfType<ImageHitMarker>().ToList()) w.Close();
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr z, int x, int y, int w, int height, uint flags);
}
