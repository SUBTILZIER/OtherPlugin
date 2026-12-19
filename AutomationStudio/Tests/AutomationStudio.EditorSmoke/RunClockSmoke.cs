using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private sealed class ClockDevice : IKeyboardAdapter, IExecutionScopedInputAdapter
    {
        internal readonly List<string> Events = [];
        public void ExecuteKey(string key, PressReleaseMode mode) => Events.Add($"{key}:{mode}");
        public void ReleaseExecution(Guid executionId) => Events.Add("cleanup");
        public void ReleaseAllExecutions() => throw new InvalidOperationException("Global reset");
        public void ReleaseAllKeys() => throw new InvalidOperationException("Global reset");
    }

    // Separate process only. Simulate a busy pool without altering the machine,
    // dispatching real inputs, or changing the thread limits in the MSTest host.
    private static void CheckRunClock()
    {
        static GraphRuntimeConnection Edge(string from, string to) =>
            new(from, "exec_out", PinKind.Execution, to, "exec_in", PinKind.Execution);
        var device = new ClockDevice();
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, device, null!, null!, null!, null!),
            NodeRegistry.CreateDefault());
        var plan = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("start", "开始"),
            GraphRuntimeNode.ForKeyboard("press", "按住", PressReleaseMode.Press, "Ctrl", 1, 1),
            GraphRuntimeNode.ForDelay("wait", "延迟", 8000),
            GraphRuntimeNode.ForKeyboard("late", "过期操作", PressReleaseMode.Click, "E", 1, 1)
        ], [Edge("start", "press"), Edge("press", "wait"), Edge("wait", "late")]);
        var asset = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "clock", IsScriptEnabled = true };
        asset.RunSettings.LoopMode = ScriptLoopMode.Duration;
        asset.RunSettings.DurationSeconds = 1;
        var model = GraphWorkspaceReadModel.Create([asset]);
        var states = new List<string>();
        using var manager = new ScriptRunManager((_, _) => Task.FromResult<GraphWorkspaceReadModel?>(model),
            (_, _, ct) => Task.Run(() => runtime.Execute(plan, ".", ct)), states.Add);
        ThreadPool.GetMinThreads(out int min, out int minIo);
        ThreadPool.GetMaxThreads(out int max, out int maxIo);
        try
        {
            Require(ThreadPool.SetMinThreads(1, minIo) && ThreadPool.SetMaxThreads(1, maxIo),
                "This check needs a single-worker managed thread pool.");
            var run = manager.StartConfiguredAsync(asset);
            Require(run.Wait(TimeSpan.FromSeconds(5)), "The duration signal itself queued behind the sleeping script.");
            Require(device.Events.SequenceEqual(["Control:Press", "cleanup"]), string.Join(", ", device.Events));
            Require(states.Any(s => s.Contains("时长已到")), string.Join(", ", states));
        }
        finally
        {
            ThreadPool.SetMaxThreads(max, maxIo);
            ThreadPool.SetMinThreads(min, minIo);
            manager.StopAll(ScriptRunStopReason.Toolbar);
        }
        Console.WriteLine("PASS timed execution: the only worker was blocked, cleanup ran and no late click was sent");
    }
}
