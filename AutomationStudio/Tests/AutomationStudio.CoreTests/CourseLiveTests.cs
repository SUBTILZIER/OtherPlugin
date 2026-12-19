using System.Drawing;
using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class CourseLiveTests
{
    // Exercise the actual opt-in graphs. Every environment-facing adapter is a
    // test double; in particular, a screenshot is just a name in memory.
    private sealed class Device(params string[] replies) : IMouseAdapter, IKeyboardAdapter, IProcessAdapter,
        IWindowAdapter, IPythonScriptAdapter, IScreenshotAdapter
    {
        public readonly List<string> Calls = [];
        public bool Started = true, WindowReady = true, CanSave = true;
        public readonly HashSet<string> MissingWindows = [];
        public readonly List<string> Shots = [];
        public readonly ExecutionJournal Journal = new();
        public readonly Queue<string> Replies = new(replies);

        public void MoveTo(Point p) => Calls.Add($"move:{p.X},{p.Y}");
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => Calls.Add($"{button}:{mode}");
        public void ExecuteKey(string key, PressReleaseMode mode) => Calls.Add($"{key}:{mode}");
        public ProcessStartResult StartProgram(string path, int timeoutMs, ProgramStartFailureAction failure,
            int retries, CancellationToken token)
        {
            Calls.Add("launch:" + path);
            // Not the name from the path: the next node must read this output.
            return new(Started, Started ? "fixture-process" : "", Started ? "started" : "launch failed");
        }

        public WindowSelectionResult WaitWindowByProcessName(string name, int timeout, int interval, CancellationToken ct)
        {
            Calls.Add($"wait:{name}:{timeout}:{interval}");
            bool ready = WindowReady && !MissingWindows.Contains(name);
            return new(ready, name, ready ? "ready" : "timeout");
        }

        public WindowSelectionResult WindowExists(string name)
        {
            Calls.Add("exists:" + name);
            return new(WindowReady, name, "exists");
        }

        public PythonScriptResult RunJsonScript(string path, object payload, TimeSpan timeout, CancellationToken ct)
        {
            var p = JsonSerializer.SerializeToElement(payload);
            Assert.AreEqual("RealtimeScreenshot", p.GetProperty("source_mode").GetString());
            Assert.AreEqual("", p.GetProperty("source_image_path").GetString());
            Assert.IsTrue(File.Exists(p.GetProperty("template_path").GetString()));
            int threshold = p.GetProperty("threshold_percent").GetInt32();
            Calls.Add(p.TryGetProperty("max_matches", out var max) ? $"find:{threshold}:{max.GetInt32()}" : $"poll:{threshold}");
            return Replies.Dequeue() switch
            {
                "miss" => new(true, 0, """{"found":false}""", "", ""),
                "hit" => new(true, 0, """{"found":true,"centerX":381,"centerY":142}""", "", ""),
                "multi" => new(true, 0, """{"found":true,"matches":[{"centerX":410,"centerY":58},{"centerX":91,"centerY":65},{"centerX":390,"centerY":604}]}""", "", ""),
                "timeout" => new(false, -1, "", "", "timeout") { TimedOut = true },
                "error" => new(false, -1, "", "", "worker failed"),
                _ => throw new InvalidOperationException()
            };
        }

        public ScreenshotResult SaveScreenshot(string path, int x, int y, int width, int height)
        {
            Shots.Add(path);
            Calls.Add("save");
            return new(CanSave, CanSave ? path : "", CanSave ? "saved" : "save failed");
        }

        public Point GetPosition() => throw new NotSupportedException();
        public void ExecuteScroll(ScrollWheelAction a, int speed, int interval, int duration, CancellationToken ct) => throw new NotSupportedException();
        public void ReleaseAllKeys() => throw new NotSupportedException();
        public WindowSelectionResult SelectWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => throw new NotSupportedException();
    }

    private static string Run(int unit, Device d, string calls, string delays = "",
        bool success = true, int? count = null, string? threshold = null)
    {
        Assert.IsTrue(ApplicationPaths.IsReleaseTestMode);
        var lesson = Course.Units.Single(l => l.Unit == unit);
        Assert.IsTrue(lesson.HasLiveCopy);
        var asset = CourseExamples.Build(lesson.Number, live: true);
        Assert.IsFalse(asset.IsScriptEnabled || asset.RunSettings.StartHotkey.IsConfigured || asset.RunSettings.StopHotkey.IsConfigured);
        var graph = asset.EventGraphs.Single().Graph;
        if (count.HasValue)
            graph.Nodes.Single(n => n.NodeTypeKey == "integer_constant").NumericInputs!["literal"] = count.Value;
        if (threshold != null)
        {
            var variables = graph.Variables!;
            int i = variables.FindIndex(v => v.Name == "阈值");
            variables[i] = variables[i] with { Literal = threshold };
        }
        if (unit == 25)
            Assert.AreEqual(5000d, graph.Nodes.Single(n => n.NodeTypeKey == "wait_image_disappear").Number);
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([asset]), asset.Id);
        Assert.IsTrue(prepared.Success, string.Join("; ", prepared.Issues.Select(i => i.Message)));
        var engine = new GraphRuntimeExecutor(new RuntimeAdapters(d, d, d, d, d, d), NodeRegistry.CreateDefault())
            { Journal = d.Journal };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var capture = Logger.BeginCapture();
        var result = engine.Execute(prepared.MainPlan!, ApplicationPaths.ReleaseTestRoot!, prepared.AssetLibrary!,
            stop.Token, new(new()));
        Assert.AreEqual(success, result.Success, result.Message);
        if (!success) StringAssert.Contains(result.Message, "worker failed");
        Assert.AreEqual(calls, string.Join('|', d.Calls), lesson.Title);
        Assert.IsEmpty(d.Replies, lesson.Title);
        var delayIds = graph.Nodes.Where(n => n.NodeTypeKey == "delay").Select(n => n.Id).ToHashSet();
        Assert.AreEqual(delays, string.Join('|', d.Journal.Snapshot().Where(s => delayIds.Contains(s.NodeId))
            .Select(s => s.Values!.Outputs["duration_ms"])), lesson.Title);
        if (unit == 32)
        {
            // Function and caller can share a node ID. Count the wait only in its own graph.
            var inspection = asset.Functions.Single();
            var wait = inspection.Graph.Nodes.Single(n => n.NodeTypeKey == "wait_window");
            Assert.AreEqual(3, d.Journal.Snapshot().Count(s => s.GraphId == inspection.Id && s.NodeId == wait.Id));
        }
        if (unit is 19 or 26)
        {
            // Check alternation by execution order, not the OS scheduler's wall time.
            var ids = graph.Nodes.Where(n => NodeDescriptorCatalog.FromTypeKey(n.NodeTypeKey) is
                NodeKind.Keyboard or NodeKind.FindImage or NodeKind.Delay).Select(n => n.Id).ToHashSet();
            var timeline = d.Journal.Snapshot().Where(s => ids.Contains(s.NodeId)).ToArray();
            Assert.AreEqual(d.Calls.Count * 2 - 1, timeline.Length);
            for (int i = 0; i < timeline.Length; i++)
                Assert.AreEqual(i % 2 != 0, delayIds.Contains(timeline[i].NodeId));
        }
        return string.Join('|', capture.Entries.Where(e => e.Level == LogLevel.Info).Select(e => e.Message));
    }

    [STATestMethod]
    public void OneCountControlsKeyboardClicksAndGaps()
    {
        Assert.AreEqual("", Run(19, new(), "E:Click|E:Click|E:Click", "250|250"));
        Assert.AreEqual("", Run(19, new(), "E:Click|E:Click", "250", count: 2));
        Assert.AreEqual("", Run(19, new(), "E:Click", count: 1));
    }

    [STATestMethod]
    public void PointAndArrayDriveOrderedLeftClicks()
    {
        Assert.AreEqual("", Run(20, new(), "move:320,240|Left:Click|move:320,240|Left:Click", "100|100"));
        Assert.AreEqual("", Run(21, new(), "move:120,80|Left:Click|move:240,80|Left:Click|move:240,160|Left:Click", "100|100|100"));
    }

    [STATestMethod]
    public void LaunchOnlyWaitsForSuccessfullyStartedProcess()
    {
        var launch = "launch:" + Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var wait = launch + "|wait:fixture-process:5000:200";
        Assert.AreEqual("启动失败", Run(22, new() { Started = false }, launch));
        Assert.AreEqual("窗口等待超时", Run(22, new() { WindowReady = false }, wait));
        Assert.AreEqual("窗口已就绪", Run(22, new(), wait));
    }

    [STATestMethod]
    public void ExistenceCheckIsNotAnActivation()
    {
        Assert.AreEqual("跳过：窗口不存在", Run(23, new() { WindowReady = false }, "exists:notepad"));
        Assert.AreEqual("执行任务", Run(23, new(), "exists:notepad"));
    }

    [STATestMethod]
    public void OnlyACurrentHitCanClick()
    {
        Assert.AreEqual("", Run(24, new("hit"), "find:95:1|move:381,142|Left:Click"));
        Assert.AreEqual("未命中，不点击", Run(24, new("miss"), "find:95:1"));
        Assert.AreEqual("", Run(24, new("error"), "find:95:1", success: false));
    }

    [STATestMethod]
    public void DisappearanceIsNotAWorkerTimeout()
    {
        Assert.AreEqual("加载完成", Run(25, new("hit", "miss"), "poll:80|poll:80"));
        Assert.AreEqual("等待超时", Run(25, new("timeout"), "poll:80"));
        Assert.AreEqual("", Run(25, new("error"), "poll:80", success: false));
    }

    [STATestMethod]
    public void RetryStopsOnTheFirstHitAndDoesNotWaitAfterTheLastMiss()
    {
        const string find = "find:95:1";
        Assert.AreEqual("", Run(26, new("error"), find, success: false));
        Assert.AreEqual("第 1 次命中", Run(26, new("hit"), find));
        Assert.AreEqual("重试|第 2 次命中", Run(26, new("miss", "hit"), $"{find}|{find}", "200"));
        Assert.AreEqual("重试|重试|第 3 次命中", Run(26, new("miss", "miss", "hit"), $"{find}|{find}|{find}", "200|200"));
        Assert.AreEqual("重试|未命中", Run(26, new("miss", "miss"), $"{find}|{find}", "200", count: 2));
        Assert.AreEqual("重试|重试|未命中", Run(26, new("miss", "miss", "miss"), $"{find}|{find}|{find}", "200|200"));
    }

    [STATestMethod]
    public void MultiHitClicksEachDetectedPointOnlyOnce()
    {
        Assert.AreEqual("", Run(27, new("error"), "find:95:3", success: false));
        Assert.AreEqual("处理 0 个", Run(27, new("miss"), "find:95:3"));
        Assert.AreEqual("处理 1 个", Run(27, new("hit"), "find:95:3|move:381,142|Left:Click"));
        Assert.AreEqual("处理 3 个", Run(27, new("multi"),
            "find:95:3|move:410,58|Left:Click|move:91,65|Left:Click|move:390,604|Left:Click"));
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ScreenshotsAreNamedWithTimeAndLoopIndex(bool canSave)
    {
        var device = new Device { CanSave = canSave };
        Assert.AreEqual("", Run(28, device, "save|save", "250|250"));
        Assert.AreEqual(canSave ? 0 : 2, device.Journal.Snapshot().Count(s => s.State == StepState.Warning));
        for (int i = 0; i < 2; i++)
            StringAssert.Matches(device.Shots[i], new($@"^巡检_\d{{8}}_\d{{6}}_{i:D2}\.png$"));
    }

    [STATestMethod]
    public void InspectionChecksEachWindowViaTheFunctionAndOnlyCountsMissingWindows()
    {
        const string calls = "wait:notepad:500:200|wait:explorer:500:200|wait:msedge:500:200";
        var mixed = new Device { MissingWindows = { "notepad", "msedge" } };
        Assert.AreEqual("未就绪：notepad|已就绪：explorer|未就绪：msedge|巡检 3 项，超限 2 项",
            Run(32, mixed, calls));
        Assert.AreEqual("已就绪：notepad|已就绪：explorer|已就绪：msedge|巡检 3 项，超限 0 项",
            Run(32, new(), calls));
    }

    [STATestMethod]
    [DataRow("0", 1)]
    [DataRow("400", 400)]
    [DataRow("20000", 10000)]
    public void InspectionClampsTheConfiguredTimeoutInEveryCall(string threshold, int timeout)
    {
        var calls = $"wait:notepad:{timeout}:200|wait:explorer:{timeout}:200|wait:msedge:{timeout}:200";
        Assert.AreEqual("未就绪：notepad|未就绪：explorer|未就绪：msedge|巡检 3 项，超限 3 项",
            Run(32, new() { WindowReady = false }, calls, threshold: threshold));
    }
}
