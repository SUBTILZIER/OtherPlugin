using System.Collections.Concurrent;
using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RuntimeDialogTests
{
    private sealed class Device : IKeyboardAdapter, IMouseAdapter, IExecutionScopedInputAdapter
    {
        private readonly ConcurrentDictionary<Guid, byte> _held = new();
        internal bool Held => !_held.IsEmpty;
        internal ConcurrentQueue<string> Log { get; } = new();
        internal GraphRuntimeExecutor Executor(IRuntimeUiAdapter ui) =>
            new(new RuntimeAdapters(this, this, null!, null!, null!, null!, ui), NodeRegistry.CreateDefault());

        public void ExecuteKey(string key, PressReleaseMode mode)
        {
            Log.Enqueue($"{key}:{mode}");
            var id = RuntimeExecutionInputContext.CurrentExecutionId;
            if (mode == PressReleaseMode.Press) _held[id] = 0;
            if (mode == PressReleaseMode.Release) _held.TryRemove(id, out _);
        }

        public void ReleaseExecution(Guid id)
        {
            if (_held.TryRemove(id, out _)) Log.Enqueue("scope-up");
        }

        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => ExecuteKey(button.ToString(), mode);
        public Point GetPosition() => Point.Empty;
        public void MoveTo(Point point) { }
        public void ExecuteScroll(ScrollWheelAction action, int speed, int interval, int duration, CancellationToken ct)
            => Assert.Fail("Unexpected wheel action");
        public void ReleaseAllKeys() => Assert.Fail("Unexpected global release");
        public void ReleaseAllExecutions() => Assert.Fail("Unexpected global release");
    }

    private sealed class Dialog(Action<CancellationToken> show) : IRuntimeUiAdapter
    {
        public void ShowMessage(string message, string title) => Assert.Fail("Missing execution token");
        public RuntimeMessageChoice ShowMessage(string message, string title, CancellationToken token)
        {
            show(token);
            return RuntimeMessageChoice.Confirmed;
        }
    }

    private sealed class LegacyDialog : IRuntimeUiAdapter
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Dismiss = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ShowMessage(string message, string title)
        {
            Started.TrySetResult();
            if (Dismiss.Task.Wait(5000)) Finished.TrySetResult();
        }
    }

    private sealed class StopDialog : IRuntimeUiAdapter
    {
        public int Calls;
        public void ShowMessage(string message, string title) => Assert.Fail("Missing execution token");
        public RuntimeMessageChoice ShowMessage(string message, string title, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (token.WaitHandle.WaitOne(75)) token.ThrowIfCancellationRequested();
            return RuntimeMessageChoice.StopRequested;
        }
    }

    private static NodeBaseViewModel Down(BlueprintGraph g, bool mouse)
    {
        if (mouse)
        {
            var left = (MouseClickNodeViewModel)g.Add(MouseClick);
            left.PositionX = 23;
            left.PositionY = 71;
            left.OperationMode = PressReleaseMode.Press;
            return left;
        }
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "Ctrl";
        key.OperationMode = PressReleaseMode.Press;
        return key;
    }

    private static NodeBaseViewModel Prompt(BlueprintGraph g)
    {
        var node = (CommonNodeViewModel)g.Add(ShowMessage);
        node.Text = "message";
        node.Text2 = "title";
        return node;
    }

    private static GraphExecutionPlan Plan(bool mouse = false)
    {
        var g = new BlueprintGraph();
        var press = Down(g, mouse);
        var popup = Prompt(g);
        var after = (KeyboardNodeViewModel)g.Add(Keyboard);
        after.Key = "M";
        after.OperationMode = PressReleaseMode.Click;
        g.Link(g.Start, press);
        g.Link(press, popup);
        g.Link(popup, after);
        return g.Reload();
    }

    [TestMethod]
    [DataRow("held", true)]
    [DataRow("left", true)]
    [DataRow("parallel", true)]
    [DataRow("released", false)]
    [DataRow("disabled", false)]
    [DataRow("unlinked", false)]
    public void UserConfirmationIsAnUnboundedWaitForInputAnalysis(string mode, bool blocked)
    {
        var g = new BlueprintGraph();
        var press = Down(g, mode == "left");
        var prompt = Prompt(g);
        if (mode == "parallel")
        {
            var fork = g.Add(MultiThread);
            g.Link(g.Start, fork);
            g.Link(fork, prompt, MT.ThreadOutputPinName(1));
            g.Link(fork, press, MT.ThreadOutputPinName(2));
        }
        else
        {
            g.Link(g.Start, press);
            if (mode == "released")
            {
                var up = (KeyboardNodeViewModel)g.Add(Keyboard);
                up.Key = "Ctrl";
                up.OperationMode = PressReleaseMode.Release;
                g.Link(press, up);
                press = up;
            }
            prompt.Disabled = mode == "disabled";
            if (mode != "unlinked") g.Link(press, prompt);
        }
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey.Key = "F8";
        var published = new PublishedWorkspace();
        published.Publish([asset]);
        Assert.AreEqual(blocked, ScriptHotkeyPlan.Build([asset]).BlockedReason(asset) != null);
        Assert.AreEqual(blocked, ScriptHotkeyPlan.Build(published.Bindings([asset])).BlockedReason(asset) != null);
        asset.RunSettings.StopHotkey.Key = "F9";
        Assert.AreEqual(2, ScriptHotkeyPlan.Build([asset]).Bindings.Count);
    }

    [TestMethod]
    public async Task StopChoiceCancelsNestedWorkersAndCannotTakeTheRecoveryRoute()
    {
        var g = new BlueprintGraph();
        var first = Down(g, true);
        var outer = g.Add(MultiThread);
        var inner = g.Add(MultiThread);
        var delay = (DelayNodeViewModel)g.Add(Delay);
        delay.DelayMs = 5000;
        g.Link(g.Start, first);
        g.Link(first, outer);
        g.Link(outer, delay, MT.ThreadOutputPinName(1));
        g.Link(outer, inner, MT.ThreadOutputPinName(2));
        g.Link(inner, Prompt(g), MT.ThreadOutputPinName(1));
        g.Link(inner, Prompt(g), MT.ThreadOutputPinName(2));
        foreach (var fork in new[] { outer, inner })
        foreach (var pin in new[] { MT.FailedPinName, MT.CompletedPinName })
        {
            var after = (KeyboardNodeViewModel)g.Add(Keyboard);
            after.Key = "M";
            g.Link(fork, after, pin);
        }
        var device = new Device();
        var dialog = new StopDialog();
        var executor = device.Executor(dialog);
        var plan = g.Reload();
        using var parent = new CancellationTokenSource(6500);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Task.Run(() => executor.Execute(plan, ".", parent.Token)).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.IsFalse(parent.IsCancellationRequested);
        Assert.AreEqual(1, dialog.Calls);
        Assert.IsFalse(device.Held);
        CollectionAssert.AreEqual(new[] { "Left:Press", "scope-up" }, device.Log.ToArray());
    }

    [TestMethod]
    [DataRow("stop", false)]
    [DataRow("stop", true)]
    [DataRow("toolbar", true)]
    [DataRow("duration", false)]
    [DataRow("manual", false)]
    public async Task CancellingDialogReleasesOnlyThisRunAndSkipsFollower(string mode, bool mouse)
    {
        var plan = Plan(mouse);
        var device = new Device();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = device.Executor(new Dialog(ct =>
        {
            entered.TrySetResult();
            if (!ct.WaitHandle.WaitOne(5000)) throw new TimeoutException("Dialog never received cancellation");
            // Simulate a confirmation racing with the stop. Returning from
            // ShowMessage is not enough to make the graph continue.
        }));
        var asset = TestGraphFactory.Script();
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey.Key = "F8";
        asset.RunSettings.StopHotkey.Key = mode == "duration" ? "" : "F9";
        if (mode == "duration")
        {
            asset.RunSettings.LoopMode = ScriptLoopMode.Duration;
            asset.RunSettings.DurationSeconds = 1;
        }
        using var manager = new ScriptRunManager(
            (_, _) => Task.FromResult<GraphWorkspaceReadModel?>(GraphWorkspaceReadModel.Create([asset])),
            (_, _, ct) => Task.Run(() => executor.Execute(plan, ".", ct), ct), _ => { });
        var run = mode == "manual" ? manager.StartConfiguredAsync(asset) : manager.StartFromHotkeyAsync(asset);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsTrue(device.Held);
            if (mode == "stop") Assert.IsTrue(manager.StopFromHotkey(asset));
            if (mode is "toolbar" or "manual") manager.StopAll(ScriptRunStopReason.Toolbar);
            await run.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { manager.StopAll(ScriptRunStopReason.Toolbar); }
        Assert.IsFalse(manager.IsAnyHotkeyRunActive);
        Assert.IsFalse(device.Held);
        CollectionAssert.AreEqual(new[] { mouse ? "Left:Press" : "Control:Press", "scope-up" }, device.Log.ToArray());
    }

    [TestMethod]
    public async Task OldSynchronousUiCannotKeepDeviceLockedAfterCancellation()
    {
        var plan = Plan();
        var device = new Device();
        var prompt = new LegacyDialog();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var work = Task.Run(() => device.Executor(prompt).Execute(plan, ".", stop.Token));
        try
        {
            await prompt.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            stop.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                await work.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.IsFalse(device.Held);
            Assert.IsFalse(prompt.Finished.Task.IsCompleted);
        }
        finally { prompt.Dismiss.TrySetResult(); }
        await prompt.Finished.Task.WaitAsync(TimeSpan.FromSeconds(2));
        CollectionAssert.AreEqual(new[] { "Control:Press", "scope-up" }, device.Log.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OnlyNormalConfirmationAllowsFollowingActions(bool failed)
    {
        var device = new Device();
        int calls = 0;
        var executor = device.Executor(new Dialog(_ =>
        {
            calls++;
            if (failed) throw new InvalidOperationException("Test UI closed");
        }));
        var result = executor.Execute(Plan(), ".");
        Assert.AreEqual(!failed, result.Success);
        Assert.IsFalse(device.Held);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(failed ? 0 : 1, device.Log.Count(e => e == "M:Click"));
    }

    [TestMethod]
    [DataRow("serial")]
    [DataRow("parallel")]
    [DataRow("inherited")]
    public void GuardDoesNotRelyOnTheStaticPlan(string kind)
    {
        var g = new BlueprintGraph();
        var press = Down(g, false);
        var prompt = Prompt(g);
        if (kind == "serial")
        {
            g.Link(g.Start, press);
            g.Link(press, prompt);
        }
        else
        {
            var fork = g.Add(MultiThread);
            if (kind == "parallel")
            {
                g.Link(g.Start, fork);
                g.Link(fork, press, MT.ThreadOutputPinName(1));
            }
            else
            {
                g.Link(g.Start, press);
                g.Link(press, fork);
            }
            g.Link(fork, prompt, MT.ThreadOutputPinName(2));
            var recovery = (KeyboardNodeViewModel)g.Add(Keyboard);
            recovery.Key = "X";
            g.Link(fork, recovery, MT.FailedPinName);
        }
        var device = new Device();
        int shown = 0;
        var executor = device.Executor(new Dialog(ct =>
        {
            Interlocked.Increment(ref shown);
            if (!ct.WaitHandle.WaitOne(3500)) throw new TimeoutException("Missing root cancellation");
            ct.ThrowIfCancellationRequested();
        }));
        using var timeout = new CancellationTokenSource(4500);
        using var guard = new HotkeyInputGuard(true, timeout.Token);
        var plan = g.Reload();
        Assert.ThrowsExactly<OperationCanceledException>(() => executor.Execute(plan, ".", guard.Token));
        Assert.IsNotNull(guard.Reason);
        if (kind != "parallel") Assert.AreEqual(0, shown);
        CollectionAssert.AreEqual(new[] { "Control:Press", "scope-up" }, device.Log.ToArray());
    }
}
