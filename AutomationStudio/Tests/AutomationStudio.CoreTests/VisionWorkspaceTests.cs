using System.Drawing;
using System.Drawing.Imaging;
using Help = AutomationStudioWpf.Help;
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
            RegionX = -1932,
            RegionY = -120,
            RegionWidth = 250,
            RegionHeight = 90,
            UseRegion = true,
            Algorithm = ImageMatchAlgorithm.Color,
            MultiScale = true,
            MaxMatches = 5,
            Breakpoint = true,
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

    [TestMethod]
    public void NumericWaitInputsRespectOldDefaultsAndDisconnectRestoresLiteral()
    {
        Assert.AreEqual(0, WaitInputs.TimeoutOrDefault(0));
        Assert.AreEqual(200, WaitInputs.IntervalOrDefault(NodeKind.WaitImage, 0));
        Assert.AreEqual(50, WaitInputs.IntervalOrDefault(NodeKind.WaitWindow, 0));
        Assert.AreEqual(80, WaitInputs.ThresholdOrDefault(0));
        var old = (CommonNodeViewModel)NodeSerializer.FromFileModel(
            new() { NodeTypeKey = "wait_image", Id = "old", Number = 0, Number2 = 0, Number3 = 0 })!;
        Assert.AreEqual(0, old.TimeoutMs);
        Assert.AreEqual(200, old.IntervalMs);
        var wait = (CommonNodeViewModel)new NodeFactory().CreateNode(NodeKind.WaitImage, 100, 20);
        Assert.AreEqual(5000d, wait.Number);
        var provider = new WaitInspectorProvider();
        var inspector = new InspectorViewModel();
        provider.Load(old, inspector);
        provider.Apply(old, inspector);
        Assert.AreEqual(0d, old.Number2);
        Assert.AreEqual(0d, old.Number3);
        wait.FindPin(WaitInputs.Timeout)!.HasConnection = true;
        provider.Load(wait, inspector);
        var field = inspector.Find(WaitInputs.Timeout)!;
        Assert.IsFalse(field.IsEnabled);
        field.Value = "1500";
        provider.Apply(wait, inspector);
        Assert.AreEqual(5000d, wait.Number);
        wait.FindPin(WaitInputs.Timeout)!.HasConnection = false;
        provider.Load(wait, inspector);
        Assert.AreEqual("5000", inspector.Find(WaitInputs.Timeout)!.Value);
    }

    [TestMethod]
    [DataRow(NodeKind.FindImage)]
    [DataRow(NodeKind.WaitImage)]
    public void ConnectedThresholdUsesTheRoundedPercentageAndMissingValuesNeverFallBack(NodeKind kind)
    {
        var host = new StubDevice { Response = """{"found":true,"score":1,"matches":[{"centerX":7,"centerY":9}]}""" };
        string path = typeof(VisionWorkspaceTests).Assembly.Location;
        var node = kind == NodeKind.FindImage
            ? NodeSerializer.ToRuntimeNode(new FindImageNodeViewModel("image")
            { ImagePath = path, SourceMode = ImageSearchSourceMode.ManualImage, SourceImagePath = path })
            : GraphRuntimeNode.ForCommon("image", "等待", kind, path, "ManualImage", path, 5000, 200, 70, 0, false);
        using var context = new RuntimeContext();
        var plan = new GraphExecutionPlan([node],
            [new("v", "value", PinKind.Float, node.Id, WaitInputs.Threshold, PinKind.Float)]);
        var request = new NodeExecutionRequest(plan, node, context, ".", host.Adapters, default);
        INodeExecutor executor = kind == NodeKind.FindImage ? new FindImageNodeExecutor() : new CommonNodeExecutor(kind);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => executor.Execute(request));
        context.Set("v", "value", 100.2d);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => executor.Execute(request));
        Assert.AreEqual(0, host.Threshold);
        context.Set("v", "value", 91.5d);
        Assert.IsTrue(executor.Execute(request).ContinueExecution);
        Assert.AreEqual(92, host.Threshold);
        if (kind == NodeKind.WaitImage)
            Assert.IsTrue(context.TryGet<double>("image", WaitInputs.Elapsed, out double elapsed) && elapsed >= 0);
    }

    [TestMethod]
    [DataRow(NodeKind.FindImage)]
    [DataRow(NodeKind.WaitImage)]
    [DataRow(NodeKind.WaitImageDisappear)]
    public void ALinkedRegionNeverFallsBackToTheFullDesktop(NodeKind kind)
    {
        var host = new StubDevice
        {
            Response = kind == NodeKind.WaitImageDisappear ? """{"found":false,"score":0,"matches":[]}"""
                : """{"found":true,"score":1,"matches":[{"centerX":7,"centerY":9}]}"""
        };
        string path = typeof(VisionWorkspaceTests).Assembly.Location;
        var node = kind == NodeKind.FindImage
            ? NodeSerializer.ToRuntimeNode(new FindImageNodeViewModel("image")
            { ImagePath = path, SourceMode = ImageSearchSourceMode.ManualImage, SourceImagePath = path })
            : GraphRuntimeNode.ForCommon("image","等待",kind,path,"ManualImage",path,1000,30,70,0,false);
        using var context = new RuntimeContext();
        var plan = new GraphExecutionPlan([node],[new("rect","value",PinKind.Rect,node.Id,WaitInputs.Region,PinKind.Rect)]);
        var request = new NodeExecutionRequest(plan,node,context,".",host.Adapters,default);
        INodeExecutor executor = kind == NodeKind.FindImage ? new FindImageNodeExecutor() : new CommonNodeExecutor(kind);
        Assert.ThrowsExactly<PureNodeEvaluationException>(()=>executor.Execute(request));
        context.Set("rect","value",new System.Drawing.Rectangle(2,4,0,3));
        Assert.ThrowsExactly<PureNodeEvaluationException>(()=>executor.Execute(request));
        Assert.AreEqual(0,host.Threshold);
        var region = new System.Drawing.Rectangle(-80,9,320,140);
        context.Set("rect","value",region);
        Assert.IsTrue(executor.Execute(request).ContinueExecution);
        Assert.AreEqual(region,host.Region);
    }

    [TestMethod]
    public void RegionRoundTripsCanBePreviewedAndDoesNotReplaceLocalDefaults()
    {
        var g = new BlueprintGraph();
        var create = g.Tool(NodeKind.MakeRect,"20","-18","80","90");
        var find = (FindImageNodeViewModel)g.Add(NodeKind.FindImage);
        find.RegionX = 42;
        find.RegionWidth = find.RegionHeight = 10;
        find.UseRegion = true;
        g.Link(create,find,"value",WaitInputs.Region);
        Assert.IsFalse(NodePickBinding.CanPick(find,PickPurpose.Region));
        var preview = GraphRuntimeExecutor.PreviewImageInputs(g.Reload(),find.Id,default);
        Assert.IsTrue(preview.UseFindImageRegion);
        Assert.AreEqual(-18d,preview.FindImageRegionY);
        Assert.AreEqual(80d,preview.FindImageRegionWidth);
        Assert.AreEqual(42d,find.RegionX);
        g.Canvas.ClearConnectionsForPin(find.FindPin(WaitInputs.Region)!);
        g.Canvas.UpdatePinConnectionStates();
        Assert.IsTrue(NodePickBinding.CanPick(find,PickPurpose.Region));
        Assert.AreEqual(42d,GraphRuntimeExecutor.PreviewImageInputs(g.Reload(),find.Id,default).FindImageRegionX);
    }

    [TestMethod]
    public void WindowWaitResolvesTimingBeforeCallingAdapterAndValidatesFloor()
    {
        var host = new StubDevice();
        var node = GraphRuntimeNode.ForCommon("wait", "等待", NodeKind.WaitWindow, "fixture", "", "", 0, 0, 0, 0, false);
        var plan = new GraphExecutionPlan([node], [
            new("t", "value", PinKind.Integer, node.Id, WaitInputs.Timeout, PinKind.Integer),
            new("i", "value", PinKind.Integer, node.Id, WaitInputs.Interval, PinKind.Integer)
        ]);
        using var context = new RuntimeContext();
        var request = new NodeExecutionRequest(plan, node, context, ".", host.Adapters, default);
        var executor = new CommonNodeExecutor(NodeKind.WaitWindow);
        context.Set("t", "value", 410);
        context.Set("i", "value", 30);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => executor.Execute(request));
        Assert.IsNull(host.Poll);
        context.Set("i", "value", 95);
        Assert.IsTrue(executor.Execute(request).ContinueExecution);
        Assert.AreEqual((410, 95), host.Poll);
        Assert.IsTrue(context.TryGet<double>("wait", WaitInputs.Elapsed, out double elapsed) && elapsed >= 0);
    }


    [TestMethod]
    [DataRow(NodeKind.FindImage, NodeKind.MouseClick)]
    [DataRow(NodeKind.FindImage, NodeKind.MouseMove)]
    [DataRow(NodeKind.WaitImage, NodeKind.MouseClick)]
    [DataRow(NodeKind.WaitImage, NodeKind.MouseMove)]
    public void ImageCenterIsNotAnIssueUntilTheSourceUsesLocalCoordinates(NodeKind imageKind, NodeKind actionKind)
    {
        var editor = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode();
        var image = factory.CreateNode(imageKind, 200, 0);
        var log = factory.CreateNode(NodeKind.PrintLog, 500, 0);
        var action = factory.CreateNode(actionKind, 800, 0);
        string path = typeof(VisionWorkspaceTests).Assembly.Location;
        if (image is FindImageNodeViewModel find) find.ImagePath = path;
        else ((CommonNodeViewModel)image).Text = path;
        foreach (var n in new[] { start, image, log, action }) editor.AddNode(n);
        void Wire(NodeBaseViewModel from, string output, NodeBaseViewModel to, string input) =>
            editor.CreateConnection(from.OutputPins.Single(p => p.Name == output), to.InputPins.Single(p => p.Name == input));
        Wire(start, "exec_out", image, "exec_in");
        Wire(image, "exec_out", log, "exec_in");
        Wire(log, "exec_out", action, "exec_in");
        Wire(image, "center", log, "message");
        if (actionKind == NodeKind.MouseMove)
        {
            var route = new RerouteNodeViewModel("via", PinKind.Vector2D);
            editor.AddNode(route);
            Wire(image, "center", route, "in");
            Wire(route, "out", action, "position");
        }
        else
        {
            Wire(image, "center", action, "position");
        }

        editor.UpdatePinConnectionStates();
        var inspector = new InspectorViewModel();
        new InputNodeInspectorProvider().Load(action, inspector);
        var position = inspector.Find("position_x")!;
        position.SetSource("position", NumericSourceBuilder.SourcePin(editor, action, "position")!);
        StringAssert.Contains(position.HelpText!, "未找到图片");
        Assert.IsFalse(position.IsEnabled);

        var validator = new GraphValidator();
        Assert.IsEmpty(validator.Validate(editor.BuildExecutionPlan()).Issues);
        if (image is FindImageNodeViewModel file)
        {
            file.SourceMode = ImageSearchSourceMode.ManualImage;
            file.SourceImagePath = path;
        }
        else
        {
            var wait = (CommonNodeViewModel)image;
            wait.Text2 = "ManualImage";
            wait.Text3 = path;
        }
        var warning = validator.Validate(editor.BuildExecutionPlan()).Issues.Single();
        Assert.AreEqual(GraphValidationSeverity.Warning, warning.Severity);
        Assert.AreEqual(image.Id, warning.NodeId);
        StringAssert.Contains(warning.Message, "图内坐标");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ConnectedMouseActionSkipsMissingPositionEvenWithManualFallback(bool move)
    {
        var host = new StubDevice();
        NodeBaseViewModel action = move
            ? new MouseMoveNodeViewModel("move") { PositionX = 333, PositionY = 444 }
            : new MouseClickNodeViewModel("click") { PositionX = 333, PositionY = 444 };
        var target = NodeSerializer.ToRuntimeNode(action);
        var image = NodeSerializer.ToRuntimeNode(new FindImageNodeViewModel("source"));
        var plan = new GraphExecutionPlan([image, target],
            [new(image.Id, "center", PinKind.Vector2D, target.Id, "position", PinKind.Vector2D)]);
        using var context = new RuntimeContext();
        INodeExecutor executor = move
            ? new AutomationStudioWpf.Nodes.Input.Mouse.MouseMoveNodeExecutor()
            : new AutomationStudioWpf.Nodes.Input.Mouse.MouseClickNodeExecutor();
        var result = executor.Execute(new NodeExecutionRequest(plan, target, context, ".", host.Adapters, default));
        Assert.IsTrue(result.ContinueExecution);
        StringAssert.Contains(result.Message, "坐标缺失");
        Assert.IsTrue(context.TryGet<bool>(target.Id, "result", out var hit) && !hit);
        Assert.IsEmpty(host.Moves);
        Assert.AreEqual(0, host.ClickCount);
    }

    [TestMethod]
    public void EmptyMousePositionStillRequiresAttention()
    {
        var editor = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode();
        var click = new MouseClickNodeViewModel("empty");
        editor.AddNode(start);
        editor.AddNode(click);
        editor.CreateConnection(start.FindPin("exec_out")!, click.FindPin("exec_in")!);
        var warning = new GraphValidator().Validate(editor.BuildExecutionPlan()).Issues.Single();
        Assert.AreEqual(GraphValidationSeverity.Warning, warning.Severity);
        Assert.AreEqual(click.Id, warning.NodeId);
        StringAssert.Contains(warning.Message, "没有有效坐标");
    }


    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FormatImageResultAndCenterOnHitAndMiss(bool reroute)
    {
        var g = new GraphEditorService();
        var factory = new NodeFactory(); var start = factory.CreateStartNode();
        var find = factory.CreateFindImageNode();
        find.ImagePath = typeof(VisionWorkspaceTests).Assembly.Location;
        g.AddNode(start); g.AddNode(find);
        g.CreateConnection(start.FindPin("exec_out")!, find.FindPin("exec_in")!);
        var format = FormatActions.FromImage(g, factory, find)!;
        if (reroute)
        {
            var via = new RerouteNodeViewModel("route", PinKind.Vector2D);
            g.AddNode(via);
            g.CreateConnection(find.FindPin("center")!, via.FindPin("in")!);
            g.CreateConnection(via.FindPin("out")!, format.FindPin("arg_y")!);
        }
        var capture = new StubDevice();
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor(capture.Adapters, NodeRegistry.CreateDefault()) { Journal = journal };
        var assets = new RuntimeAssetLibrary(new Dictionary<string, GraphExecutionPlan>(), new Dictionary<string, RuntimeCustomEventTarget>());
        string Run(string response)
        {
            capture.Response = response;
            var plan = g.BuildExecutionPlan();
            Assert.IsEmpty(new GraphValidator().Validate(plan).Issues);
            var result = runtime.Execute(plan, ".", assets, default, new(new()));
            Assert.IsTrue(result.Success, result.Message);
            var last = journal.Snapshot().Last();
            Assert.AreEqual(StepState.Completed, last.State);
            Assert.AreEqual(last.Message, "已输出：" + last.Values!.MathValues![format.Id]);
            return last.Message;
        }
        Assert.AreEqual("已输出：找图截图True：\n找图坐标(-180, 42)",
            Run("""{"found":true,"score":1,"centerX":-180,"centerY":42}"""));
        Assert.AreEqual("已输出：找图截图False：\n找图坐标未命中",
            Run("""{"found":false,"score":0.34}"""));
        format.ChangePattern("{x:命中|未命中}，X={y:X}，Y={y:Y}");
        Assert.AreEqual("已输出：命中，X=11，Y=30", Run("""{"found":true,"score":1,"centerX":11,"centerY":30}"""));
        Assert.AreEqual("已输出：未命中，X=未命中，Y=未命中", Run("""{"found":false,"score":0.1}"""));
        Assert.IsEmpty(capture.Moves);
        Assert.AreEqual(0, capture.ClickCount);
    }

    // No call in this fixture touches OS input, real windows or Python.
    [STATestMethod]
    [DataRow(true, "(-144, 325)")]
    [DataRow(false, "未读到坐标")]
    public void CursorLessonReadsOnlyOnSuccessAndGracefullyExplainsMissingDesktop(bool success, string text)
    {
        var device = new StubDevice { Pointer = success ? new Point(-144, 325) : null };
        var lesson = Help.DemoLibrary.Practice(Help.Lessons.All.Single(l => l.Number == 24));
        var build = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([lesson]), lesson.Id);
        Assert.IsTrue(build.Success, string.Join(";", build.Issues.Select(i => i.Message)));
        var plan = build.ReadModel!.ConfiguredPlan(lesson.Id);
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor(device.Adapters, NodeRegistry.CreateDefault()) { Journal = journal };
        Assert.IsTrue(executor.Execute(plan.MainPlan!, ".", plan.AssetLibrary!).Success);
        var last = journal.Snapshot().Last();
        Assert.AreEqual(StepState.Completed, last.State);
        StringAssert.Contains(last.Message, text);
        Assert.IsEmpty(device.Moves);
        Assert.AreEqual(0, device.ClickCount);
    }

    private sealed class StubDevice : IMouseAdapter, IKeyboardAdapter, IWindowAdapter, IProcessAdapter,
        IPythonScriptAdapter, IScreenshotAdapter
    {
        public RuntimeAdapters Adapters => new(this, this, this, this, this, this);
        public string Response { get; set; } = "";
        public List<Point> Moves { get; } = [];
        public int ClickCount { get; private set; }
        public int Threshold { get; private set; }
        public System.Drawing.Rectangle? Region { get; private set; }
        public (int Timeout, int Interval)? Poll { get; private set; }
        public TimeSpan Timeout { get; private set; }
        public void MoveTo(Point point) => Moves.Add(point);
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => ClickCount++;
        public Point? Pointer { get; init; } = Point.Empty;
        public Point GetPosition() => Pointer.GetValueOrDefault();
        public bool TryGetPosition(out Point point)
        {
            point = GetPosition();
            return Pointer.HasValue;
        }
        public void ExecuteScroll(ScrollWheelAction action, int speed, int intervalMs, int durationMs, CancellationToken ct) => throw new NotSupportedException();
        public void ExecuteKey(string key, PressReleaseMode mode) => throw new NotSupportedException();
        public void ReleaseAllKeys() { }
        public WindowSelectionResult SelectWindowByProcessName(string processName) => throw new NotSupportedException();
        public WindowSelectionResult WaitWindowByProcessName(string processName, int timeoutMs, int intervalMs, CancellationToken ct)
        {
            Poll = (timeoutMs, intervalMs);
            return new(true, processName, "fixture");
        }
        public WindowSelectionResult CloseWindowByProcessName(string processName) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string processName) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => [];
        public ProcessStartResult StartProgram(string programPath, int waitTimeoutMs, ProgramStartFailureAction failureAction, int retryCount, CancellationToken ct) => throw new NotSupportedException();
        public ScreenshotResult SaveScreenshot(string path, int x, int y, int width, int height) => throw new NotSupportedException();
        public PythonScriptResult RunJsonScript(string scriptPath, object payload, TimeSpan timeout, CancellationToken ct)
        {
            Timeout = timeout;
            var json = JsonSerializer.SerializeToElement(payload);
            Threshold = json.GetProperty("threshold_percent").GetInt32();
            if (json.TryGetProperty("use_region",out var use) && use.GetBoolean())
                Region = new((int)json.GetProperty("region_x").GetDouble(),(int)json.GetProperty("region_y").GetDouble(),
                    (int)json.GetProperty("region_width").GetDouble(),(int)json.GetProperty("region_height").GetDouble());
            return new(true, 0, Response, "", "");
        }
    }
}
