using System.Collections.Concurrent;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using static AutomationStudioWpf.Graph.PressReleaseMode;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class InputFaultStatusTests
{
    [TestMethod]
    [DataRow("manual-toolbar", false)]
    [DataRow("manual-toolbar", true)]
    [DataRow("manual-escape", true)]
    [DataRow("hotkey", false)]
    [DataRow("hotkey", true)]
    [DataRow("toolbar", true)]
    [DataRow("time", false)]
    [DataRow("time", true)]
    [DataRow("finish", true)]
    [DataRow("click", true)]
    [DataRow("click", false)]
    [DataRow("runner", true)]
    [DataRow("runner", false)]
    public async Task CleanupFailureWinsOverCancelAndTimeout(string mode, bool reject)
    {
        var g = new BlueprintGraph();
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "Q";
        key.OperationMode = mode == "click" ? Click : Press;
        g.Link(g.Start, key);
        bool cancel = mode is not ("finish" or "click" or "time");
        if (cancel || mode == "time")
        {
            var pause = (DelayNodeViewModel)g.Add(Delay);
            pause.DelayMs = 15000;
            g.Link(key, pause);
        }

        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        asset.EventGraphs.Add(main);
        asset.IsScriptEnabled = true;
        asset.RunSettings.StartHotkey = new() { Key = "F8" };
        asset.RunSettings.StopHotkey = new() { Key = "F9" };
        if (mode == "time")
        {
            asset.RunSettings.LoopMode = ScriptLoopMode.Duration;
            asset.RunSettings.DurationSeconds = 1;
        }
        var model = GraphWorkspaceReadModel.Create([asset]);
        var plan = model.ConfiguredPlan(asset.Id);
        Assert.IsTrue(plan.Success);

        var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finishStop = new ManualResetEventSlim(!cancel);
        bool held = false;
        var keyboard = new Win32KeyboardAdapter((_, up) =>
        {
            if (up)
            {
                // Allow the stop caller to publish its intermediate status.
                if (!finishStop.Wait(3000)) throw new TimeoutException();
                if (reject) throw new InvalidOperationException("simulated UP failure");
            }
            held = !up;
            if (held) pressed.TrySetResult();
        }, () => { });
        var journal = new ExecutionJournal();
        var engine = new GraphRuntimeExecutor(new RuntimeAdapters(null!, keyboard, null!, null!, null!, null!),
            NodeRegistry.CreateDefault()) { Journal = journal };
        var status = new ConcurrentQueue<string>();
        // Neither the Python path nor presentation of a dialog is involved.
        var controller = new ExecutionController(null!, g.Canvas, engine, null!, status.Enqueue,
            (_, _) => Task.FromResult(false));
        using var capture = Logger.BeginCapture();
        using var manager = new ScriptRunManager((_, _) => Task.FromResult<GraphWorkspaceReadModel?>(model),
            controller.RunScriptAssetOnceAsync, status.Enqueue);
        using var runner = new CancellationTokenSource(6000);
        bool manual = mode.StartsWith("manual", StringComparison.Ordinal);
        async Task RunOnce()
        {
            try
            {
                var result = await Task.Run(() => engine.Execute(plan.MainPlan!, ".", plan.AssetLibrary!, runner.Token),
                    runner.Token);
                status.Enqueue(result.Message);
            }
            catch (OperationCanceledException) { status.Enqueue("已停止"); }
        }
        var task = manual ? controller.RunAsync(model, asset.Id) :
            mode == "runner" ? RunOnce() : manager.StartFromHotkeyAsync(asset);
        try
        {
            await pressed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            if (manual) controller.Cancel(mode == "manual-toolbar" ? ExecutionStopReason.Toolbar : ExecutionStopReason.EscapeDebug);
            if (mode == "runner") runner.Cancel();
            if (mode == "toolbar") manager.StopAll(ScriptRunStopReason.Toolbar);
            if (mode == "hotkey") Assert.IsTrue(manager.StopFromHotkey(asset));
        }
        finally { finishStop.Set(); }

        await task.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.AreEqual(reject, held);
        Assert.AreEqual(reject, status.Last().Contains("未能抬起", StringComparison.Ordinal), status.Last());
        Assert.AreEqual(reject ? 1 : 0, capture.Entries.Count(e => e.Message.Contains("未能抬起", StringComparison.Ordinal)));
        if (mode == "click")
            Assert.AreEqual(reject ? StepState.Failed : StepState.Completed, journal.Snapshot().Last().State);
        if (!reject && mode == "time") StringAssert.Contains(status.Last(), "时长已到");
    }
}
