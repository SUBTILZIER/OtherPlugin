using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class HotkeyPriorityTests
{
    private static ContentAssetViewModel Script(string name, string start, string stop = "", int times = 1,
        int window = 1000, ScriptHotkeyInputKind device = ScriptHotkeyInputKind.Keyboard) => new()
    {
        Name = name, IsScriptEnabled = true,
        RunSettings = new()
        {
            StartHotkey = new() { Key = start, PressCount = times, TriggerWindowMs = window, InputKind = device },
            StopHotkey = new() { Key = stop, InputKind = device }
        }
    };

    private static HotkeyAddress Key(string name) => new(ScriptHotkeyInputKind.Keyboard, name);

    [TestMethod]
    [DataRow(false, "F9", ScriptHotkeyInputKind.Keyboard)]
    [DataRow(true, "F9", ScriptHotkeyInputKind.Keyboard)]
    [DataRow(false, "XButton2", ScriptHotkeyInputKind.Mouse)]
    [DataRow(true, "WheelForward", ScriptHotkeyInputKind.Mouse)]
    public void StopReservesPhysicalKeyAcrossCountsAndNeverStartsCompetitor(bool reverse, string name,
        ScriptHotkeyInputKind device)
    {
        var a = Script("保存的脚本", device == ScriptHotkeyInputKind.Keyboard ? "F8" : "Left", name, device: device);
        var b = Script("冲突脚本", name, times: 2, window: 10000, device: device);
        var address = new HotkeyAddress(device, name);
        var plan = ScriptHotkeyPlan.Build(reverse ? [b,a] : [a,b]);
        var issue = plan.Issues.Single();
        Assert.IsTrue(issue.Involves(a) && issue.Involves(b));
        StringAssert.Contains(issue.Message, a.Name);
        StringAssert.Contains(issue.Message, b.Name);
        StringAssert.Contains(issue.Message, name);
        Assert.IsNull(plan.BlockedReason(a));
        Assert.IsNotNull(plan.BlockedReason(b));
        bool active = false;
        List<ScriptHotkeyTrigger> fired = [];
        var sequence = new HotkeySequence(e => { fired.Add(e); active = false; });
        sequence.Replace(plan.Bindings, asset => active && asset == a);
        Assert.IsTrue(sequence.HasStart(a));
        Assert.IsFalse(sequence.HasStart(b));
        sequence.Press(address, 0);
        sequence.Press(address, 100);
        Assert.IsEmpty(fired, "A reserved stop is not an idle start.");
        active = true;
        Assert.IsTrue(sequence.Handles(address));
        sequence.Press(address, 500);
        Assert.AreEqual(new ScriptHotkeyTrigger(a, ScriptHotkeyAction.Stop), fired.Single());
        Assert.IsFalse(sequence.HasPending);
        sequence.Press(address, 501);
        sequence.Flush(10501);
        Assert.HasCount(1, fired);
    }

    [TestMethod]
    public void SamePhysicalKeyIsRejectedEvenForOneScriptAndAliases()
    {
        var a = Script("A", "Enter", "Return", times: 2);
        Assert.IsNotNull(ScriptRunEdit.From(a.RunSettings).Validate(a.RunSettings, out _));
        Assert.IsEmpty(ScriptHotkeyPlan.Build([a]).Bindings);
        a.RunSettings.StartHotkey.Key = "F5";
        a.RunSettings.StopHotkey.Key = "f5";
        Assert.IsNotNull(ScriptRunEdit.From(a.RunSettings).Validate(a.RunSettings, out _));
    }

    [TestMethod]
    public void NoSilentFirstWinnerForDuplicateStartsOrStops()
    {
        var a = Script("A", "F4", "F6");
        var b = Script("B", "F5", "F6");
        b.RunSettings.StopHotkey.PressCount = 3;
        var c = Script("C", "F2");
        var d = Script("D", "F2");
        var e = Script("E", "F11");
        var f = Script("F", "F11");
        f.IsScriptEnabled = false;
        var plan = ScriptHotkeyPlan.Build([e,d,c,b,a,f]);
        Assert.HasCount(2, plan.Issues);
        Assert.AreSame(e, plan.Bindings.Single().Asset);
        foreach (var item in new[] { a,b,c,d }) Assert.IsNotNull(plan.BlockedReason(item));
        Assert.IsNull(plan.BlockedReason(e));
        Assert.IsNull(plan.BlockedReason(f));
    }

    [TestMethod]
    public void DistinctDevicesAndLegitimateStartCountsRemainIndependent()
    {
        var a = Script("arrow", "Left", "F9");
        var b = Script("click", "Left", "Right", device: ScriptHotkeyInputKind.Mouse);
        var c = Script("double", "Left", times: 2, window: 450);
        var plan = ScriptHotkeyPlan.Build([a,b,c]);
        Assert.IsEmpty(plan.Issues);
        List<ScriptHotkeyTrigger> events = [];
        var sequence = new HotkeySequence(events.Add);
        sequence.Replace(plan.Bindings, _ => false);
        sequence.Press(Key("Left"), 0);
        sequence.Press(new(ScriptHotkeyInputKind.Mouse, "Left"), 1);
        sequence.Flush(449);
        Assert.AreSame(b, events.Single().Asset);
        sequence.Flush(450);
        Assert.AreSame(a, events.Last().Asset);
        sequence.Press(Key("Left"), 510);
        sequence.Press(Key("Left"), 540);
        Assert.AreSame(c, events.Last().Asset);
        sequence.Flush(2000);
        Assert.HasCount(3, events);
        Assert.IsFalse(sequence.HasPending);
    }

    [TestMethod]
    public void StopCancelsPendingSingleWithoutStartingWhileIdle()
    {
        var a = Script("A", "F8", "F9");
        var b = Script("B", "F8", times: 2);
        var plan = ScriptHotkeyPlan.Build([a,b]);
        List<ScriptHotkeyTrigger> events = [];
        var sequence = new HotkeySequence(events.Add);
        sequence.Replace(plan.Bindings, _ => false);
        sequence.Press(Key("F8"), 0);
        Assert.IsTrue(sequence.Handles(Key("F9")));
        sequence.Press(Key("F9"), 20);
        sequence.Flush(5000);
        Assert.IsEmpty(events);
        Assert.IsFalse(sequence.Handles(Key("F9")));
    }

    [TestMethod]
    public void LateDoubleDoesNotFireWhileWaitingForLongerTriple()
    {
        var a = Script("A", "F8", times: 2, window: 200);
        var b = Script("B", "F8", times: 3, window: 1000);
        List<ScriptHotkeyTrigger> events = [];
        var sequence = new HotkeySequence(events.Add);
        sequence.Replace(ScriptHotkeyPlan.Build([a,b]).Bindings, _ => false);
        sequence.Press(Key("F8"), 0);
        sequence.Press(Key("F8"), 300);
        sequence.Flush(1100);
        Assert.IsEmpty(events);
        sequence.Press(Key("F8"), 2000);
        sequence.Press(Key("F8"), 2100);
        sequence.Flush(3100);
        Assert.AreSame(a, events.Single().Asset);
    }

    [TestMethod]
    public void UnrelatedRunDoesNotLoseGestureButNewPublicationAndCancelDo()
    {
        var a = Script("A", "F7", "F8", 2);
        var b = Script("B", "F3", "F4");
        var plan = ScriptHotkeyPlan.Build([a,b]);
        List<ScriptHotkeyTrigger> events = [];
        var sequence = new HotkeySequence(events.Add);
        sequence.Replace(plan.Bindings, _ => false);
        sequence.Press(Key("F7"), 1);
        sequence.Replace(plan.Bindings, s => s == b, keepPending: true);
        sequence.Press(Key("F7"), 20);
        Assert.AreSame(a, events.Single().Asset);
        sequence.Press(Key("F7"), 30);
        sequence.Replace(plan.Bindings, _ => false);
        sequence.Press(Key("F7"), 40);
        sequence.Cancel();
        sequence.Press(Key("F7"), 50);
        sequence.Flush(2000);
        Assert.HasCount(1, events);
    }

    [TestMethod]
    public void ModalDialogDropsPendingStartsWithoutCancellingActiveStopGesture()
    {
        var a = Script("A", "F8", "F9");
        a.RunSettings.StopHotkey.PressCount = 2;
        var plan = ScriptHotkeyPlan.Build([a, Script("B", "F8", times: 2)]);
        List<ScriptHotkeyTrigger> events = [];
        var sequence = new HotkeySequence(events.Add);
        sequence.Replace(plan.Bindings, script => script == a);
        sequence.Press(Key("F8"), 1);
        sequence.Press(Key("F9"), 2);
        sequence.CancelStarts();
        Assert.AreEqual(0, sequence.PendingCount(Key("F8")));
        Assert.AreEqual(1, sequence.PendingCount(Key("F9")));
        sequence.Press(Key("F9"), 30);
        sequence.Flush(1500);
        Assert.AreEqual(new ScriptHotkeyTrigger(a, ScriptHotkeyAction.Stop), events.Single());
    }

    [TestMethod]
    public void CancellationInsideExpiredMatchDoesNotQueueAnotherStart()
    {
        var plan = ScriptHotkeyPlan.Build([Script("A","F8"), Script("B","F8", times:2)]);
        int starts = 0;
        HotkeySequence? sequence = null;
        sequence = new HotkeySequence(_ => { starts++; sequence!.Cancel(); });
        sequence.Replace(plan.Bindings, _ => false);
        sequence.Press(Key("F8"), 0);
        sequence.Press(Key("F8"), 1100);
        Assert.IsFalse(sequence.HasPending);
        sequence.Flush(2300);
        Assert.AreEqual(1, starts);
        sequence.Press(Key("F8"), 3000);
        sequence.Flush(4100);
        Assert.AreEqual(2, starts, "An explicit new gesture should remain possible.");
    }

    [TestMethod]
    public void ReactingToFirstPendingStartCanSynchronouslyCancelAnother()
    {
        var plan = ScriptHotkeyPlan.Build([Script("a","F1"), Script("b","F1",times:2),
            Script("c","F2"), Script("d","F2",times:2)]);
        int runs = 0;
        HotkeySequence? sequence = null;
        sequence = new HotkeySequence(_ => { runs++; sequence!.Cancel(); });
        sequence.Replace(plan.Bindings, _ => false);
        sequence.Press(Key("F1"), 10);
        sequence.Press(Key("F2"), 20);
        sequence.Flush(2000);
        Assert.AreEqual(1, runs);
    }

    [TestMethod]
    [DataRow("invalid", ScriptHotkeyInputKind.Keyboard)]
    [DataRow("1", ScriptHotkeyInputKind.Keyboard)]
    [DataRow("F1, F2", ScriptHotkeyInputKind.Keyboard)]
    [DataRow("None", ScriptHotkeyInputKind.Keyboard)]
    [DataRow("F9", ScriptHotkeyInputKind.Mouse)]
    public void InvalidSavedKeysAreNotArmed(string key, ScriptHotkeyInputKind device)
    {
        var a = Script("A", key, device: device);
        var plan = ScriptHotkeyPlan.Build([a]);
        Assert.IsNotNull(plan.BlockedReason(a));
        Assert.IsEmpty(plan.Bindings);
        Assert.IsNotNull(ScriptRunEdit.From(a.RunSettings).Validate(a.RunSettings, out _));
    }
}
