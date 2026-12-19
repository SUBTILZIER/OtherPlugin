using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RunGestureTests
{
    private static ContentAssetViewModel Script(string name, string start, string stop, bool mouse = false) => new()
    {
        Name = name, IsScriptEnabled = true,
        RunSettings = new()
        {
            PreventDuplicateRun = false,
            StartHotkey = new() { Key = start },
            StopHotkey = new()
            {
                Key = stop, PressCount = 2,
                InputKind = mouse ? ScriptHotkeyInputKind.Mouse : ScriptHotkeyInputKind.Keyboard
            }
        }
    };

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    [TestMethod]
    public void InterleavedStopsRespectTicketCountsAndExpiry()
    {
        // Independent reference counters; script A and B deliberately use
        // the same stop spelling for different physical devices.
        var scripts = new[] { Script("A", "F8", "Right"), Script("B", "F7", "Right", true), Script("C", "F6", "F9") };
        var owners = scripts.ToDictionary(s => s, _ => (object?)new object());
        var random = new Random(812);
        for (int count = 1; count <= ScriptHotkeySettings.MaximumPressCount; count++)
        {
            foreach (var s in scripts) s.RunSettings.StopHotkey.PressCount = count;
            var bindings = ScriptHotkeyPlan.Build(scripts).Bindings;
            var expected = new List<string>();
            var actual = new List<string>();
            var reference = new Dictionary<ContentAssetViewModel, (long First, int Taps)>();
            var seq = new HotkeySequence(t => actual.Add(t.Asset.Name));
            void Refresh() => seq.ReplaceWithOwners(bindings, s => owners[s], keepPending: true);
            Refresh();
            long now = 0;
            for (int i = 0; i < 1000; i++)
            {
                var script = scripts[random.Next(scripts.Length)];
                now += random.Next(32);
                switch (random.Next(24))
                {
                    case 0: case 1: case 2:
                        owners[script] = new object();
                        reference.Remove(script);
                        if (random.Next(2) == 0) Refresh();
                        break;
                    case 3:
                        owners[script] = null;
                        reference.Remove(script);
                        break;
                    case 4: seq.CancelStarts(); break;
                    case 5: Refresh(); break;
                    case 6: seq.Flush(now); break;
                    default:
                        var stop = script.RunSettings.StopHotkey;
                        seq.Press(HotkeyAddress.Resolve(stop)!.Value, now);
                        if (owners[script] == null) break;
                        if (!reference.TryGetValue(script, out var gesture) || now - gesture.First >= stop.TriggerWindowMs)
                            gesture = (now, 0);
                        if (++gesture.Taps == count)
                        {
                            expected.Add(script.Name);
                            reference.Remove(script);
                        }
                        else reference[script] = gesture;
                        break;
                }
            }
            CollectionAssert.AreEqual(expected, actual, $"press count {count}");
        }
    }

    [TestMethod]
    [DataRow("admit")]
    [DataRow("delayed")]
    [DataRow("manual")]
    [DataRow("restart")]
    [DataRow("ignored")]
    [DataRow("rejected")]
    public void PendingStopsFollowOnlyTheirOwnAdmission(string mode)
    {
        var a = Script("A", "F8", "F9");
        var b = Script("B", "F8", "F10");
        b.RunSettings.StartHotkey.PressCount = 3;
        a.RunSettings.StartHotkey.PressCount = mode == "delayed" ? 1 : 2;
        a.RunSettings.StopHotkey.TriggerWindowMs = 3000;
        var start = HotkeyAddress.Resolve(a.RunSettings.StartHotkey)!.Value;
        var stop = HotkeyAddress.Resolve(a.RunSettings.StopHotkey)!.Value;
        var bindings = ScriptHotkeyPlan.Build([a, b]).Bindings;
        object? ticket = mode is "restart" or "ignored" ? new object() : null;
        int stops = 0;
        HotkeySequence sequence = null!;
        void Refresh() => sequence.ReplaceWithOwners(bindings, s => s == a ? ticket : null, true);
        sequence = new HotkeySequence(t =>
        {
            Assert.AreSame(a, t.Asset);
            if (t.Action == ScriptHotkeyAction.Start)
            {
                if (mode is not ("ignored" or "rejected")) ticket = new object();
                Refresh(); // re-entrant admission before the trigger returns
            }
            else stops++;
        });
        Refresh();
        sequence.Press(start, 0);
        sequence.Press(stop, 5);
        if (mode == "manual") { ticket = new object(); Refresh(); }
        else
        {
            if (a.RunSettings.StartHotkey.PressCount == 2) sequence.Press(start, 20);
            sequence.Flush(1100);
        }
        sequence.CancelStarts();
        bool retained = mode is "admit" or "delayed" or "ignored";
        Assert.AreEqual(retained ? 1 : 0, sequence.PendingCount(stop));
        sequence.Press(stop, 1200);
        Assert.AreEqual(retained ? 1 : 0, stops);
        if (!retained) sequence.Press(stop, 1250);
        Assert.AreEqual(mode == "rejected" ? 0 : 1, stops);
    }

    [TestMethod]
    [DataRow("started", false)]
    [DataRow("started", true)]
    [DataRow("queued", false)]
    [DataRow("queued", true)]
    [DataRow("replace", false)]
    [DataRow("replace", true)]
    [DataRow("duplicate", false)]
    [DataRow("duplicate", true)]
    [DataRow("cancel-queued", false)]
    [DataRow("cancel-queued", true)]
    public async Task StopTapsBelongToTheAcceptedRunNotJustItsAsset(string path, bool mouse)
    {
        var a = Script("A", "F8", mouse ? "Right" : "F9", mouse);
        a.RunSettings.PreventDuplicateRun = path == "duplicate";
        var b = Script("B", "F6", "F7");
        var stopA = HotkeyAddress.Resolve(a.RunSettings.StopHotkey)!.Value;
        var stopB = HotkeyAddress.Resolve(b.RunSettings.StopHotkey)!.Value;
        var readyA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        var model = GraphWorkspaceReadModel.Create([a, b]);
        using var manager = new ScriptRunManager((_, _) => Task.FromResult<GraphWorkspaceReadModel?>(model),
            async (script, _, token) =>
            {
                bool first = script == a && Interlocked.Increment(ref attempts) == 1;
                (first ? readyA : script == b ? readyB : nextA).TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { if (first) await allowExit.Task; }
                return GraphExecutionResult.Completed("done");
            }, _ => { });
        List<string> events = [];
        var sequence = new HotkeySequence(t =>
        {
            events.Add(t.Asset.Name);
            Assert.AreEqual(ScriptHotkeyAction.Stop, t.Action);
            Assert.IsTrue(manager.StopFromHotkey(t.Asset));
        });
        var bindings = ScriptHotkeyPlan.Build([a, b]).Bindings;
        void Refresh() => sequence.ReplaceWithOwners(bindings, manager.StopTarget, keepPending: true);
        var runs = new List<Task> { manager.StartFromHotkeyAsync(a), manager.StartFromHotkeyAsync(b) };
        try
        {
            await Task.WhenAll(readyA.Task, readyB.Task).WaitAsync(Limit);
            Refresh();
            sequence.Press(stopA, 0);
            sequence.Press(stopB, 10);
            runs.Add(manager.StartFromHotkeyAsync(a));
            if (path is "queued" or "replace" or "cancel-queued")
            {
                // Still waiting for the prior execution to finish. No state
                // notification is necessary to tell old taps from new.
                sequence.Press(stopA, 20);
                Assert.IsEmpty(events);
                if (path == "replace") runs.Add(manager.StartFromHotkeyAsync(a));
                if (path == "cancel-queued") sequence.Press(stopA, 30);
            }
            allowExit.TrySetResult();
            if (path is not ("duplicate" or "cancel-queued")) await nextA.Task.WaitAsync(Limit);
            Refresh();
            if (path != "cancel-queued")
            {
                sequence.Press(stopA, 50);
                if (path is "started" or "replace")
                {
                    Assert.IsEmpty(events);
                    Assert.IsTrue(manager.IsHotkeyRunActive(a));
                    sequence.Press(stopA, 55);
                }
            }
            CollectionAssert.AreEqual(new[] { "A" }, events);
            Assert.IsTrue(manager.IsHotkeyRunActive(b));
            sequence.Press(stopB, 60);
            CollectionAssert.AreEqual(new[] { "A", "B" }, events);
        }
        finally
        {
            allowExit.TrySetResult();
            manager.StopAll(ScriptRunStopReason.Toolbar);
            await Task.WhenAll(runs).WaitAsync(Limit);
        }
        Assert.AreEqual(path is "duplicate" or "cancel-queued" ? 1 : 2, attempts);
        Assert.IsFalse(manager.IsAnyHotkeyRunActive);
    }
}
