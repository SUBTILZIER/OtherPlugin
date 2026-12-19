using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class HotkeySettingsParityTests
{
    [TestMethod]
    [DataRow(0, 1000)]
    [DataRow(-1, 1000)]
    [DataRow(11, 1000)]
    [DataRow(int.MaxValue, 100)]
    [DataRow(2, 99)]
    [DataRow(2, 10001)]
    public async Task InvalidSavedGestureIsNotRepairedIntoALiveShortcut(int count, int milliseconds)
    {
        foreach (bool stop in new[] { false, true })
        {
            var source = TestGraphFactory.Script("settings");
            source.IsScriptEnabled = true;
            source.RunSettings.StartHotkey = new() { Key = "F8" };
            source.RunSettings.StopHotkey = new() { InputKind = ScriptHotkeyInputKind.Mouse, Key = "Left" };
            var key = stop ? source.RunSettings.StopHotkey : source.RunSettings.StartHotkey;
            key.PressCount = count;
            key.TriggerWindowMs = milliseconds;
            var asset = GraphLibraryMapper.ToContentAssetViewModel(GraphLibraryMapper.ToContentAssetModel(source));
            var loaded = stop ? asset.RunSettings.StopHotkey : asset.RunSettings.StartHotkey;
            Assert.AreEqual(count, loaded.PressCount);
            Assert.AreEqual(milliseconds, loaded.TriggerWindowMs);
            Assert.IsNull(HotkeyAddress.Resolve(loaded));
            var draft = ScriptRunEdit.From(asset.RunSettings);
            var form = draft.Inspect(asset.RunSettings, out _, true);
            Assert.IsNotNull(form);
            Assert.AreEqual(form, draft.CheckHotkeys(new(), true));
            var published = new PublishedWorkspace();
            published.Publish([asset]);
            var plan = ScriptHotkeyPlan.Build(published.Bindings([asset]));
            Assert.IsEmpty(plan.Bindings);
            StringAssert.Contains(plan.BlockedReason(asset)!, form.Message);
            asset.UpdateResponse(null, plan.BlockedReason(asset), true, asset.RunSettings);
            Assert.AreEqual("热键无效", asset.ResponseLabel);
            Assert.AreEqual("", asset.ResponseKey);

            int calls = 0;
            using var manager = new ScriptRunManager(
                (_, _) => Task.FromResult<GraphWorkspaceReadModel?>(GraphWorkspaceReadModel.Create([asset])),
                (_, _, _) => { calls++; return Task.FromResult(GraphExecutionResult.Completed("ok")); }, _ => { });
            await manager.StartFromHotkeyAsync(asset);
            Assert.AreEqual(0, calls, "A direct/queued start must revalidate the same binding.");
            await manager.StartConfiguredAsync(asset);
            Assert.AreEqual(1, calls, "Manually running the saved graph does not depend on the hotkey.");
            loaded.PressCount = 1;
            loaded.TriggerWindowMs = 1000;
            Assert.HasCount(2, ScriptHotkeyPlan.Build([asset]).Bindings);
        }
    }

    [TestMethod]
    [DataRow(1, 100)]
    [DataRow(10, 100)]
    [DataRow(10, 10000)]
    public void SupportedBoundsMatchInFormFeedbackAndDispatch(int count, int window)
    {
        var a = new ContentAssetViewModel { Name = "A", IsScriptEnabled = true,
            RunSettings = new() { StartHotkey = new() { Key = "F7", PressCount = count, TriggerWindowMs = window } } };
        var b = new ContentAssetViewModel { Name = "B", IsScriptEnabled = true, RunSettings = a.RunSettings.Clone() };
        var draft = ScriptRunEdit.From(a.RunSettings);
        Assert.IsNull(draft.Validate(a.RunSettings, out _));
        var role = ScriptHotkeyAction.Start;
        Assert.AreSame(b, ScriptHotkeyPlan.Conflicts([a,b], a.Id, role, draft.Start).Single().Asset);
        Assert.IsEmpty(ScriptHotkeyPlan.Conflicts([a,b], a.Id, role, draft.Start with { Milliseconds = "0" }));
        b.SetRunEdit(draft with { Start = draft.Start with { Count = "11" } });
        Assert.IsEmpty(ScriptHotkeyPlan.Conflicts([a,b], a.Id, role, draft.Start));
        List<ScriptHotkeyTrigger> events = [];
        var seq = new HotkeySequence(events.Add);
        seq.Replace(ScriptHotkeyPlan.Build([a]).Bindings, _ => false);
        for (int i = 0; i < count; i++) seq.Press(new(ScriptHotkeyInputKind.Keyboard, "F7"), i);
        Assert.AreEqual(new(a, role), events.Single());
    }

    [TestMethod]
    public void ClearingAKeyIgnoresDormantInvalidFieldsAndRetainsValidPresets()
    {
        var settings = new ScriptRunSettings { StartHotkey = new() { PressCount = 0, TriggerWindowMs = 0 } };
        settings.Normalize();
        Assert.AreEqual(1, settings.StartHotkey.PressCount);
        Assert.AreEqual(1000, settings.StartHotkey.TriggerWindowMs);
        var empty = ScriptRunEdit.From(settings);
        var edit = empty with
        {
            Start = empty.Start with { Count = "", Milliseconds = "" },
            Stop = empty.Stop with { Count = "3", Milliseconds = "600" }
        };
        Assert.IsNull(edit.Validate(settings, out var next));
        Assert.AreEqual(1, next.StartHotkey.PressCount);
        Assert.AreEqual(1000, next.StartHotkey.TriggerWindowMs);
        Assert.AreEqual(3, next.StopHotkey.PressCount);
        Assert.AreEqual(600, next.StopHotkey.TriggerWindowMs);
        Assert.IsFalse(next.StopHotkey.IsConfigured);
    }
}
