using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;
using static AutomationStudioWpf.Graph.PressReleaseMode;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ClickCancellationTests
{
    private static NodeBaseViewModel Input(BlueprintGraph g, bool mouse, PressReleaseMode action)
    {
        if (mouse)
        {
            var button = (MouseClickNodeViewModel)g.Add(MouseClick);
            button.PositionX = 120;
            button.PositionY = 30;
            button.OperationMode = action;
            return button;
        }
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "Q";
        key.OperationMode = action;
        return key;
    }

    // Keep production ownership and rollback; replace only native transitions.
    private static GraphRuntimeExecutor Engine(Action<bool> send, Action pause, IWindowAdapter? window = null)
    {
        var keyboard = new Win32KeyboardAdapter((_, up) => send(up), pause);
        var mouse = new Win32MouseAdapter((_, up) => send(up), _ => { }, _ => { }, pause);
        return new(new RuntimeAdapters(mouse, keyboard, window!, null!, null!, null!), NodeRegistry.CreateDefault());
    }

    [TestMethod]
    [DataRow(false, "during-click")]
    [DataRow(true, "during-click")]
    [DataRow(false, "during-up")]
    [DataRow(true, "during-up")]
    [DataRow(false, "timeout")]
    [DataRow(true, "timeout")]
    [DataRow(false, "complete")]
    [DataRow(true, "complete")]
    public void RestoresAPriorHoldOnlyIfTheRunIsStillActive(bool mouse, string mode)
    {
        var g = new BlueprintGraph();
        var press = Input(g, mouse, Press);
        var click = Input(g, mouse, Click);
        g.Link(g.Start, press);
        g.Link(press, click);
        var plan = g.Reload();
        var events = new List<string>();
        using var stop = new CancellationTokenSource(5000);
        var executor = Engine(up =>
        {
            events.Add(up ? "UP" : "DOWN");
            if (mode == "during-up" && up) stop.Cancel();
        }, () =>
        {
            if (mode == "during-click") stop.Cancel();
            if (mode == "timeout") ExecutionBudget.CurrentToken.WaitHandle.WaitOne(3000);
        });
        using var budget = new ExecutionBudget(mode == "timeout" ? TimeSpan.FromMilliseconds(300) : null, stop.Token);
        if (mode != "complete")
        {
            Assert.ThrowsExactly<OperationCanceledException>(() => executor.Execute(plan, ".", budget.Token));
            CollectionAssert.AreEqual(new[] { "DOWN", "DOWN", "UP" }, events);
        }
        else
        {
            Assert.IsTrue(executor.Execute(plan, ".", budget.Token).Success);
            CollectionAssert.AreEqual(new[] { "DOWN", "DOWN", "UP", "DOWN", "UP" }, events);
        }
        executor.ReleaseAllInputs();
        Assert.AreEqual(mode == "complete" ? 5 : 3, events.Count);
    }

    private sealed class FailedPeer : IWindowAdapter
    {
        internal readonly TaskCompletionSource Click = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<CancellationToken> Worker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WindowSelectionResult WaitWindowByProcessName(string name, int timeout, int interval, CancellationToken ct)
        {
            Worker.TrySetResult(ct);
            Click.Task.Wait(ct);
            throw new InvalidOperationException("Simulated failed sibling");
        }
        public WindowSelectionResult SelectWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string name) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => throw new NotSupportedException();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AFailedSiblingDoesNotCancelTheParentsHold(bool mouse)
    {
        var g = new BlueprintGraph();
        var press = Input(g, mouse, Press);
        var fork = g.Add(MultiThread);
        g.Link(g.Start, press);
        g.Link(press, fork);
        g.Link(fork, Input(g, mouse, Click), MT.ThreadOutputPinName(1));
        g.Link(fork, Input(g, mouse, Release), MT.FailedPinName);
        CollectionAssert.AreEqual(new[] { "DOWN", "DOWN", "UP", "DOWN", "UP" }, CancelPeerDuringClick(g, fork));
    }

    private static List<string> CancelPeerDuringClick(BlueprintGraph g, NodeBaseViewModel fork)
    {
        var wait = (CommonNodeViewModel)g.Add(WaitWindow);
        wait.Number = 2000;
        wait.Number2 = 50;
        wait.Text = "fixture";
        g.Link(fork, wait, MT.ThreadOutputPinName(2));

        var peer = new FailedPeer();
        var events = new List<string>();
        bool workerStopped = false;
        using var stop = new CancellationTokenSource(6000);
        var executor = Engine(up => events.Add(up ? "UP" : "DOWN"), () =>
        {
            var worker = peer.Worker.Task.WaitAsync(stop.Token).GetAwaiter().GetResult();
            peer.Click.TrySetResult();
            workerStopped = worker.WaitHandle.WaitOne(3000);
        }, peer);
        var result = executor.Execute(g.Reload(), ".", stop.Token);
        Assert.IsTrue(result.Success, result.Message);
        Assert.IsTrue(workerStopped);
        Assert.IsFalse(stop.IsCancellationRequested);
        return events;
    }

    [TestMethod]
    [DataRow(false, "same")]
    [DataRow(true, "same")]
    [DataRow(false, "ancestor")]
    [DataRow(true, "ancestor")]
    [DataRow(false, "child")]
    [DataRow(true, "child")]
    [DataRow(false, "joined")]
    [DataRow(true, "joined")]
    [DataRow(false, "new-press")]
    [DataRow(true, "new-press")]
    [DataRow(false, "explicit-up")]
    [DataRow(true, "explicit-up")]
    public void ACancelledOwnerNeverRepressesDuringRollback(bool mouse, string path)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var press = Input(g, mouse, Press);
        var click = Input(g, mouse, Click);
        var first = MT.ThreadOutputPinName(1);
        g.Link(g.Start, fork);
        if (path is "child" or "joined")
        {
            var inner = g.Add(MultiThread);
            g.Link(fork, inner, first);
            g.Link(inner, press, first);
            if (path == "joined") g.Link(inner, click, MT.CompletedPinName);
            else g.Link(press, click);
        }
        else
        {
            g.Link(fork, press, first);
            if (path == "ancestor")
            {
                var inner = g.Add(MultiThread);
                g.Link(press, inner);
                g.Link(inner, click, first);
            }
            else g.Link(press, click);
        }
        if (path == "new-press")
        {
            var again = Input(g, mouse, Press);
            g.Link(fork, again, MT.FailedPinName);
            g.Link(again, Input(g, mouse, Release));
        }
        else if (path == "explicit-up") g.Link(fork, Input(g, mouse, Release), MT.FailedPinName);
        else g.Print(fork, "recovered", MT.FailedPinName);

        var expected = new List<string> { "DOWN", "DOWN", "UP" };
        if (path == "new-press") expected.AddRange(["DOWN", "UP"]);
        CollectionAssert.AreEqual(expected, CancelPeerDuringClick(g, fork));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void APreviouslyCommittedHoldBelongsToTheParent(bool mouse, bool repeat)
    {
        var g = new BlueprintGraph();
        var first = MT.ThreadOutputPinName(1);
        var previous = g.Add(MultiThread);
        var fork = g.Add(MultiThread);
        var click = Input(g, mouse, Click);
        g.Link(g.Start, previous);
        g.Link(previous, Input(g, mouse, Press), first);
        g.Link(previous, fork, MT.CompletedPinName);
        if (repeat)
        {
            var second = Input(g, mouse, Press);
            g.Link(fork, second, first);
            g.Link(second, click);
        }
        else g.Link(fork, click, first);
        g.Link(fork, Input(g, mouse, Release), MT.FailedPinName);
        var expected = new List<string> { "DOWN", "DOWN", "UP", "DOWN", "UP" };
        if (repeat) expected.Insert(1, "DOWN");
        CollectionAssert.AreEqual(expected, CancelPeerDuringClick(g, fork));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ACommittedGroupTransfersItsHoldWithoutDuplicateCleanup(bool mouse)
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var press = Input(g, mouse, Press);
        var click = Input(g, mouse, Click);
        g.Link(g.Start, fork);
        g.Link(fork, press, MT.ThreadOutputPinName(1));
        g.Link(press, click);
        g.Link(fork, Input(g, mouse, Release), MT.CompletedPinName);
        var events = new List<string>();
        using var stop = new CancellationTokenSource(5000);
        var engine = Engine(up => events.Add(up ? "UP" : "DOWN"), () => { });
        var result = engine.Execute(g.Reload(), ".", stop.Token);
        Assert.IsTrue(result.Success, result.Message);
        engine.ReleaseAllInputs();
        CollectionAssert.AreEqual(new[] { "DOWN", "DOWN", "UP", "DOWN", "UP" }, events);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AClickMayNotReleaseAnotherOwnersHold(bool shared)
    {
        var events = new List<bool>();
        var keyboard = new Win32KeyboardAdapter((_, up) => events.Add(up), () => { });
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using (RuntimeExecutionInputContext.Enter(a)) keyboard.ExecuteKey("Q", Press);
        using (RuntimeExecutionInputContext.Enter(b))
        {
            if (shared) keyboard.ExecuteKey("Q", Press);
            Assert.ThrowsExactly<InvalidOperationException>(() => keyboard.ExecuteKey("Q", Click));
        }
        var scoped = (IExecutionScopedInputAdapter)keyboard;
        scoped.ReleaseExecution(b);
        CollectionAssert.AreEqual(new[] { false }, events);
        scoped.ReleaseExecution(a);
        CollectionAssert.AreEqual(new[] { false, true }, events);
    }
}
