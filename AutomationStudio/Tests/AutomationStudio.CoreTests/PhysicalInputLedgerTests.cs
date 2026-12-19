using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.PressReleaseMode;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class PhysicalInputLedgerTests
{
    // Exercise both production adapters with only the lowest level I/O
    // replaced. No key, pointer or shell action reaches the test desktop.
    private sealed class Driver
    {
        internal readonly List<string> Log = [];
        internal readonly HashSet<string> Down = [];
        internal Func<string, bool, bool> Reject = (_, _) => false;
        internal readonly Win32KeyboardAdapter Keyboard;
        internal readonly Win32MouseAdapter Mouse;
        internal readonly GraphRuntimeExecutor Engine;

        internal Driver()
        {
            Keyboard = new Win32KeyboardAdapter((code, up) => Send("K" + code, up), () => { });
            Mouse = new Win32MouseAdapter((code, up) => Send("M" + code, up),
                _ => Log.Add("move"), _ => Log.Add("wheel"), () => { });
            Engine = new GraphRuntimeExecutor(new RuntimeAdapters(Mouse, Keyboard, null!, null!, null!, null!),
                NodeRegistry.CreateDefault());
        }

        private void Send(string key, bool up)
        {
            bool fail = Reject(key, up);
            Log.Add($"{key}:{(up ? "up" : "down")}{(fail ? "!" : "")}");
            if (fail) throw new InvalidOperationException("simulated driver error");
            if (up) Down.Remove(key);
            else Down.Add(key);
        }

        internal GraphExecutionResult Execute(BlueprintGraph g)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            return Engine.Execute(g.Reload(), ".", stop.Token);
        }
    }

    private static NodeBaseViewModel Input(BlueprintGraph g, bool mouse, PressReleaseMode mode)
    {
        if (!mouse)
        {
            var key = (KeyboardNodeViewModel)g.Add(Keyboard);
            key.Key = "Ctrl";
            key.OperationMode = mode;
            return key;
        }
        var button = (MouseClickNodeViewModel)g.Add(MouseClick);
        button.PositionX = 100;
        button.PositionY = 200;
        button.OperationMode = mode;
        return button;
    }

    private static BlueprintGraph Make(bool mouse, string action)
    {
        var g = new BlueprintGraph();
        var key = Input(g, mouse, action == "click" ? Click : Press);
        g.Link(g.Start, key);
        if (action == "pair") g.Link(key, Input(g, mouse, Release));
        return g;
    }

    [TestMethod]
    [DataRow(false, "down")]
    [DataRow(true, "down")]
    [DataRow(false, "pair")]
    [DataRow(true, "pair")]
    [DataRow(false, "click")]
    [DataRow(true, "click")]
    [DataRow(false, "scope")]
    [DataRow(true, "scope")]
    public void RejectedTransitionsLeaveNoGhostOnNextRun(bool mouse, string action)
    {
        var d = new Driver();
        int attempts = 0;
        d.Reject = (_, up) => up == (action != "down") && attempts++ == 0;
        var first = d.Execute(Make(mouse, action));
        Assert.AreEqual(action != "down", first.Success, first.Message);
        Assert.IsEmpty(d.Down);
        string name = mouse ? "MLeft" : "K" + KeyboardKeys.PhysicalKey("Ctrl");
        var sent = d.Log.Where(s => s != "move").ToArray();
        CollectionAssert.AreEqual(action == "down" ? new[] { name + ":down!" } :
            new[] { name + ":down", name + ":up!", name + ":up" }, sent);
        d.Log.Clear();
        Assert.IsTrue(d.Execute(Make(mouse, "pair")).Success);
        Assert.IsEmpty(d.Down);
        CollectionAssert.AreEqual(new[] { name + ":down", name + ":up" }, d.Log.Where(s => s != "move").ToArray());
        d.Log.Clear();
        d.Engine.ReleaseAllInputs();
        Assert.IsEmpty(d.Log);
    }

    [TestMethod]
    [DataRow(false, "pair")]
    [DataRow(true, "pair")]
    [DataRow(false, "click")]
    [DataRow(true, "click")]
    [DataRow(false, "scope")]
    [DataRow(true, "scope")]
    public void PersistentFailureBlocksBothDevicesUntilRepair(bool mouse, string action)
    {
        var d = new Driver();
        d.Reject = (_, up) => up;
        var failure = d.Execute(Make(mouse, action));
        Assert.IsFalse(failure.Success);
        StringAssert.Contains(failure.Message, "抬起");
        Assert.HasCount(1, d.Down);
        d.Log.Clear();
        Assert.IsFalse(d.Execute(Make(!mouse, "pair")).Success);
        Assert.IsTrue(d.Log.Count > 0 && d.Log.All(s => s.EndsWith(":up!")));
        d.Log.Clear();
        d.Reject = (_, _) => false;
        Assert.IsTrue(d.Execute(Make(!mouse, "pair")).Success);
        Assert.IsTrue(d.Log[0].EndsWith(":up"));
        Assert.IsEmpty(d.Down);
        Assert.AreEqual(1, d.Log.Count(s => s.EndsWith(":down")));
        Assert.AreEqual(2, d.Log.Count(s => s.EndsWith(":up")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WorkerDeliveryFaultCannotContinueOnFailurePin(bool mouse)
    {
        var d = new Driver();
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        g.Link(g.Start, fork);
        g.Link(fork, Input(g, mouse, Click), MT.ThreadOutputPinName(1));
        g.Link(fork, Input(g, !mouse, Click), MT.FailedPinName);
        int failures = 0;
        d.Reject = (_, up) => up && ++failures <= 2;
        var result = d.Execute(g);
        Assert.IsFalse(result.Success);
        Assert.IsEmpty(d.Down);
        Assert.AreEqual(1, d.Log.Count(s => s.EndsWith(":down")));
        Assert.AreEqual(2, d.Log.Count(s => s.EndsWith(":up!")));
    }

    [TestMethod]
    public void TwoOwnersAndRepeatedPressReleaseOnlyOnce()
    {
        var d = new Driver();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using (RuntimeExecutionInputContext.Enter(a))
        {
            d.Keyboard.ExecuteKey("Ctrl", Press);
            d.Keyboard.ExecuteKey("LControl", Press);
        }
        using (RuntimeExecutionInputContext.Enter(b)) d.Keyboard.ExecuteKey("Control", Press);
        Assert.HasCount(2, d.Log);
        var scope = (IExecutionScopedInputAdapter)d.Keyboard;
        scope.ReleaseExecution(a);
        Assert.HasCount(1, d.Down);
        Assert.HasCount(2, d.Log);
        scope.ReleaseExecution(b);
        scope.ReleaseExecution(a);
        Assert.IsEmpty(d.Down);
        Assert.HasCount(3, d.Log);
    }

    [TestMethod]
    public void MiddleButtonAndWheelShareOnePhysicalHold()
    {
        var d = new Driver();
        d.Mouse.ExecuteScroll(ScrollWheelAction.Press, 120, 1, 0, default);
        d.Mouse.ExecuteButton(MouseButton.Middle, Release);
        d.Engine.ReleaseAllInputs();
        Assert.IsEmpty(d.Down);
        CollectionAssert.AreEqual(new[] { "MMiddle:down", "MMiddle:up" }, d.Log);
    }

    [TestMethod]
    public void OneFaultDoesNotSkipCleanupOfOtherKeysOrDevices()
    {
        var d = new Driver();
        d.Keyboard.ExecuteKey("Ctrl", Press);
        d.Keyboard.ExecuteKey("E", Press);
        d.Mouse.ExecuteButton(MouseButton.Left, Press);
        string e = "K" + KeyboardKeys.PhysicalKey("E");
        d.Reject = (key, up) => up && key == e;
        Assert.ThrowsExactly<AggregateException>(d.Engine.ReleaseAllInputs);
        CollectionAssert.AreEqual(new[] { e }, d.Down.ToArray());
        d.Reject = (_, _) => false;
        d.Log.Clear();
        d.Engine.ReleaseAllInputs();
        CollectionAssert.AreEqual(new[] { e + ":up" }, d.Log);
        Assert.IsEmpty(d.Down);
    }

    [TestMethod]
    public void FailedRestoreAfterClickDoesNotInventARepress()
    {
        var d = new Driver();
        int downs = 0;
        d.Reject = (_, up) => !up && ++downs == 3;
        d.Keyboard.ExecuteKey("Ctrl", Press);
        Assert.ThrowsExactly<InputStateException>(() => d.Keyboard.ExecuteKey("Ctrl", Click));
        Assert.IsEmpty(d.Down);
        d.Log.Clear();
        d.Engine.ReleaseAllInputs();
        Assert.IsEmpty(d.Log);
        d.Keyboard.ExecuteKey("Ctrl", Press);
        d.Keyboard.ExecuteKey("Ctrl", Release);
        Assert.HasCount(2, d.Log);
    }
}
