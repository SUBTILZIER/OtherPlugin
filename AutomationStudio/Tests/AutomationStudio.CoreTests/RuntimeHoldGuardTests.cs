using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Nodes.Common;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RuntimeHoldGuardTests
{
    private sealed class Device : IKeyboardAdapter, IMouseAdapter, IExecutionScopedInputAdapter,
        IWindowAdapter, IPythonScriptAdapter
    {
        public readonly List<string> Events = [];
        private Guid? _held;
        public RuntimeAdapters Adapters => new(this, this, this, null!, this, null!);
        public void MoveTo(Point point) => Events.Add("move");
        public Point GetPosition() => Point.Empty;
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => ExecuteKey(button.ToString(), mode);
        public void ExecuteKey(string key, PressReleaseMode mode)
        {
            Events.Add($"{key}:{mode}");
            if (mode == PressReleaseMode.Press) _held = RuntimeExecutionInputContext.CurrentExecutionId;
            if (mode == PressReleaseMode.Release) _held = null;
        }
        public void ReleaseExecution(Guid id)
        {
            if (_held != id) return;
            _held = null;
            Events.Add("scope-release");
        }
        public void ExecuteScroll(ScrollWheelAction action, int speed, int interval, int duration, CancellationToken token)
            => Events.Add("wheel");
        public void ReleaseAllKeys() => Assert.Fail("Unexpected global release");
        public void ReleaseAllExecutions() => Assert.Fail("Unexpected global release");
        public WindowSelectionResult WaitWindowByProcessName(string name, int timeout, int interval, CancellationToken token)
        {
            Events.Add("window");
            return new(true, name, "ok");
        }
        public WindowSelectionResult SelectWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string name) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => [];
        public PythonScriptResult RunJsonScript(string scriptPath, object payload, TimeSpan timeout, CancellationToken token)
        {
            Events.Add("image");
            return new(true, 0, """{"found":false,"score":0.0,"matches":[]}""", "", "");
        }
    }

    private static KeyboardNodeViewModel Press(BlueprintGraph g)
    {
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "Ctrl";
        key.OperationMode = PressReleaseMode.Press;
        return key;
    }

    private static NodeBaseViewModel Wait(BlueprintGraph g, bool ready = false)
    {
        var wait = g.Flow(WaitUntil, ("timeout_ms", "0"), ("interval_ms", "25"));
        g.Link(g.Tool(BooleanLiteral, ready.ToString()), wait, "value", "condition");
        return wait;
    }

    [TestMethod]
    [DataRow(PressReleaseMode.Click)]
    [DataRow(PressReleaseMode.Press)]
    [DataRow(PressReleaseMode.Release)]
    public void SkippingAnUnsetMouseTargetNeverStartsARepeat(PressReleaseMode mode)
    {
        var g = new BlueprintGraph();
        var mouse = (MouseClickNodeViewModel)g.Add(MouseClick);
        mouse.OperationMode = mode;
        mouse.TriggerCount = 0;
        var next = (KeyboardNodeViewModel)g.Add(Keyboard);
        next.Key = "Q";
        next.OperationMode = PressReleaseMode.Click;
        g.Link(g.Start, mouse);
        g.Link(mouse, next);
        using var timeout = new CancellationTokenSource(3000);
        using var guard = new HotkeyInputGuard(true, timeout.Token);
        var fake = new Device();
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor(fake.Adapters, NodeRegistry.CreateDefault()) { Journal = journal };
        Assert.IsTrue(runtime.Execute(g.Reload(), ".", guard.Token).Success);
        Assert.IsNull(guard.Reason);
        CollectionAssert.AreEqual(new[] { "Q:Click" }, fake.Events);
        Assert.AreEqual(StepState.Warning, journal.Snapshot().Single(row => row.NodeId == mouse.Id).State);
    }

    [TestMethod]
    [DataRow(MouseMove)]
    [DataRow(MouseClick)]
    public void MissingTargetStillReleasesTheDragBeforeStopping(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var down = (MouseClickNodeViewModel)g.Add(MouseClick);
        down.PositionX = 8;
        down.PositionY = 12;
        down.OperationMode = PressReleaseMode.Press;
        var missing = g.Add(kind);
        if (missing is MouseClickNodeViewModel click) click.TriggerCount = 0;
        g.Link(g.Start, down);
        g.Link(down, missing);
        g.Link(missing, Press(g));
        using var timeout = new CancellationTokenSource(3000);
        using var guard = new HotkeyInputGuard(true, timeout.Token);
        var fake = new Device();
        var runtime = new GraphRuntimeExecutor(fake.Adapters, NodeRegistry.CreateDefault());
        var result = runtime.Execute(g.Reload(), ".", guard.Token);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "停止拖动");
        Assert.IsNull(guard.Reason);
        CollectionAssert.AreEqual(new[] { "move", "Left:Press", "Left:Release" }, fake.Events);
    }

    // Deliberately feed the manager a harmless snapshot, then dispatch an
    // independent plan. The runtime check must not depend on the analyzer.
    [TestMethod]
    [DataRow("serial")]
    [DataRow("nested")]
    [DataRow("wait-first")]
    [DataRow("hold-first")]
    [DataRow("inherited")]
    public async Task UnprotectedHotkeyCancelsRootEvenWithRecoveryWired(string path)
    {
        var g = new BlueprintGraph();
        var press = Press(g);
        var wait = Wait(g);
        var recovery = (KeyboardNodeViewModel)g.Add(Keyboard);
        recovery.Key = "B";
        var fork = g.Add(MultiThread);
        g.Link(fork, recovery, MT.FailedPinName);
        var left = MT.ThreadOutputPinName(1);
        var right = MT.ThreadOutputPinName(2);
        if (path == "inherited")
        {
            g.Link(g.Start, press);
            g.Link(press, fork);
            g.Link(fork, wait, left);
        }
        else
        {
            g.Link(g.Start, fork);
            if (path is "wait-first" or "hold-first")
            {
                var delay = (DelayNodeViewModel)g.Add(Delay);
                delay.DelayMs = 90;
                g.Link(fork, delay, right);
                g.Link(fork, path == "wait-first" ? wait : press, left);
                g.Link(delay, path == "hold-first" ? wait : press);
            }
            else
            {
                g.Link(fork, press, left);
                if (path == "nested")
                {
                    var inner = g.Add(MultiThread);
                    g.Link(press, inner);
                    g.Link(inner, wait, left);
                }
                else g.Link(press, wait);
            }
        }
        var plan = g.Reload();
        var device = new Device();
        var executor = new GraphRuntimeExecutor(device.Adapters, NodeRegistry.CreateDefault());
        var asset = TestGraphFactory.Script();
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        var status = new List<string>();
        using var manager = new ScriptRunManager(
            (_, _) => Task.FromResult<GraphWorkspaceReadModel?>(GraphWorkspaceReadModel.Create([asset])),
            async (_, _, ct) =>
            {
                // Match the linked token and Task.Run used by ExecutionController.
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(TimeSpan.FromSeconds(4));
                return await Task.Run(() => executor.Execute(plan, ".", linked.Token), linked.Token);
            }, status.Add);
        await manager.StartFromHotkeyAsync(asset).WaitAsync(TimeSpan.FromSeconds(6));
        Assert.IsFalse(manager.IsAnyHotkeyRunActive);
        StringAssert.Contains(status.Last(), "输入保护");
        StringAssert.Contains(status.Last(), "终止热键");
        CollectionAssert.AreEqual(new[] { "Control:Press", "scope-release" }, device.Events);
        Assert.IsNull(HotkeyInputGuard.Current);
    }

    [TestMethod]
    [DataRow("manual")]
    [DataRow("stop")]
    [DataRow("duration")]
    public async Task ExplicitStopDeadlineAndManualKeepTheirOwnPolicy(string mode)
    {
        var asset = TestGraphFactory.Script();
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        if (mode == "stop") asset.RunSettings.StopHotkey = new() { Key = "F9" };
        if (mode == "duration")
        {
            asset.RunSettings.LoopMode = ScriptLoopMode.Duration;
            asset.RunSettings.DurationSeconds = 1;
        }
        var g = new BlueprintGraph();
        var key = Press(g);
        g.Link(g.Start, key);
        g.Link(key, Wait(g));
        var plan = g.Reload();
        var device = new Device();
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor(device.Adapters, NodeRegistry.CreateDefault()) { Journal = journal };
        var status = new List<string>();
        using var manager = new ScriptRunManager(
            (_, _) => Task.FromResult<GraphWorkspaceReadModel?>(GraphWorkspaceReadModel.Create([asset])),
            (_, _, ct) => Task.Run(() => executor.Execute(plan, ".", ct), ct), status.Add);
        var run = mode == "manual" ? manager.StartConfiguredAsync(asset) : manager.StartFromHotkeyAsync(asset);
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => journal.Snapshot().Any(r => r.Title.Contains("等待")), 2500));
            if (mode == "manual") manager.StopAll(ScriptRunStopReason.Toolbar);
            else if (mode == "stop") Assert.IsTrue(manager.StopFromHotkey(asset));
            await run.WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally { manager.StopAll(ScriptRunStopReason.Toolbar); }
        Assert.IsFalse(status.Any(s => s.Contains("输入保护")));
        CollectionAssert.AreEqual(new[] { "Control:Press", "scope-release" }, device.Events);
    }

    [TestMethod]
    [DataRow(WaitImage)]
    [DataRow(WaitImageDisappear)]
    [DataRow(WaitWindow)]
    public void UnboundedExternalWaitFailsBeforeFirstAdapterCall(NodeKind kind)
    {
        using var limit = new CancellationTokenSource(3500);
        using var guard = new HotkeyInputGuard(true, limit.Token);
        using var context = new RuntimeContext();
        context.Holds.PressKey("Ctrl");
        var d = new Device();
        string input = kind == WaitWindow ? "fixture" : typeof(RuntimeHoldGuardTests).Assembly.Location;
        var node = GraphRuntimeNode.ForCommon("wait", "等待", kind, input, "RealtimeScreenshot", "", 0, 25, 90, 0, false);
        var request = new NodeExecutionRequest(new([node], []), node, context, ".", d.Adapters, guard.Token);
        Assert.ThrowsExactly<OperationCanceledException>(() => new CommonNodeExecutor(kind).Execute(request));
        Assert.IsNotNull(guard.Reason);
        Assert.IsEmpty(d.Events);
    }

    [TestMethod]
    [DataRow(Keyboard)]
    [DataRow(KeyChord)]
    [DataRow(MouseClick)]
    [DataRow(ScrollWheel)]
    public void UnboundedGestureCannotSendEvenTheFirstEvent(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var n = g.Add(kind);
        if (n is KeyboardNodeViewModel single) single.Key = "A";
        if (n is KeyChordNodeViewModel chord) chord.Chord = "Ctrl + S";
        if (n is MouseClickNodeViewModel mouse) mouse.PositionX = 200;
        if (n is InputNodeBase input) input.TriggerCount = 0;
        if (n is ScrollWheelNodeViewModel wheel) wheel.ScrollDuration = 0;
        g.Link(g.Start, n);
        var plan = g.Reload();
        using var timeout = new CancellationTokenSource(3000);
        using var guard = new HotkeyInputGuard(true, timeout.Token);
        var d = new Device();
        var executor = new GraphRuntimeExecutor(d.Adapters, NodeRegistry.CreateDefault());
        Assert.ThrowsExactly<OperationCanceledException>(() => executor.Execute(plan, ".", guard.Token));
        Assert.IsNotNull(guard.Reason);
        Assert.IsEmpty(d.Events);
    }

    [TestMethod]
    public async Task ProtectionDoesNotLeakToOtherInvocationsOrNestedManualRuns()
    {
        using var outer = new HotkeyInputGuard(true, default);
        var root = new ExecutionHolds();
        root.PressKey("Ctrl");
        using var other = new ExecutionHolds().WatchWait("别的图")!;
        other.Begin();
        await Task.Run(() =>
        {
            Assert.AreSame(outer, HotkeyInputGuard.Current);
            using var manual = new HotkeyInputGuard(false, default);
            var nested = new ExecutionHolds();
            nested.PressKey("Ctrl");
            Assert.IsNull(nested.WatchWait("手动"));
            nested.RejectUnboundedInput("手动");
        });
        Assert.AreSame(outer, HotkeyInputGuard.Current);
        Assert.IsFalse(outer.Token.IsCancellationRequested);
        using var ownWait = root.WatchWait("本图")!;
        Assert.ThrowsExactly<OperationCanceledException>(ownWait.Begin);
        Assert.IsTrue(outer.Token.IsCancellationRequested);
    }

    [TestMethod]
    public void FirstSuccessfulConditionAndTransientSiblingHoldsRemainLegal()
    {
        using var guard = new HotkeyInputGuard(true, default);
        var root = new ExecutionHolds();
        var join = root.BeginParallel();
        var a = join.BeginParallel();
        var b = join.BeginParallel();
        using var wait = b.WatchWait("B")!;
        a.PressKey("Ctrl");
        Assert.AreEqual(1L, root.InputVersion);
        Assert.AreEqual(0L, b.InputVersion);
        Assert.IsFalse(b.HoldingInput);
        wait.Begin();
        a.ReleaseKey("Ctrl");
        a.CompleteBranch();
        var g = new BlueprintGraph();
        var press = Press(g);
        g.Link(g.Start, press);
        g.Link(press, Wait(g, ready: true));
        var d = new Device();
        var result = new GraphRuntimeExecutor(d.Adapters, NodeRegistry.CreateDefault()).Execute(g.Reload(), ".", guard.Token);
        Assert.IsTrue(result.Success, result.Message);
        Assert.IsNull(guard.Reason);
        Assert.IsFalse(guard.Token.IsCancellationRequested);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InfiniteLoopProtectsActualBackEdgeButNotBreak(bool once)
    {
        var g = new BlueprintGraph();
        var loop = (WhileLoopNodeViewModel)g.Add(WhileLoop);
        loop.LoopMode = WhileLoopMode.Infinite;
        var move = (MouseMoveNodeViewModel)g.Add(MouseMove);
        move.PositionX = 20;
        move.PositionY = 30;
        g.Link(g.Start, loop);
        g.Link(loop, move, "exec_loop_body");
        if (once) g.Link(move, g.Add(LoopBreak));
        using var limit = new CancellationTokenSource(3000);
        using var guard = new HotkeyInputGuard(true, limit.Token);
        var d = new Device();
        var executor = new GraphRuntimeExecutor(d.Adapters, NodeRegistry.CreateDefault());
        var plan = g.Reload();
        if (once) Assert.IsTrue(executor.Execute(plan, ".", guard.Token).Success);
        else
        {
            Assert.ThrowsExactly<OperationCanceledException>(() => executor.Execute(plan, ".", guard.Token));
            Assert.IsNotNull(guard.Reason);
        }
        CollectionAssert.AreEqual(new[] { "move" }, d.Events);
    }
}
