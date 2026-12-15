using AutomationStudioWpf.Interaction;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class FrozenPickerTests
{
    [STATestMethod]
    public void HoverCannotChangePreviewOrClickAfterCapture()
    {
        var bounds = new Rectangle(0, 0, 400, 320);
        using var button = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        button.SetPixel(310, 295, Color.FromArgb(79, 163, 255));
        var frozen = ScreenPixelSampler.FromBitmap(bounds, button);
        button.SetPixel(310, 295, Color.FromArgb(36, 53, 72));
        Assert.IsTrue(frozen.Image.IsFrozen);
        Assert.AreEqual("#4FA3FF", frozen.SampleAt(310, 295).HexText);
        Assert.AreEqual("RGB(79,163,255)", frozen.SampleAt(310, 295).RgbText);
        Assert.AreEqual("310,295", frozen.SampleAt(310, 295).CoordinateText);
        Assert.AreEqual(Color.FromArgb(36, 53, 72).ToArgb(), button.GetPixel(310, 295).ToArgb());
    }

    [STATestMethod]
    public void NegativeOriginBoundsAndEdgePixelsAreExactAfterBitmapDisposal()
    {
        var bounds = new Rectangle(-1920, -540, 4, 3);
        ScreenPixelSampler frame;
        using (var bitmap = new Bitmap(4, 3, PixelFormat.Format32bppRgb))
        {
            bitmap.SetPixel(0, 0, Color.FromArgb(1, 2, 3));
            bitmap.SetPixel(3, 2, Color.FromArgb(255, 0, 128));
            frame = ScreenPixelSampler.FromBitmap(bounds, bitmap);
        }
        Assert.AreEqual("#010203", frame.SampleAt(-1920, -540).HexText);
        Assert.AreEqual("#FF0080", frame.SampleAt(-1917, -538).HexText);
        Assert.AreEqual("-1917,-538", frame.SampleAt(-1917, -538).CoordinateText);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => frame.SampleAt(-1916, -538));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => frame.SampleAt(-1920, -541));
    }

    [STATestMethod]
    public void RejectScaledOrMutableFrames()
    {
        var bounds = new Rectangle(0, 0, 2, 2);
        var mutable = new WriteableBitmap(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
        Assert.ThrowsExactly<ArgumentException>(() => new ScreenPixelSampler(bounds, mutable));
        mutable.Freeze();
        Assert.ThrowsExactly<ArgumentException>(() => new ScreenPixelSampler(new Rectangle(0, 0, 1, 2), mutable));
    }
}
