using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Rectangle = System.Drawing.Rectangle;

namespace AutomationStudioWpf.Interaction;

internal enum PickPurpose { Copy, Position, Color, Region, Template, Window, Multiple }

internal sealed record ScreenSelection(ScreenPickSample Sample, Rectangle Region, byte[]? Png = null,
    string? ProcessName = null, IReadOnlyList<ScreenPickSample>? Points = null)
{
    internal static Rectangle Inclusive(int x1, int y1, int x2, int y2) =>
        Rectangle.FromLTRB(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2) + 1, Math.Max(y1, y2) + 1);

    internal static byte[] EncodeCrop(IEnumerable<ScreenPixelSampler> frames, Rectangle area)
    {
        if (area.Width < 1 || area.Height < 1 || (long)area.Width * area.Height > 16_000_000)
            throw new InvalidDataException("请选择 1600 万像素以内的目标区域。");
        var frameList = frames.ToList();
        BitmapSource crop;
        var single = frameList.FirstOrDefault(f => f.Bounds.Contains(area));
        if (single is not null)
            crop = new CroppedBitmap(single.Image, Local(area, single.Bounds));
        else
        {
            // Physical desktop pixels, not device independent WPF units. Do not
            // scale the part of a selection that lies on a second DPI domain.
            var data = new byte[checked(area.Width * area.Height * 4)];
            int stride = area.Width * 4;
            long copied = 0;
            foreach (var frame in frameList)
            {
                var part = Rectangle.Intersect(frame.Bounds, area);
                if (part.Width <= 0 || part.Height <= 0) continue;
                var local = Local(part, area);
                frame.Image.CopyPixels(Local(part, frame.Bounds), data, stride, local.Y * stride + local.X * 4);
                copied += (long)part.Width * part.Height;
            }
            if (copied != (long)area.Width * area.Height)
                throw new InvalidDataException("选区跨越屏幕之间的空隙，请重新框选。");
            crop = BitmapSource.Create(area.Width, area.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, data, stride);
        }
        using var output = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(crop));
        encoder.Save(output);
        return output.ToArray();

        static Int32Rect Local(Rectangle r, Rectangle bounds) =>
            new(r.X - bounds.X, r.Y - bounds.Y, r.Width, r.Height);
    }
}

internal sealed record PickWindowInfo(Rectangle Bounds, string Name)
{
    internal static IReadOnlyList<PickWindowInfo> Snapshot(IReadOnlySet<IntPtr>? exclude = null)
    {
        var windows = new List<PickWindowInfo>();
        EnumWindows((handle, _) =>
        {
            if (exclude?.Contains(handle) == true || !IsWindowVisible(handle) || IsIconic(handle) || !GetWindowRect(handle, out var rect) ||
                rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
            if (DwmGetWindowAttribute(handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(handle, out uint pid);
            if (pid == 0) return true;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                windows.Add(new(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), p.ProcessName));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(IntPtr handle, IntPtr arg);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr arg);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle, uint attr, out int value, int length);
}
