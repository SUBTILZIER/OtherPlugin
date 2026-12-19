using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ParallelLifetimeTests
{
    [TestMethod]
    [DataRow(DoOnce, "hit")]
    [DataRow(DoN, "hit|hit")]
    [DataRow(FlipFlop, "A|B|A|B")]
    [DataRow(MultiGate, "0|1")]
    [DataRow(Gate, "hit|hit")]
    public void GatesRememberTheirPathButResetOnNewCalls(NodeKind kind, string expected)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 4;
        var fork = g.Add(MultiThread);
        g.Link(g.Start, loop);
        g.Link(loop, fork, "exec_loop_body");
        g.Link(fork, g.Flow(DoOnce), MT.ThreadOutputPinName(2));
        var gate = kind == DoN ? g.Flow(kind, ("limit", "2")) : g.Flow(kind);
        if (kind == Gate)
        {
            var seq = g.Flow(Sequence);
            g.Link(fork, seq, MT.ThreadOutputPinName(1));
            g.Link(seq, gate, FlowSpec.Path(0), "exec_toggle");
            g.Link(seq, gate, FlowSpec.Path(1));
        }
        else g.Link(fork, gate, MT.ThreadOutputPinName(1));
        switch (kind)
        {
            case MultiGate:
                g.Print(gate, "0", FlowSpec.Path(0));
                g.Print(gate, "1", FlowSpec.Path(1));
                break;
            case FlipFlop:
                g.Print(gate, "A", "exec_a");
                g.Print(gate, "B", "exec_b");
                break;
            default:
                g.Print(gate, "hit");
                break;
        }
        var plan = g.Reload();
        g.Run(expected, plan);
        g.Run(expected, plan);
    }

    [TestMethod]
    public void IndependentPortsCanEachPassTheSameDoOnceOnce()
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 3;
        var fork = g.Add(MultiThread);
        var once = g.Flow(DoOnce);
        g.Link(g.Start, loop);
        g.Link(loop, fork, "exec_loop_body");
        g.Link(fork, once, MT.ThreadOutputPinName(1));
        g.Link(fork, once, MT.ThreadOutputPinName(2));
        g.Print(once, "ok");
        g.Run("ok|ok");
    }

    [TestMethod]
    public void LoopBackInBranchStartsWithTheSecondDrawNotTheFirst()
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var gate = g.Flow(DoN, ("limit", "5"));
        var stream = g.Number(StreamInteger, 1, 10, 42);
        g.Link(g.Start, fork);
        g.Link(fork, gate, MT.ThreadOutputPinName(1));
        var print = g.Print(gate, "");
        g.Link(stream, print, "value", "message");
        g.Link(print, gate);
        g.Run("3|5|3|5|7");
    }

    [TestMethod]
    public void SecondPollInBranchUsesNextSample()
    {
        var g = new BlueprintGraph();
        var fork = g.Add(MultiThread);
        var wait = g.Flow(WaitUntil, ("timeout_ms", "2000"), ("interval_ms", "10"));
        var check = g.Number(IntegerGreaterEqual, 0, 5);
        var stream = g.Number(StreamInteger, 1, 10, 42);
        g.Link(g.Start, fork);
        g.Link(fork, wait, MT.ThreadOutputPinName(1));
        g.Link(stream, check, "value", "a");
        g.Link(check, wait, "value", "condition");
        g.Link(stream, g.Print(wait, ""), "value", "message");
        StringAssert.Contains(g.Run("5").Single(x => x.NodeId == wait.Id).Message, "检查 2 次");
    }

    [TestMethod]
    [DataRow(0, 1, false)]
    [DataRow(1, 0, false)]
    [DataRow(0, 0, true)]
    [DataRow(1, 1, true)]
    public void WritingBaselineStillParticipatesInConflictDetection(int first, int second, bool expected)
    {
        using var root = new RuntimeContext();
        root.Set("shared", "value", 0);
        var snapshot = root.SnapshotValues();
        using var left = root.Fork(snapshot);
        using var right = root.Fork(snapshot);
        left.Set("shared", "value", first);
        right.Set("shared", "value", second);
        using var staging = root.Fork(snapshot);
        Assert.IsTrue(staging.TryMergeChanges(left.GetChangesSince(snapshot), snapshot, out _));
        Assert.AreEqual(expected, staging.TryMergeChanges(right.GetChangesSince(snapshot), snapshot, out string conflict));
        if (!expected) Assert.AreEqual("shared:value", conflict);
        Assert.IsTrue(root.TryGet<int>("shared", "value", out var source) && source == 0);
    }

    [TestMethod]
    public void FreshExternalOutputsSurviveLoopReentryIncludingForkedLoopOwnership()
    {
        using var root = new RuntimeContext();
        var snapshot = root.SnapshotValues();
        using var fork = root.Fork(snapshot);
        fork.EnterLoop("loop");
        fork.PrepareIteration(false);
        fork.Set("old", "value", 1);
        fork.Set("new", "value", 1);
        fork.LeaveLoop();
        Assert.IsTrue(root.TryMergeChanges(fork.GetChangesSince(snapshot), snapshot, out _));
        root.Set("new", "value", 2);
        root.EnterLoop("loop");
        Assert.IsFalse(root.TryGetRaw("old", "value", out _));
        Assert.IsTrue(root.TryGet<int>("new", "value", out var fresh) && fresh == 2);
        root.LeaveLoop();
    }

    // No real window, process, keyboard or mouse. Events define the order;
    // timeouts only bound a possible regression in device scheduling.
    private sealed class Station : IWindowAdapter, IProcessAdapter, IDisposable
    {
        internal readonly ManualResetEventSlim Waiting = new();
        internal readonly ManualResetEventSlim Started = new();
        internal readonly ManualResetEventSlim Release = new();

        public WindowSelectionResult WaitWindowByProcessName(string name, int timeout, int interval, CancellationToken ct)
        {
            Waiting.Set();
            Started.Wait(ct);
            return new(true, name, "appeared");
        }

        public ProcessStartResult StartProgram(string path, int timeout, ProgramStartFailureAction action, int retries, CancellationToken ct)
        {
            Started.Set();
            Release.Wait(ct);
            return new(true, "fixture", "started");
        }

        public WindowSelectionResult SelectWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string name) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => [];
        public void Dispose()
        {
            Waiting.Dispose();
            Started.Dispose();
            Release.Dispose();
        }
    }

    [TestMethod]
    public async Task WindowWaitAllowsLaunchAndQueuedDeviceAcquisitionCancels()
    {
        using var station = new Station();
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, null!, station, station, null!, null!),
            NodeRegistry.CreateDefault()) { Journal = journal };
        var a = new BlueprintGraph();
        var wait = (CommonNodeViewModel)a.Add(WaitWindow);
        wait.Text = "fixture";
        wait.Number = 0;
        a.Link(a.Start, wait);
        var b = new BlueprintGraph();
        var start = (StartProgramNodeViewModel)b.Add(StartProgram);
        start.ProgramPath = typeof(Station).Assembly.Location;
        b.Link(b.Start, start);
        var waitPlan = a.Reload();
        var launchPlan = b.Reload();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var pending = Task.Run(() => runtime.Execute(waitPlan, ".", timeout.Token));
        Assert.IsTrue(station.Waiting.Wait(3000));
        var launching = Task.Run(() => runtime.Execute(launchPlan, ".", timeout.Token));
        try
        {
            Assert.IsTrue(station.Started.Wait(3000));
            Assert.IsTrue((await pending.WaitAsync(TimeSpan.FromSeconds(3))).Success);
            var queued = Task.Run(() => runtime.Execute(launchPlan, ".", cancel.Token));
            Assert.IsTrue(SpinWait.SpinUntil(() => journal.Snapshot().Count(r => r.NodeId == start.Id && r.State == StepState.Running) == 2, 3000));
            cancel.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await queued.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.IsFalse(launching.IsCompleted);
        }
        finally
        {
            station.Release.Set();
            if (!station.Started.IsSet) timeout.Cancel();
        }
        Assert.IsTrue((await launching).Success);
    }
}
