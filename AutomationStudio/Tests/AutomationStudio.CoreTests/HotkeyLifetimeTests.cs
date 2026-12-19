using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class HotkeyLifetimeTests
{
    private static ContentAssetViewModel Script(string name, int times, int window, string stop,
        int stopCount = 1, string start = "F8") => new()
    {
        Name = name, IsScriptEnabled = true,
        RunSettings = new()
        {
            StartHotkey = new() { Key = start, PressCount = times, TriggerWindowMs = window },
            StopHotkey = new() { Key = stop, PressCount = stopCount, TriggerWindowMs = 3000 }
        }
    };

    private static HotkeyAddress Key(string key) => new(ScriptHotkeyInputKind.Keyboard, key);

    [TestMethod]
    [DataRow(false, 99)]
    [DataRow(false, 100)]
    [DataRow(false, 200)]
    [DataRow(true, 99)]
    [DataRow(true, 100)]
    [DataRow(true, 200)]
    public void StopOnlyCancelsItsOwnLiveWindow(bool active, int elapsed)
    {
        var a = Script("double", 2, 100, "F9");
        var b = Script("triple", 3, 1000, "F10");
        List<ScriptHotkeyTrigger> fired = [];
        var seq = new HotkeySequence(fired.Add);
        seq.Replace(ScriptHotkeyPlan.Build([a, b]).Bindings, s => s == a && active);
        seq.Press(Key("F8"), 0);
        Assert.AreEqual(active || elapsed < 100, seq.Handles(Key("F9"), elapsed),
            "The editor checks ownership before the next timer tick.");
        seq.Flush(elapsed);
        Assert.AreEqual(active || elapsed < 100, seq.Handles(Key("F9")));
        seq.Press(Key("F9"), elapsed);
        seq.Press(Key("F8"), 250);
        seq.Press(Key("F8"), 300);
        seq.Flush(2000);
        Assert.HasCount(active ? 2 : 1, fired);
        if (active) Assert.AreEqual(new(a, ScriptHotkeyAction.Stop), fired[0]);
        // Inside the window F9 reset a shorter gesture; outside it the
        // first tap still belongs to the independently timed triple.
        Assert.AreEqual(new(elapsed < 100 ? a : b, ScriptHotkeyAction.Start), fired[^1]);
    }

    [TestMethod]
    [DataRow("timeout")]
    [DataRow("deferred")]
    [DataRow("modal")]
    [DataRow("replace")]
    [DataRow("active-ended")]
    [DataRow("mouse-stop")]
    public void LostTargetCannotStopNextRun(string reason)
    {
        var a = Script("script", 2, 100, "F9", stopCount: 2);
        if (reason == "mouse-stop")
            a.RunSettings.StopHotkey = new() { Key = "Left", InputKind = ScriptHotkeyInputKind.Mouse,
                PressCount = 2, TriggerWindowMs = 3000 };
        var stop = HotkeyAddress.Resolve(a.RunSettings.StopHotkey)!.Value;
        var bindings = ScriptHotkeyPlan.Build([a]).Bindings;
        bool active = reason == "active-ended";
        List<ScriptHotkeyTrigger> fired = [];
        HotkeySequence seq = null!;
        void Refresh() => seq.Replace(bindings, _ => active, keepPending: true);
        seq = new HotkeySequence(t =>
        {
            fired.Add(t);
            active = t.Action == ScriptHotkeyAction.Start;
            Refresh();
        });
        Refresh();
        seq.Press(Key("F8"), 0);
        seq.Press(stop, 15);
        Assert.AreEqual(1, seq.PendingCount(stop));
        switch (reason)
        {
            case "timeout": case "mouse-stop": seq.Flush(100); break;
            case "modal": seq.CancelStarts(); break;
            case "replace": seq.Replace(bindings, _ => false); break;
            case "active-ended": active = false; Refresh(); break;
        }
        if (reason != "deferred") Assert.AreEqual(0, seq.PendingCount(stop));
        seq.Press(Key("F8"), 200);
        seq.Press(Key("F8"), 220);
        seq.Press(stop, 240);
        Assert.IsTrue(active);
        Assert.AreEqual(new(a, ScriptHotkeyAction.Start), fired.Single());
        seq.Press(stop, 260);
        Assert.IsFalse(active);
        Assert.AreEqual(new(a, ScriptHotkeyAction.Stop), fired[^1]);
    }

    [TestMethod]
    public void ValidStopCanSpanItsOwnLaunchAndSurviveAnotherCancellation()
    {
        var a = Script("single", 1, 100, "F9", stopCount: 2);
        var b = Script("double", 2, 300, "F10");
        var c = Script("other", 2, 200, "F12", stopCount: 2, start: "F11");
        var plan = ScriptHotkeyPlan.Build([a, b, c]);
        bool active = false;
        List<ScriptHotkeyTrigger> fired = [];
        HotkeySequence seq = null!;
        void Refresh() => seq.Replace(plan.Bindings, s => active && s == a, keepPending: true);
        seq = new HotkeySequence(t =>
        {
            fired.Add(t);
            active = t.Action == ScriptHotkeyAction.Start;
            Refresh();
        });
        Refresh();
        seq.Press(Key("F8"), 0);
        seq.Press(Key("F11"), 10);
        seq.Press(Key("F12"), 20);
        seq.Press(Key("F9"), 170); // A earned the match even though its own window elapsed.
        seq.Flush(300);
        Assert.AreEqual(new(a, ScriptHotkeyAction.Start), fired.Single());
        Assert.AreEqual(0, seq.PendingCount(Key("F12")));
        Assert.AreEqual(1, seq.PendingCount(Key("F9")));
        seq.CancelStarts();
        seq.Press(Key("F9"), 350);
        Assert.AreEqual(new(a, ScriptHotkeyAction.Stop), fired[^1]);
    }

    [TestMethod]
    public void LosingGestureIsDetachedBeforeAReentrantLaunch()
    {
        var a = Script("double", 2, 300, "F9", stopCount: 2);
        var b = Script("triple", 3, 600, "F10");
        var plan = ScriptHotkeyPlan.Build([a, b]);
        HotkeySequence seq = null!;
        bool active = false;
        List<ScriptHotkeyTrigger> fired = [];
        seq = new HotkeySequence(t =>
        {
            fired.Add(t);
            if (t.Asset == a) { active = true; return; }
            seq.Press(Key("F8"), 100);
            seq.Press(Key("F8"), 140);
            seq.Flush(800);
        });
        seq.Replace(plan.Bindings, s => active && s == a);
        seq.Press(Key("F8"), 0);
        seq.Press(Key("F8"), 10);
        seq.Press(Key("F9"), 20);
        seq.Press(Key("F8"), 30);
        seq.Press(Key("F9"), 900);
        Assert.HasCount(2, fired);
        Assert.AreEqual(new(b, ScriptHotkeyAction.Start), fired[0]);
        Assert.AreEqual(new(a, ScriptHotkeyAction.Start), fired[1]);
        seq.Press(Key("F9"), 950);
        Assert.AreEqual(new(a, ScriptHotkeyAction.Stop), fired[^1]);
    }
}
