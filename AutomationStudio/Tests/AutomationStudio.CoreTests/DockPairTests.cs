using System.Text.Json;
using System.Text.Json.Serialization;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class DockPairTests
{
    [TestMethod]
    public void EachSideCanChooseAnyPanelWithoutChangingItsPeer()
    {
        var panels = Enum.GetValues<Drawer>().Where(DrawerPair.IsPanel).ToArray();
        Assert.AreEqual(4, panels.Length);
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        foreach (var left in panels)
        foreach (var right in panels)
        {
            var pair = new DrawerPair(left, right);
            var settings = new AppSettings { SplitPanels = pair, PinnedDrawer = Drawer.Split, DrawerSplitFraction = .63 };
            var read = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Clone(), options), options)!;
            read.Normalize();
            Assert.AreEqual(pair, read.SplitPanels);
            Assert.AreEqual(Drawer.Split, read.PinnedDrawer);
            Assert.AreEqual(.63, read.DrawerSplitFraction);
            Assert.AreEqual(new DrawerPair(right, right), pair.Place(right, false));
            Assert.AreEqual(new DrawerPair(left, left), pair.Place(left, true));
            Assert.AreEqual(pair, pair.Swap().Swap());
            Assert.AreEqual(pair, DrawerPair.Default.Drop(left, right, true));
            Assert.AreEqual(pair, DrawerPair.Default.Drop(right, left, false));
            foreach (var next in panels.Where(k => !pair.Contains(k)))
            {
                Assert.AreEqual(new DrawerPair(next, right), pair.Place(next, false));
                Assert.AreEqual(new DrawerPair(left, next), pair.Place(next, true));
            }
        }
    }

    [TestMethod]
    public void LegacyAndInvalidPairsUseTheOriginalAssetLogLayout()
    {
        var legacy = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.AreEqual(new DrawerPair(Drawer.Assets, Drawer.Log), legacy.SplitPanels);
        foreach (var invalid in new[] { new DrawerPair(Drawer.None, Drawer.Log), new DrawerPair(Drawer.Split, Drawer.Assets),
            new DrawerPair(Drawer.Issues, (Drawer)91), default })
        {
            legacy.SplitPanels = invalid;
            legacy.Normalize();
            Assert.AreEqual(DrawerPair.Default, legacy.SplitPanels);
        }
    }

    [TestMethod]
    public void GraphiteDefaultsRespectExplicitColors()
    {
        var settings = new AppSettings { ThemeMode = AppThemeMode.Light };
        settings.Normalize();
        Assert.AreEqual("#383D43", settings.AccentColor);
        var custom = new AppSettings { ThemeMode = AppThemeMode.Light, FollowThemeAccent = false, AccentColor = "#226392" };
        custom.Normalize();
        Assert.AreEqual("#226392", custom.AccentColor);
    }

    [TestMethod]
    public void GraphiteKeepsWireRolesIndependentOfShellAccent()
    {
        var expected = new (string Key, string Light, string Dark)[]
        {
            ("EditorExecutionPinBrush", "FF485977", "FFD9D9D9"),
            ("EditorCompletionPinBrush", "FF976005", "FFF7C975"),
            ("EditorFailurePinBrush", "FFB42137", "FFFF7E91"),
            ("EditorBooleanPinBrush", "FFC6294D", "FFFF859B"),
            ("EditorVectorPinBrush", "FF087598", "FF69CEED"),
            ("EditorStringPinBrush", "FF963FA7", "FFE599F7"),
            ("EditorIntegerPinBrush", "FFB44D13", "FFFFAD70"),
            ("EditorFloatPinBrush", "FF047A58", "FF62DEAB"),
            ("EditorArrayPinBrush", "FF6953BA", "FFB5A4FF"),
            ("EditorDefaultPinBrush", "FF586C8F", "FFC2C2C2"),
            ("EditorConnectionOutlineBrush", "E6FFFFFF", "D6121212"),
            ("EditorConnectionHitBrush", "FF3356CE", "FF65B2FF"),
            ("EditorPreviewConnectionBrush", "FF425778", "FFEEEEEE"),
            ("NodeEntryBrush", "FF00664F", "FF56DDB9"),
            ("NodeLogBrush", "FF9F5208", "FFF6C37D")
        };
        foreach (var accent in new string?[] { null, "#383D43", "#226392" })
        foreach (var mode in Enum.GetValues<AppThemeMode>())
        {
            var colors = AppThemeService.PaletteFor(mode, accent, .62);
            foreach (var (key, light, dark) in expected)
                Assert.AreEqual("#" + (mode == AppThemeMode.Light ? light : dark), colors[key].ToString(), key);
        }
    }
}
