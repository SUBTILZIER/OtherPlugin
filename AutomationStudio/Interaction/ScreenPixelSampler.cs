using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AutomationStudioWpf.Interaction;

internal readonly record struct ScreenPickSample(int X, int Y, byte R, byte G, byte B)
{
    public string CoordinateText => $"{X},{Y}";

    public string RgbText => $"RGB({R},{G},{B})";

    public string HexText => $"#{R:X2}{G:X2}{B:X2}";

    public string HsvText
    {
        get
        {
            var color = System.Drawing.Color.FromArgb(R, G, B);
            int high = Math.Max(R, Math.Max(G, B));
            int low = Math.Min(R, Math.Min(G, B));
            double saturation = high == 0 ? 0 : 100d * (high - low) / high;
            return $"HSV({color.GetHue():0}°, {saturation:0}%, {high * 100d / 255:0}%)";
        }
    }
}

/// <summary>One monitor, one immutable BGR frame. Both display and sampling use this exact bitmap.</summary>
internal sealed class ScreenPixelSampler
{
    private readonly byte[] _pixel = new byte[4];
    internal Rectangle Bounds { get; }
    internal BitmapSource Image { get; }

    internal ScreenPixelSampler(Rectangle bounds, BitmapSource image)
    {
        if (bounds.Width != image.PixelWidth || bounds.Height != image.PixelHeight ||
            image.Format != PixelFormats.Bgr32 || !image.IsFrozen)
            throw new ArgumentException("拾取画面必须为原始尺寸的只读 BGR32 位图。", nameof(image));
        Bounds = bounds;
        Image = image;
    }

    internal static ScreenPixelSampler Capture(Rectangle bounds)
    {
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);

        return FromBitmap(bounds, bitmap);
    }

    internal static ScreenPixelSampler FromBitmap(Rectangle bounds, Bitmap bitmap)
    {
        if (bitmap.Size != bounds.Size || bitmap.PixelFormat != System.Drawing.Imaging.PixelFormat.Format32bppRgb)
            throw new ArgumentException("屏幕大小或像素格式不匹配。", nameof(bitmap));
        var data = bitmap.LockBits(new Rectangle(System.Drawing.Point.Empty, bounds.Size),
            ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            // Create copies the pixel data. No screen DC or temporary file survives capture.
            var source = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32,
                null, data.Scan0, checked(data.Stride * bounds.Height), data.Stride);
            source.Freeze();
            return new ScreenPixelSampler(bounds, source);
        }
        finally { bitmap.UnlockBits(data); }
    }

    internal ScreenPickSample SampleAt(int x, int y)
    {
        if (!Bounds.Contains(x, y))
            throw new ArgumentOutOfRangeException(nameof(x), "坐标不在该屏幕范围内。");
        Image.CopyPixels(new Int32Rect(x - Bounds.Left, y - Bounds.Top, 1, 1), _pixel, 4, 0);
        return new ScreenPickSample(x, y, _pixel[2], _pixel[1], _pixel[0]);
    }
}
