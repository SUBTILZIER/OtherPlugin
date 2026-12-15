using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Nodes.Common;
using AutomationStudioWpf.Nodes.Plugins.ImageRecognition;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class VisionWorkspaceTests
{
    [STATestMethod]
    public void CrossMonitorCropPreservesPixelsAndRejectsGaps()
    {
        static ScreenPixelSampler Panel(int x, Color color)
        {
            using var b = new Bitmap(12, 10, PixelFormat.Format32bppRgb);
            using (var graphics = Graphics.FromImage(b)) graphics.Clear(color);
            return ScreenPixelSampler.FromBitmap(new Rectangle(x, -10, 12, 10), b);
        }
        var left = Panel(-12, Color.Blue);
        var right = Panel(0, Color.Green);
        Rectangle box = ScreenSelection.Inclusive(2, -3, -2, -8);
        Assert.AreEqual(new Rectangle(-2, -8, 5, 6), box);
        using var png = new MemoryStream(ScreenSelection.EncodeCrop([left, right], box));
        using var saved = new Bitmap(png);
        Assert.AreEqual(box.Size, saved.Size);
        Assert.AreEqual(Color.Blue.ToArgb(), saved.GetPixel(1, 0).ToArgb());
        Assert.AreEqual(Color.Green.ToArgb(), saved.GetPixel(2, 0).ToArgb());
        Assert.ThrowsExactly<InvalidDataException>(() => ScreenSelection.EncodeCrop([left], box));
    }

    [TestMethod]
    public void BindingNeverOverwritesAnUpstreamPin()
    {
        var click = new MouseClickNodeViewModel("click");
        var sample = new ScreenPickSample(-5, -36, 255, 0, 0);
        var selected = new ScreenSelection(sample, new Rectangle(-5, -36, 1, 1));
        Assert.AreEqual("HSV(0°, 100%, 100%)", sample.HsvText);
        NodePickBinding.Apply(click, PickPurpose.Position, selected);
        Assert.IsTrue(click.HasManualPosition);
        Assert.AreEqual(-5d, click.PositionX);
        click.FindPin("position")!.HasConnection = true;
        Assert.IsFalse(NodePickBinding.CanPick(click, PickPurpose.Position));
        Assert.ThrowsExactly<InvalidOperationException>(() => NodePickBinding.Apply(click, PickPurpose.Position, selected));
    }

    [TestMethod]
    public void AssetNamesAreContentAddressedAndCannotEscape()
    {
        var uri = ImageAssetStore.Identify([1, 2, 3, 4], ".PNG");
        Assert.IsTrue(ImageAssetStore.TryGetName(uri, out string name));
        Assert.AreEqual(68, name.Length);
        Assert.AreEqual(uri, ImageAssetStore.Identify([1, 2, 3, 4], ".png"));
        foreach (string bad in new[] { "asset://../target.png", "asset://C:/data.jpg",
            uri.Replace(".png", ".exe"), uri + "/bad", "asset://", uri.Replace(".png", ":abc") })
            Assert.IsFalse(ImageAssetStore.TryGetName(bad, out _), bad);
    }

    [TestMethod]
    public void ImageSettingsRoundTripAcrossEditorWorkspaceAndRuntime()
    {
        var find = new FindImageNodeViewModel("n")
        {
            RegionX = -1932, RegionY = -120, RegionWidth = 250, RegionHeight = 90, UseRegion = true,
            Algorithm = ImageMatchAlgorithm.Color, MultiScale = true, MaxMatches = 5, Breakpoint = true,
            Annotation = new("test", "查找"),
        };
        var copy = GraphModelCopyMapper.Copy(NodeSerializer.ToFileModel(find));
        var node = (FindImageNodeViewModel)NodeSerializer.FromFileModel(copy)!;
        var runtime = NodeSerializer.ToRuntimeNode(node);
        Assert.AreEqual(find.Annotation, node.Annotation);
        Assert.IsTrue(runtime.Breakpoint && runtime.FindImageMultiScale);
        Assert.AreEqual(-1932d, runtime.FindImageRegionX);
        Assert.AreEqual(5, runtime.FindImageMaxMatches);
        Assert.AreEqual(ImageMatchAlgorithm.Color, runtime.FindImageAlgorithm);
        Assert.AreEqual(PinKind.Float, node.FindPin("score")!.Kind);
        Assert.AreEqual(PinKind.Array, node.FindPin("matches")!.Kind);
        Assert.AreEqual(1, new FindImageNodeViewModel("old").MaxMatches);
    }

    [TestMethod]
    public void MissCannotReuseAPreviousHit()
    {
        var host = new StubDevice();
        var node = NodeSerializer.ToRuntimeNode(new FindImageNodeViewModel("test") { ImagePath = typeof(VisionWorkspaceTests).Assembly.Location });
        using var context = new RuntimeContext();
        var request = new NodeExecutionRequest(new([node], []), node, context, ".", host.Adapters, default);
        var find = new FindImageNodeExecutor();
        host.Response = """{"found":true,"score":0.987,"matches":[{"centerX":-1700,"centerY":-65,"width":90,"height":50},{"centerX":11,"centerY":22}]}""";
        Assert.IsTrue(find.Execute(request).ContinueExecution);
        Assert.IsTrue(context.TryGet<Point>("test", "center", out var center));
        Assert.AreEqual(new Point(-1700, -65), center);
        Assert.IsTrue(context.TryGet<Point[]>("test", "matches", out var centers));
        Assert.AreEqual(2, centers.Length);
        host.Response = """{"found":false,"score":0.33,"matches":[]}""";
        find.Execute(request);
        Assert.IsFalse(context.TryGetRaw("test", "center", out _));
        Assert.IsTrue(context.TryGet("test", "result", out bool hit) && !hit);
        Assert.ThrowsExactly<JsonException>(() => ImageRecognitionReport.Parse("""{"found":true,"matches":[]}"""));
    }

    [TestMethod]
    public void InvalidSearchAreaNeverSatisfiesWaitForDisappearance()
    {
        var host = new StubDevice { Response = """{"found":false,"reason":"template_larger_than_region"}""" };
        var node = GraphRuntimeNode.ForCommon("wait", "等待", NodeKind.WaitImageDisappear,
            typeof(VisionWorkspaceTests).Assembly.Location, "RealtimeScreenshot", "", 1600, 50, 90, 0, false);
        using var context = new RuntimeContext();
        var request = new NodeExecutionRequest(new([node], []), node, context, ".", host.Adapters, default);
        var result = new CommonNodeExecutor(NodeKind.WaitImageDisappear).Execute(request);
        Assert.IsFalse(result.ContinueExecution);
        Assert.IsTrue(host.Timeout is { TotalMilliseconds: > 0 and <= 1600 });
        Assert.IsTrue(context.TryGet("wait", "result", out bool ok) && !ok);
    }

    [TestMethod]
    public void GuardedActionUsesOnlyTheFirstRealHitAndNeverClicksOnAMiss()
    {
        var g = new GraphEditorService();
        var f = new NodeFactory();
        var start = f.CreateStartNode();
        g.AddNode(start);
        var find = f.CreateFindImageNode();
        find.ImagePath = typeof(VisionWorkspaceTests).Assembly.Location;
        g.AddNode(find);
        g.CreateConnection(start.FindPin("exec_out")!, find.FindPin("exec_in")!);
        ImageActionBuilder.Attach(g, f, find);
        ImageActionBuilder.Attach(g, f, find);
        Assert.AreEqual(5, g.Connections.Count);
        var host = new StubDevice { Response = """{"found":false,"score":0.4}""" };
        var runtime = new GraphRuntimeExecutor(host.Adapters, NodeRegistry.CreateDefault());
        var plan = g.BuildExecutionPlan();
        Assert.IsTrue(runtime.Execute(plan, ".").Success);
        Assert.AreEqual(0, host.Moves.Count);
        Assert.AreEqual(0, host.ClickCount);
        host.Response = """{"found":true,"score":1.0,"centerX":-202,"centerY":142}""";
        Assert.IsTrue(runtime.Execute(plan, ".").Success);
        Assert.AreEqual(new Point(-202, 142), host.Moves.Single());
        Assert.AreEqual(1, host.ClickCount);
        find.Disabled = true;
        Assert.IsTrue(runtime.Execute(g.BuildExecutionPlan(), ".").Success);
        Assert.AreEqual(1, host.ClickCount);
    }

    [TestMethod]
    public void ManualSourceCannotGenerateAutomaticScreenActions()
    {
        var node = new FindImageNodeViewModel("find") { SourceMode = ImageSearchSourceMode.ManualImage };
        Assert.IsFalse(ImageActionBuilder.CanAttach(node));
        Assert.IsFalse(NodePickBinding.CanPick(node, PickPurpose.Region));
    }

    // No call in this fixture touches OS input, real windows or Python.
    private sealed class StubDevice : IMouseAdapter, IKeyboardAdapter, IWindowAdapter, IProcessAdapter,
        IPythonScriptAdapter, IScreenshotAdapter
    {
        public RuntimeAdapters Adapters => new(this, this, this, this, this, this);
        public string Response { get; set; } = "";
        public List<Point> Moves { get; } = [];
        public int ClickCount { get; private set; }
        public TimeSpan Timeout { get; private set; }
        public void MoveTo(Point point) => Moves.Add(point);
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => ClickCount++;
        public Point GetPosition() => Point.Empty;
        public void ExecuteScroll(ScrollWheelAction action, int speed, int intervalMs, int durationMs, CancellationToken ct) => throw new NotSupportedException();
        public void ExecuteKey(string key, PressReleaseMode mode) => throw new NotSupportedException();
        public void ReleaseAllKeys() { }
        public WindowSelectionResult SelectWindowByProcessName(string processName) => throw new NotSupportedException();
        public WindowSelectionResult WaitWindowByProcessName(string processName, int timeoutMs, int intervalMs, CancellationToken ct) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string processName) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string processName) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => [];
        public ProcessStartResult StartProgram(string programPath, int waitTimeoutMs, ProgramStartFailureAction failureAction, int retryCount, CancellationToken ct) => throw new NotSupportedException();
        public ScreenshotResult SaveScreenshot(string path, int x, int y, int width, int height) => throw new NotSupportedException();
        public PythonScriptResult RunJsonScript(string scriptPath, object payload, TimeSpan timeout, CancellationToken ct)
        {
            Timeout = timeout;
            return new(true, 0, Response, "", "");
        }
    }
}
