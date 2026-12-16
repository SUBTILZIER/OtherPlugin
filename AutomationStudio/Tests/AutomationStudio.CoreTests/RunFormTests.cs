using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RunFormTests
{
    [TestMethod]
    [DataRow("0")]
    [DataRow("")]
    [DataRow("-1")]
    [DataRow("2.9")]
    [DataRow("2147483648")]
    public void InvalidRepeatCountIsNotSilentlyNormalized(string literal)
    {
        var original = new ScriptRunSettings { LoopCount = 7 };
        var edit = ScriptRunEdit.From(original) with { Count = literal };
        Assert.IsNotNull(edit.Validate(original, out _));
        Assert.AreEqual(7, original.LoopCount);
    }

    [TestMethod]
    [DataRow("0", "0", "0", false)]
    [DataRow("0", "10", "60", false)]
    [DataRow("0", "61", "4", false)]
    [DataRow("1000", "0", "12", false)]
    [DataRow("999", "59", "59", true)]
    [DataRow("0", "0", "1", true)]
    public void DurationAndCountAreIndependent(string hours, string minutes, string seconds, bool valid)
    {
        var original = new ScriptRunSettings { LoopCount = 7 };
        var edit = ScriptRunEdit.From(original) with
        {
            Mode = ScriptLoopMode.Duration, Hours = hours, Minutes = minutes, Seconds = seconds, Count = "invalid"
        };
        Assert.AreEqual(valid, edit.Validate(original, out var proposed) == null);
        Assert.AreEqual(7, proposed.LoopCount);
        Assert.AreEqual(ScriptLoopMode.Count, original.LoopMode);
        if (valid)
        {
            Assert.AreEqual(ScriptLoopMode.Duration, proposed.LoopMode);
            Assert.AreEqual(int.Parse(seconds), proposed.DurationSeconds);
        }
    }

    [TestMethod]
    public void HotkeyEditsKeepTheRunningSettingsIsolatedAndCheckPairedKeys()
    {
        var original = new ScriptRunSettings();
        var start = new HotkeyEdit(ScriptHotkeyInputKind.Keyboard, "F18", "2", "1000");
        var edit = ScriptRunEdit.From(original) with { Mode = ScriptLoopMode.UntilStopped, Start = start };
        Assert.IsNotNull(edit.Validate(original, out _));
        Assert.IsNotNull((edit with { Stop = start }).Validate(original, out _));
        var pair = edit with { Stop = start with { Key = "F19" } };
        Assert.IsNull(pair.Validate(original, out var value));
        Assert.AreEqual("F18", value.StartHotkey.Key);
        Assert.AreEqual(2, value.StopHotkey.PressCount);
        Assert.IsFalse(original.StartHotkey.IsConfigured);
        Assert.IsNotNull((pair with { Start = start with { Milliseconds = "99" } }).Validate(original, out _));
        Assert.IsNotNull((pair with { Stop = start with { Key = "F19", Count = "0" } }).Validate(original, out _));
    }

    [STATestMethod]
    public void SimultaneousSwapIsValidatedAgainstTheCandidateBatchOnly()
    {
        static ContentAssetViewModel Asset(string key) => new()
        {
            Name = key,
            RunSettings = new() { StartHotkey = new() { Key = key } }
        };
        var first = Asset("F20");
        var second = Asset("F21");
        var edits = new Dictionary<ContentAssetViewModel, ScriptRunSettings>
        {
            [first] = second.RunSettings.Clone(), [second] = first.RunSettings.Clone(),
        };
        var owner = new System.Windows.Window();
        using var service = new ScriptHotkeyService(owner, _ => { });
        Assert.IsEmpty(service.Validate([first, second], pending: edits));
        edits[first].StartHotkey.Key = "F20";
        Assert.IsNotEmpty(service.Validate([first, second], pending: edits));
        Assert.AreEqual("F21", second.RunSettings.StartHotkey.Key);
        owner.Close();
    }
}
