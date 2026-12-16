using System.Drawing;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AutomationStudioWpf;

public static class WindowIconHelper
{
    private static readonly Lazy<ImageSource> AppIconValue = new(CreateAppIcon);

    public static ImageSource AppIcon => AppIconValue.Value;

    // Each NotifyIcon owns an independent handle. Small frames use the simplified X1 artwork.
    public static Icon TrayIcon
    {
        get
        {
            using var stream = OpenIcon("Tray.ico");
            using var icon = new Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
            return (Icon)icon.Clone();
        }
    }

    private static ImageSource CreateAppIcon()
    {
        using var stream = OpenIcon("NodeMeow.ico");
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames.MaxBy(f => f.PixelWidth)!;
        frame.Freeze();
        return frame;
    }

    private static Stream OpenIcon(string name) =>
        typeof(WindowIconHelper).Assembly.GetManifestResourceStream(name)
        ?? throw new FileNotFoundException($"Missing application icon: {name}");
}
