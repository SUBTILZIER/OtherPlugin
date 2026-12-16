using System.Reflection;
using System.Windows.Media.Imaging;
using AutomationStudioWpf;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class BrandingTests
{
    [STATestMethod]
    public void ProductAndIconsAreIndependentOfTestHost()
    {
        var assembly = typeof(AppBrand).Assembly;
        Assert.AreEqual("NodeMeow", assembly.GetName().Name);
        Assert.AreEqual("节点喵", assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        Assert.AreEqual(AppBrand.Name, assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title);
        var icon = (BitmapSource)WindowIconHelper.AppIcon;
        Assert.IsTrue(icon.IsFrozen);
        Assert.AreEqual(256, icon.PixelWidth);
        using var first = WindowIconHelper.TrayIcon;
        using var second = WindowIconHelper.TrayIcon;
        Assert.AreNotEqual(first.Handle, second.Handle);
        Assert.AreEqual(System.Windows.Forms.SystemInformation.SmallIconSize, second.Size);
    }
}
