using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class GestureSafetyTests
{
    // Simulate a foreground program moving the cursor between clicks.
    private sealed class Device : IMouseAdapter, IKeyboardAdapter, IDisposable
    {
        private Point _position;
        internal readonly List<Point> Clicks = [];
        internal readonly List<string> Events = [];
        internal readonly ManualResetEventSlim First = new();
        internal bool Held;
        public void MoveTo(Point point)
        {
            _position = point;
            Events.Add((Held ? "drag:" : "move:") + point.X);
        }
        public Point GetPosition() => _position;
        public void ExecuteButton(MouseButton button, PressReleaseMode mode)
        {
            Events.Add(mode.ToString());
            Held = mode == PressReleaseMode.Press;
            if (mode != PressReleaseMode.Click) return;
            Clicks.Add(_position);
            _position = new Point(830, 610);
        }
        public void ExecuteKey(string key, PressReleaseMode mode)
        {
            Events.Add($"{mode}:{key}");
            First.Set();
        }
        public void ReleaseAllKeys() => throw new InvalidOperationException("Global cleanup is not expected");
        public void ExecuteScroll(ScrollWheelAction action, int speed, int interval, int duration, CancellationToken ct)
        {
            Events.Add("wheel");
            First.Set();
        }
        internal GraphRuntimeExecutor Create(ExecutionJournal journal) =>
            new(new RuntimeAdapters(this, this, null!, null!, null!, null!), NodeRegistry.CreateDefault()) { Journal = journal };
        public void Dispose() => First.Dispose();
    }

    private static MouseClickNodeViewModel Mouse(BlueprintGraph g, PressReleaseMode mode)
    {
        var n = (MouseClickNodeViewModel)g.Add(MouseClick);
        n.PositionX = 201;
        n.PositionY = 102;
        n.OperationMode = mode;
        return n;
    }

    [TestMethod]
    public void EveryRepeatRepositionsBeforeSendingTheButton()
    {
        var g = new BlueprintGraph();
        var click = Mouse(g, PressReleaseMode.Click);
        click.TriggerCount = 3;
        click.TriggerIntervalMs = 5;
        g.Link(g.Start, click);
        using var device = new Device();
        var journal = new ExecutionJournal();
        var result = device.Create(journal).Execute(g.Reload(), ".");
        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(Enumerable.Repeat(new Point(201,102), 3).ToArray(), device.Clicks);
        StringAssert.Contains(journal.Snapshot().Last().Message, "3 次");
    }

    [TestMethod]
    [DataRow(MouseClick, false, 0)]
    [DataRow(MouseClick, true, 0)]
    [DataRow(MouseMove, false, 0)]
    [DataRow(MouseMove, true, 0)]
    [DataRow(MouseMove, true, 1)]
    [DataRow(MouseMove, true, 2)]
    [DataRow(MouseClick, true, 1)]
    public void MissingDropPositionAbortsInsteadOfContinuingToDrag(NodeKind kind, bool connected, int depth)
    {
        var g = new BlueprintGraph();
        var press = Mouse(g, PressReleaseMode.Press);
        var missing = g.Add(kind);
        if (missing is MouseClickNodeViewModel release) release.OperationMode = PressReleaseMode.Release;
        if (connected)
        {
            var empty = g.Tool(ArrayGetPoint, "[]", "0");
            g.Link(empty, missing, "value", "position");
        }
        var later = (MouseMoveNodeViewModel)g.Add(MouseMove);
        later.PositionX = 820;
        later.PositionY = 500;
        g.Link(g.Start, press);
        NodeBaseViewModel previous = press;
        string pin = "exec_out";
        for (int i = 0; i < depth; i++)
        {
            var fork = g.Add(MultiThread);
            g.Link(previous, fork, pin);
            previous = fork;
            pin = MT.ThreadOutputPinName(1);
        }
        g.Link(previous, missing, pin);
        g.Link(missing, later);
        using var device = new Device();
        var journal = new ExecutionJournal();
        var result = device.Create(journal).Execute(g.Reload(), ".");
        Assert.IsFalse(result.Success);
        Assert.IsFalse(device.Held);
        StringAssert.Contains(result.Message, "当前位置");
        CollectionAssert.AreEqual(new[] { "move:201", "Press", "Release" }, device.Events);
        Assert.IsFalse(journal.Snapshot().Any(s => s.NodeId == later.Id));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ConflictCancelsDelayedActionAndUnlimitedSibling(bool infinite)
    {
        var g = new BlueprintGraph();
        var source = new VariableBinding("源", Type: PinKind.Integer, Literal: "0");
        var target = new VariableBinding("目标", Type: PinKind.Integer, Literal: "0");
        VariableDefinitions.Save(g.Canvas, null, source);
        VariableDefinitions.Save(g.Canvas, null, target);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        var write = (VariableNodeViewModel)g.Add(SetVariable);
        read.Binding = inc.Binding = source;
        write.Binding = target;
        var fork = (MT)g.Add(MultiThread);
        Assert.IsTrue(fork.AddDynamicPin());
        g.Link(g.Start, fork);
        g.Link(fork, inc, MT.ThreadOutputPinName(1));
        g.Link(inc, write);
        g.Link(fork, write, MT.ThreadOutputPinName(2));
        g.Link(read, write, "value", "input");
        if (infinite)
        {
            var wait = g.Flow(WaitUntil, ("timeout_ms","0"), ("interval_ms","50"));
            g.Link(fork, wait, MT.ThreadOutputPinName(3));
            g.Link(g.Tool(BooleanLiteral, "False"), wait, "value", "condition");
        }
        else
        {
            var delay = (DelayNodeViewModel)g.Add(Delay);
            delay.DelayMs = 900;
            g.Link(fork, delay, MT.ThreadOutputPinName(3));
            g.Link(delay, Mouse(g, PressReleaseMode.Click));
        }
        var failed = g.Print(fork, "cleanup", MT.FailedPinName);
        g.Print(fork, "unexpected", MT.CompletedPinName);
        using var device = new Device();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var journal = new ExecutionJournal();
        var result = device.Create(journal).Execute(g.Reload(), ".", timeout.Token);
        Assert.IsTrue(result.Success);
        Assert.IsEmpty(device.Clicks);
        Assert.AreEqual(failed.Id, journal.Snapshot().Last().NodeId);
        StringAssert.Contains(journal.Snapshot().Single(s => s.NodeId == fork.Id).Message, "输出冲突");
    }

    [TestMethod]
    [DataRow(Keyboard)]
    [DataRow(KeyChord)]
    [DataRow(ScrollWheel)]
    public async Task RepeatIntervalsDoNotMonopolizeInput(NodeKind kind)
    {
        var a = new BlueprintGraph();
        var node = a.Add(kind);
        switch (node)
        {
            case KeyboardNodeViewModel key: key.Key = "E"; break;
            case KeyChordNodeViewModel chord: chord.Chord = "Ctrl + E"; break;
            case ScrollWheelNodeViewModel wheel:
                wheel.ScrollDuration = 0;
                wheel.ScrollInterval = 150;
                break;
        }
        if (node is InputNodeBase input)
        {
            input.TriggerCount = 0;
            input.TriggerIntervalMs = 150;
        }
        a.Link(a.Start, node);
        var b = new BlueprintGraph();
        b.Link(b.Start, Mouse(b, PressReleaseMode.Click));
        var first = a.Reload();
        var second = b.Reload();
        using var device = new Device();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var runtime = device.Create(new());
        var task = Task.Run(() => runtime.Execute(first, ".", stop.Token));
        try
        {
            Assert.IsTrue(device.First.Wait(2000));
            Assert.IsTrue(runtime.Execute(second, ".", stop.Token).Success);
            Assert.HasCount(1, device.Clicks);
            Assert.IsFalse(task.IsCompleted);
        }
        finally
        {
            stop.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await task);
        }
        if (kind == KeyChord)
            Assert.IsTrue(device.Events.IndexOf("Release:Control") < device.Events.IndexOf("Click"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SiblingCannotEnterDuringHoldAndJoinTransfersOwnership(bool mouse)
    {
        var gate = new DeviceGate();
        var parent = new ExecutionHolds();
        using var lease = gate.BeginRun(parent);
        var join = parent.BeginParallel();
        var a = join.BeginParallel();
        var b = join.BeginParallel();
        using var waiting = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(3000);
        gate.Run(a, timeout.Token, () =>
        {
            if (mouse) a.Button(MouseButton.Left, PressReleaseMode.Press);
            else a.PressKey("Ctrl");
        });
        var task = Task.Run(() => gate.Run(b, timeout.Token, () => Assert.IsFalse(b.AnyHeld),
            _ => waiting.Set()));
        Assert.IsTrue(waiting.Wait(1500));
        gate.Run(a, timeout.Token, () =>
        {
            if (mouse) a.Button(MouseButton.Left, PressReleaseMode.Release);
            else a.ReleaseKey("Ctrl");
        });
        await task;
        gate.Run(b, timeout.Token, () => b.PressKey("Shift"));
        gate.Run(join, timeout.Token, join.CommitToParent, cleanup: true);
        Assert.IsFalse(join.HasOutstanding);
        Assert.IsTrue(parent.HasOutstanding);
        gate.Run(parent, timeout.Token, () => parent.ReleaseKey("Shift"));
        Assert.IsFalse(parent.HasOutstanding);
    }

    [TestMethod]
    public async Task QueuedWheelCannotSendAfterItsShorterDuration()
    {
        var a = new BlueprintGraph();
        var key = (KeyboardNodeViewModel)a.Add(Keyboard);
        key.Key = "Ctrl";
        key.OperationMode = PressReleaseMode.Press;
        var delay = (DelayNodeViewModel)a.Add(Delay);
        delay.DelayMs = 8000;
        a.Link(a.Start, key);
        a.Link(key, delay);
        var b = new BlueprintGraph();
        var wheel = (ScrollWheelNodeViewModel)b.Add(ScrollWheel);
        wheel.ScrollDuration = 90;
        wheel.ScrollInterval = 20;
        b.Link(b.Start, wheel);
        var first = a.Reload();
        var second = b.Reload();
        using var device = new Device();
        var journal = new ExecutionJournal();
        var runtime = device.Create(journal);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var holder = Task.Run(() => runtime.Execute(first, ".", stop.Token));
        try
        {
            Assert.IsTrue(device.First.Wait(2000));
            var waiter = Task.Run(() => runtime.Execute(second, "."));
            Assert.IsTrue(SpinWait.SpinUntil(() => journal.Snapshot().Any(s => s.Message.Contains("等待输入设备")), 2000));
            await Task.Delay(150);
            stop.Cancel();
            var result = await waiter.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.IsFalse(result.Success);
            Assert.IsFalse(device.Events.Contains("wheel"));
        }
        finally
        {
            stop.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await holder);
        }
    }

    [TestMethod]
    public async Task ExpiredActionIsNotDeliveredAfterHeldKeyIsReleased()
    {
        var a = new BlueprintGraph();
        var key = (KeyboardNodeViewModel)a.Add(Keyboard);
        key.Key = "Ctrl";
        key.OperationMode = PressReleaseMode.Press;
        var delay = (DelayNodeViewModel)a.Add(Delay);
        delay.DelayMs = 6000;
        a.Link(a.Start, key);
        a.Link(key, delay);
        var b = new BlueprintGraph();
        b.Link(b.Start, Mouse(b, PressReleaseMode.Click));
        var first = a.Reload();
        var second = b.Reload();
        using var device = new Device();
        var journal = new ExecutionJournal();
        var runtime = device.Create(journal);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var task = Task.Run(() => runtime.Execute(first, ".", stop.Token));
        try
        {
            Assert.IsTrue(device.First.Wait(2000));
            var result = runtime.Execute(second, ".", stop.Token);
            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.Message, "过期");
        }
        finally
        {
            stop.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await task);
        }
        Assert.IsEmpty(device.Clicks);
        Assert.IsTrue(runtime.Execute(second, ".").Success);
        Assert.HasCount(1, device.Clicks);
    }
}
