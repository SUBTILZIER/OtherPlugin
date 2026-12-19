using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Nodes.Input;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

// No real process, window, Python worker or physical input. Passing an
// existing path exercises file validation while the fake launcher records IO.
[TestClass]
public sealed class WindowExecutionTests
{
    private static string Existing => typeof(WindowExecutionTests).Assembly.Location;

    private sealed class Handle(Func<int?> read) : ProcessAdapter.IStartedProcess
    {
        public int Reads, Closes;
        public int? ReadExitCode() { Reads++; return read(); }
        public void Dispose() => Closes++;
    }

    private sealed class Inputs : IProcessAdapter, IWindowAdapter, IKeyboardAdapter, IPythonScriptAdapter
    {
        public int WindowLag;
        public int Clicks;
        public bool MissingImage;
        public Action<string, CancellationToken>? Observe;
        public List<(int Timeout, int Retries)> Calls { get; } = [];
        public ProcessStartResult StartProgram(string path, int wait, ProgramStartFailureAction action, int retries, CancellationToken ct)
        {
            Calls.Add((wait, retries));
            return new(true, "fixture", "started");
        }

        public void ExecuteKey(string key, PressReleaseMode mode) => Interlocked.Increment(ref Clicks);
        public void ReleaseAllKeys() => throw new NotSupportedException();
        public WindowSelectionResult WaitWindowByProcessName(string name, int timeout, int interval, CancellationToken ct)
        {
            CancellationWait.WaitOrThrow(WindowLag, ct);
            Observe?.Invoke(name, ct);
            return new(true, name, "found");
        }

        public PythonScriptResult RunJsonScript(string script, object payload, TimeSpan timeout, CancellationToken ct)
        {
            CancellationWait.WaitOrThrow(WindowLag, ct);
            Observe?.Invoke("image", ct);
            if (MissingImage)
                return new(true, 0, """{"found":false,"score":0,"matches":[]}""", "", "ok");
            return new(true, 0, """{"found":true,"score":1,"matches":[{"centerX":9,"centerY":7}]}""", "", "ok");
        }

        public WindowSelectionResult SelectWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string name) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => throw new NotSupportedException();

        internal GraphRuntimeExecutor Runtime(IProcessAdapter? process = null, ExecutionJournal? journal = null) => new(
            new RuntimeAdapters(null!, this, this, process ?? this, this, null!), NodeRegistry.CreateDefault())
            { Journal = journal };
    }

    private static BlueprintGraph Launch(int timeout, int retries)
    {
        var graph = new BlueprintGraph();
        var program = (StartProgramNodeViewModel)graph.Add(StartProgram);
        program.ProgramPath = Existing;
        program.WaitTimeoutMs = timeout;
        program.FailureAction = ProgramStartFailureAction.Retry;
        program.RetryCount = retries;
        graph.Link(graph.Start, program);
        return graph;
    }

    [TestMethod]
    [DataRow(0, 0, 60000)]
    [DataRow(550, 0, 550)]
    [DataRow(120, 1, 120)]
    [DataRow(802, 3, 802)]
    public void ModernLaunchHasIdenticalArgumentsBeforeAndAfterSaving(int timeout, int retries, int effective)
    {
        var graph = Launch(timeout, retries);
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = graph.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        var build = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([asset]), asset.Id);
        Assert.IsTrue(build.Success);
        var plan = build.ReadModel!.ConfiguredPlan(asset.Id);
        Assert.IsTrue(plan.Success);
        var inputs = new Inputs();
        var executor = inputs.Runtime();
        Assert.IsTrue(executor.Execute(graph.Canvas.BuildExecutionPlan(), ".").Success);
        Assert.IsTrue(executor.Execute(graph.Reload(), ".").Success);
        Assert.IsTrue(executor.Execute(plan.MainPlan!, ".", plan.AssetLibrary!).Success);
        Assert.HasCount(3, inputs.Calls);
        foreach (var call in inputs.Calls) Assert.AreEqual((effective, retries), call);
    }

    [TestMethod]
    public void LegacyLaunchOnlyUsesRepurposedFieldsUntilSaved()
    {
        var old = new NodeFileModel
        {
            Id = "launch", NodeTypeKey = "start_program", ImagePath = Existing,
            DelayMs = 1400, ScrollAction = "Retry", ScrollSpeed = 5
        };
        var n = (StartProgramNodeViewModel)NodeSerializer.FromFileModel(old)!;
        Assert.AreEqual(5, n.RetryCount);
        Assert.AreEqual(1400, n.WaitTimeoutMs);
        Assert.AreEqual(ProgramStartFailureAction.Retry, n.FailureAction);
        Assert.AreEqual(Existing, n.ProgramPath);
        n.RetryCount = 0;
        var modern = NodeSerializer.ToFileModel(n);
        modern.ScrollSpeed = 87;
        Assert.AreEqual(0, ((StartProgramNodeViewModel)NodeSerializer.FromFileModel(modern)!).RetryCount);
    }

    [TestMethod]
    [DataRow("alive", true, 1)]
    [DataRow("cleanExit", true, 1)]
    [DataRow("untracked", false, 1)]
    [DataRow("uncertain", false, 1)]
    [DataRow("failed", false, 3)]
    [DataRow("recover", true, 2)]
    [DataRow("noRetry", false, 1)]
    [DataRow("longReturn", true, 1)]
    [DataRow("overflow", true, 1)]
    public void RetryOnlyIfFailureIsConfirmed(string mode, bool success, int expected)
    {
        int calls = 0, grants = 0;
        bool leased = false;
        var handles = new List<Handle>();
        var adapter = new ProcessAdapter(_ =>
        {
            Assert.IsTrue(leased);
            calls++;
            if (mode == "untracked") return null;
            if (mode == "longReturn") Thread.Sleep(45);
            var child = new Handle(() =>
            {
                Assert.IsFalse(leased, "Status check holds the lease");
                return mode switch
                {
                    "alive" or "longReturn" or "overflow" => null,
                    "cleanExit" => 0,
                    "uncertain" => throw new InvalidOperationException("query denied"),
                    "recover" when calls > 1 => null,
                    _ => 2
                };
            });
            handles.Add(child);
            return child;
        });
        using var watchdog = new CancellationTokenSource(3000);
        int retries = mode switch { "noRetry" => 0, "overflow" => int.MaxValue, _ => 2 };
        var result = adapter.StartProgram(Existing, 10, ProgramStartFailureAction.Retry, retries, watchdog.Token, run =>
        {
            grants++;
            leased = true;
            try { run(); } finally { leased = false; }
        });
        Assert.AreEqual(success, result.Success);
        Assert.AreEqual(expected, grants);
        Assert.AreEqual(expected, calls);
        Assert.IsTrue(handles.All(child => child.Reads > 0 && child.Closes == 1));
    }

    [TestMethod]
    public void UnavailableProcessStatusDoesNotTriggerALateProbeOrASecondLaunch()
    {
        int calls = 0, reads = 0;
        var handle = new Handle(() => ++reads == 1 ? throw new InvalidOperationException("unavailable") : 2);
        var adapter = new ProcessAdapter(_ => ++calls == 1 ? handle : null);
        var result = adapter.StartProgram(Existing, 1180, ProgramStartFailureAction.Retry, 2, default);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, reads);
        Assert.AreEqual(1, handle.Closes);
    }

    [TestMethod]
    public void CancellationAfterLaunchDisposesOnlyTheHandleAndSkipsRetries()
    {
        using var stop = new CancellationTokenSource();
        var handle = new Handle(() => 1);
        int calls = 0;
        var adapter = new ProcessAdapter(_ =>
        {
            calls++;
            stop.Cancel();
            return handle;
        });
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            adapter.StartProgram(Existing, 60000, ProgramStartFailureAction.Retry, 3, stop.Token));
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, handle.Closes);
        Assert.AreEqual(0, handle.Reads);
    }

    [TestMethod]
    public void DecliningShellConfirmationIsNotRetried()
    {
        int calls = 0;
        var adapter = new ProcessAdapter(_ =>
        {
            calls++;
            throw new Win32Exception(1223);
        });
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            adapter.StartProgram(Existing, 20, ProgramStartFailureAction.Retry, 3, default));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow(ProgramStartFailureAction.None, 5, false)]
    [DataRow(ProgramStartFailureAction.Retry, 0, false)]
    [DataRow(ProgramStartFailureAction.Retry, 1, true)]
    public void AFailedStartOnlyRetriesWhenRequested(ProgramStartFailureAction action, int retries, bool recover)
    {
        int calls = 0;
        var handle = new Handle(() => null);
        var adapter = new ProcessAdapter(_ => ++calls == 1 ? throw new IOException("fixture") : handle);
        var result = adapter.StartProgram(Existing, 10, action, retries, default);
        Assert.AreEqual(recover, result.Success);
        Assert.AreEqual(recover ? 2 : 1, calls);
        Assert.AreEqual(recover ? 1 : 0, handle.Closes);
    }

    [TestMethod]
    public async Task CancellingDuringBackoffPreventsRelaunch()
    {
        int calls = 0;
        using var released = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource(5000);
        var adapter = new ProcessAdapter(_ =>
        {
            calls++;
            throw new IOException("fixture");
        });
        var task = Task.Factory.StartNew(() =>
            adapter.StartProgram(Existing, 60000, ProgramStartFailureAction.Retry, 4, stop.Token,
                launch => { launch(); released.Set(); }), TaskCreationOptions.LongRunning);
        Assert.IsTrue(released.Wait(2500));
        stop.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("external")]
    [DataRow("guard")]
    [DataRow("local")]
    public void AdapterCancellationStopsItsSiblingAndOnlyLocalFailureUsesTheRecoveryPin(string cause)
    {
        using var entered = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource(6000);
        // Deliberately use a different caller token: guard cancellation
        // must stop the whole graph without cancelling the caller's source.
        using var guard = new HotkeyInputGuard(cause == "guard", default);
        int aborted = 0;
        var inputs = new Inputs
        {
            Observe = (name, token) =>
            {
                if (name == "abort")
                {
                    Assert.IsTrue(entered.Wait(3000));
                    Interlocked.Increment(ref aborted);
                    if (cause == "external") stop.Cancel();
                    if (cause == "guard") guard.Reject("fixture", "无限等待");
                    throw new OperationCanceledException("fixture aborted", token);
                }
                entered.Set();
                // A worker which treats a local adapter cancellation as an
                // external stop lets this sibling proceed to a real action.
                CancellationWait.WaitOrThrow(1500, token);
            }
        };
        var graph = new BlueprintGraph();
        var parallel = graph.Add(MultiThread);
        graph.Link(graph.Start, parallel);
        var abort = (CommonNodeViewModel)graph.Add(WaitWindow);
        abort.Text = "abort";
        abort.Number = 5000;
        var sibling = (CommonNodeViewModel)graph.Add(WaitWindow);
        sibling.Text = "sibling";
        sibling.Number = 5000;
        graph.Link(parallel, abort, MultiThreadNodeViewModel.ThreadOutputPinName(1));
        graph.Link(parallel, sibling, MultiThreadNodeViewModel.ThreadOutputPinName(2));
        var key = (KeyboardNodeViewModel)graph.Add(Keyboard);
        key.Key = "E";
        key.OperationMode = PressReleaseMode.Click;
        graph.Link(sibling, key);
        var failed = (StartProgramNodeViewModel)graph.Add(StartProgram);
        failed.ProgramPath = Existing;
        graph.Link(parallel, failed, MultiThreadNodeViewModel.FailedPinName);
        var plan = graph.Reload();
        var executor = inputs.Runtime();
        if (cause != "local")
            Assert.ThrowsExactly<OperationCanceledException>(() => executor.Execute(plan, ".", stop.Token));
        else
            Assert.IsTrue(executor.Execute(plan, ".", stop.Token).Success);
        Assert.AreEqual(1, aborted);
        Assert.AreEqual(cause == "external", stop.IsCancellationRequested);
        Assert.AreEqual(cause == "guard", guard.Token.IsCancellationRequested);
        Assert.AreEqual(cause == "local" ? 1 : 0, inputs.Calls.Count);
        Assert.AreEqual(0, inputs.Clicks);
    }

    [TestMethod]
    public async Task OnlyLaunchingAndNotConfirmingOwnsTheDeviceGate()
    {
        using var launching = new ManualResetEventSlim();
        using var dispatched = new ManualResetEventSlim();
        using var waiting = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        using var watchdog = new CancellationTokenSource(6000);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(watchdog.Token);
        var child = new Handle(() =>
        {
            waiting.Set();
            finish.Wait(watchdog.Token);
            return null;
        });
        var process = new ProcessAdapter(_ =>
        {
            launching.Set();
            dispatched.Wait(watchdog.Token);
            return child;
        });
        var inputs = new Inputs();
        var journal = new ExecutionJournal();
        var executor = inputs.Runtime(process, journal);
        var a = Launch(60, 0).Reload();
        var graph = new BlueprintGraph();
        var key = (KeyboardNodeViewModel)graph.Add(Keyboard);
        key.Key = "E";
        key.OperationMode = PressReleaseMode.Click;
        graph.Link(graph.Start, key);
        var b = graph.Reload();
        var start = Task.Factory.StartNew(() => executor.Execute(a, ".", watchdog.Token), TaskCreationOptions.LongRunning);
        try
        {
            Assert.IsTrue(launching.Wait(2500));
            var queued = Task.Factory.StartNew(() => executor.Execute(b, ".", cancel.Token), TaskCreationOptions.LongRunning);
            Assert.IsTrue(SpinWait.SpinUntil(() => journal.Snapshot().Any(s =>
                s.NodeId == key.Id && s.State == StepState.Running && s.Message.Contains("排队")), 2500));
            cancel.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await queued.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.AreEqual(0, inputs.Clicks);
            dispatched.Set();
            Assert.IsTrue(waiting.Wait(2500));
            var r = executor.Execute(b, ".", watchdog.Token);
            Assert.IsTrue(r.Success, r.Message);
            Assert.AreEqual(1, inputs.Clicks);
            Assert.IsFalse(start.IsCompleted);
        }
        finally { dispatched.Set(); finish.Set(); }
        Assert.IsTrue((await start.WaitAsync(TimeSpan.FromSeconds(2))).Success);
        Assert.AreEqual(1, child.Closes);
    }

    [TestMethod]
    [DataRow(16, false)]
    [DataRow(16, true)]
    [DataRow(31, false)]
    [DataRow(31, true)]
    public void WaitsRespectTheWholeIntervalEvenAcrossATimerTick(int delay, bool repeat)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 4; i++)
        {
            long start = Stopwatch.GetTimestamp();
            if (repeat) TriggerRepeatRunner.Wait(delay, stop.Token);
            else CancellationWait.WaitOrThrow(delay, stop.Token);
            Assert.IsTrue(Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(delay));
        }
        stop.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => TriggerRepeatRunner.Wait(1, stop.Token));
        Assert.ThrowsExactly<OperationCanceledException>(() => CancellationWait.WaitOrThrow(0, stop.Token));
    }

    [TestMethod]
    [DataRow(80, true, false)]
    [DataRow(80, false, false)]
    [DataRow(0, false, true)]
    [DataRow(2000, false, true)]
    public void WindowPollingNeitherAcceptsALateHitNorStartsAnotherProbeAfterExpiry(int timeout, bool slow, bool success)
    {
        int calls = 0;
        using var stop = new CancellationTokenSource(4000);
        var result = Win32WindowAdapter.PollWindow("fixture.exe.exe", timeout, 150, stop.Token, name =>
        {
            Assert.AreEqual("fixture.exe", name, "Only the actual executable suffix should be removed.");
            calls++;
            if (slow) CancellationWait.WaitOrThrow(145, stop.Token);
            return new(slow || calls == 2, name, "probe");
        });
        Assert.AreEqual(success, result.Success);
        Assert.AreEqual(success ? 2 : 1, calls);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2000)]
    public void CancellationTakesPrecedenceOverAWindowHit(int timeout)
    {
        using var stop = new CancellationTokenSource();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            Win32WindowAdapter.PollWindow("fixture", timeout, 50, stop.Token, name =>
            {
                stop.Cancel();
                return new(true, name, "hit after cancellation");
            }));
    }

    [TestMethod]
    [DataRow(WaitWindow, 35, false)]
    [DataRow(WaitWindow, 1000, true)]
    [DataRow(WaitWindow, 0, true)]
    [DataRow(WaitImage, 35, false)]
    [DataRow(WaitImage, 1000, true)]
    [DataRow(WaitImage, 0, true)]
    [DataRow(WaitImageDisappear, 35, false)]
    [DataRow(WaitImageDisappear, 1000, true)]
    [DataRow(WaitImageDisappear, 0, true)]
    public void ExternalResultsMustArriveBeforeDeadline(NodeKind kind, int timeout, bool timely)
    {
        var inputs = new Inputs { WindowLag = 100, MissingImage = kind == WaitImageDisappear };
        var graph = new BlueprintGraph();
        var node = (CommonNodeViewModel)graph.Add(kind);
        node.Number = timeout;
        node.Number2 = 50;
        node.Text = kind == WaitWindow ? "fixture" : Existing;
        if (kind is WaitImage or WaitImageDisappear)
        {
            node.Text2 = "ManualImage";
            node.Text3 = Existing;
            node.Number3 = 70;
        }
        var branch = graph.Add(If);
        graph.Link(graph.Start, node);
        graph.Link(node, branch);
        graph.Link(node, branch, "result", "condition");
        var key = (KeyboardNodeViewModel)graph.Add(Keyboard);
        key.Key = "K";
        key.OperationMode = PressReleaseMode.Click;
        graph.Link(branch, key, "exec_true");
        var result = inputs.Runtime().Execute(graph.Reload(), ".");
        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual(timely ? 1 : 0, inputs.Clicks);
    }

    [TestMethod]
    [DataRow(80, "timeout")]
    [DataRow(0, "hit")]
    public void TimeoutEndsWaitBeforeAnExtraConditionDraw(int timeout, string expected)
    {
        var g = new BlueprintGraph();
        var wait = g.Flow(WaitUntil, ("timeout_ms", timeout.ToString()), ("interval_ms", "140"));
        var draw = g.Number(StreamInteger, 1, 10, 42);
        var compare = g.Number(IntegerGreaterEqual, 0, 5);
        g.Link(g.Start, wait);
        g.Link(draw, compare, "value", "a");
        g.Link(compare, wait, "value", "condition");
        g.Print(wait, "hit");
        g.Print(wait, "timeout", "exec_timeout");
        var steps = g.Run(expected);
        StringAssert.Contains(steps[1].Message, timeout == 0 ? "检查 2 次" : "检查 1 次");
    }
}
