using System.Drawing;
using System.Text.Json;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class FramePickerSettingsTests
{
    [TestMethod]
    public void LegacySettingsStartWithFourEmptySlots()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}")!;
        settings.Normalize();
        Assert.HasCount(4, settings.FramePicker.Slots);
        Assert.IsTrue(settings.FramePicker.Slots.All(slot => slot is null));
        Assert.IsNull(settings.FramePicker.LeftPx);
    }

    [TestMethod]
    public void SlotsAndPositionSurviveRoundTripWithoutSharingDraftEdits()
    {
        var original = new AppSettings();
        original.FramePicker.LeftPx = -1200;
        original.FramePicker.TopPx = 150;
        original.FramePicker.Slots[3] = new FrameSwatch("#42C9B0", 0);
        var draft = original.Clone();
        draft.FramePicker.Slots[3] = null;
        draft.FramePicker.LeftPx = 20;
        var loaded = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(original))!;
        loaded.Normalize();
        Assert.AreEqual(-1200, loaded.FramePicker.LeftPx);
        Assert.AreEqual(150, loaded.FramePicker.TopPx);
        Assert.AreEqual(new FrameSwatch("#42C9B0", 0), loaded.FramePicker.Slots[3]);
    }

    [TestMethod]
    public void MalformedValuesAreRepairedWithoutShiftingSlots()
    {
        var settings = new FramePickerSettings
        {
            Slots = [new("bad", 14), null, new("ff7300", 125), new("#BBAA11", -1), new("#5500FF", 2)],
            LeftPx = 200
        };
        settings.Normalize();
        Assert.HasCount(4, settings.Slots);
        Assert.IsNull(settings.Slots[0]);
        Assert.IsNull(settings.Slots[1]);
        Assert.AreEqual(new FrameSwatch("#FF7300", 100), settings.Slots[2]);
        Assert.AreEqual(new FrameSwatch("#BBAA11", 0), settings.Slots[3]);
        Assert.IsNull(settings.LeftPx);
    }

    [TestMethod]
    public void ToolWindowStaysReachableOnNegativeAndSmallDisplays()
    {
        var work = new Rectangle(-1920, -200, 1920, 1040);
        Assert.AreEqual(new Point(-360, 300), FrameColorPicker.ClampOrigin(work, new Point(-5, 764), 360, 540));
        Assert.AreEqual(new Point(-1910, -100), FrameColorPicker.ClampOrigin(work, new Point(-1910, -100), 360, 540));
        Assert.AreEqual(new Point(0, 0), FrameColorPicker.ClampOrigin(new Rectangle(0, 0, 300, 440), new Point(6000, 100), 360, 540));
    }
}
