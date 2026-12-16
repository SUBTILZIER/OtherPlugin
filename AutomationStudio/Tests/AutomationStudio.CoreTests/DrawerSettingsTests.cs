using System.Text.Json;
using System.Text.Json.Serialization;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class DrawerSettingsTests
{
    [TestMethod]
    public void OldLayoutsKeepAutomaticCollapseAndEqualSplit()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}")!;
        settings.Normalize();
        Assert.AreEqual(Drawer.None, settings.PinnedDrawer);
        Assert.AreEqual(.5, settings.DrawerSplitFraction);
    }

    [TestMethod]
    public void EveryPinnedViewSurvivesThemeChangesAndRestart()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        foreach (var view in Enum.GetValues<Drawer>())
        {
            var draft = new AppSettings { PinnedDrawer = view, LogPanelHeight = 287, DrawerSplitFraction = .41 }.Clone();
            draft.ThemeMode = AppThemeMode.Light;
            var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(draft, options), options)!;
            restored.Normalize();
            Assert.AreEqual(view, restored.PinnedDrawer);
            Assert.AreEqual(287d, restored.LogPanelHeight);
            Assert.AreEqual(.41, restored.DrawerSplitFraction);
        }
    }

    [TestMethod]
    public void InvalidPanelAndSplitCannotBreakLayout()
    {
        foreach (double value in new[] { 0, 1, -1, double.NaN, double.PositiveInfinity })
        {
            var settings = new AppSettings { PinnedDrawer = (Drawer)123, DrawerSplitFraction = value };
            settings.Normalize();
            Assert.AreEqual(Drawer.None, settings.PinnedDrawer);
            Assert.AreEqual(.5, settings.DrawerSplitFraction);
        }
    }
}
