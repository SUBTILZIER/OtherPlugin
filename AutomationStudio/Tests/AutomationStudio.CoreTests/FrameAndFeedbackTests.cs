using System.Text.Json;
using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class FrameAndFeedbackTests
{
    private static (GraphEditorService Graph, GraphCommentFrame Child, GraphCommentFrame Outer) Nested()
    {
        var graph = new GraphEditorService();
        graph.NewMainEventGraph();
        var wait = new DelayNodeViewModel("delay") { X = 450, Y = 210 };
        var print = new PrintLogNodeViewModel("end") { X = 830, Y = 210 };
        graph.AddNode(wait); graph.AddNode(print);
        graph.CreateConnection(graph.Nodes[0].FindPin("exec_out")!, wait.FindPin("exec_in")!);
        graph.CreateConnection(wait.FindPin("exec_out")!, print.FindPin("exec_in")!);
        var child = GraphFrames.Wrap(graph, [wait], null, default) with { Text = "单步等待" };
        GraphFrames.Put(graph, child);
        var outer = GraphFrames.Wrap(graph, graph.Nodes.ToArray(), null, default) with { Text = "整体流程" };
        GraphFrames.Put(graph, outer);
        return (graph, child, outer);
    }

    [TestMethod]
    public void WrappingPreservesNestedFramesAndNeverMutatesExecutableNodes()
    {
        var (g, small, big) = Nested();
        Assert.AreNotEqual(small.Id, big.Id); Assert.IsTrue(big.Includes(small));
        Assert.AreEqual(2, g.Frames.Count);
        Assert.IsTrue(g.Nodes.All(n => n.Annotation is null));
        var registry = NodeRegistry.CreateDefault();
        Assert.HasCount(1, GraphNodeSearch.Find(g.Nodes, registry, "单步等待", g.Frames));
        Assert.HasCount(3, GraphNodeSearch.Find(g.Nodes, registry, "整体流程", g.Frames));
        var plan = g.BuildExecutionPlan();
        Assert.AreEqual(3, plan.Nodes.Count); Assert.AreEqual(2, plan.Connections.Count);
        Assert.IsFalse(new GraphValidator().Validate(plan).HasErrors);
        var history = new GraphCommandService(g, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        history.Execute("remove", () => GraphFrames.Remove(g, big.Id));
        Assert.AreEqual(small, g.Frames.Single()); Assert.AreEqual(3, g.Nodes.Count);
        Assert.IsTrue(history.Undo()); Assert.AreEqual(2, g.Frames.Count);
        Assert.IsTrue(history.Redo()); Assert.AreEqual(small, g.Frames.Single());
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(.55)]
    [DataRow(1.7)]
    [DataRow(.25)]
    public void OnlyHeaderAndEdgesCaptureThePointerAtEveryZoom(double zoom)
    {
        var (g, small, big) = Nested();
        FrameHandle Pick(double x, double y) => GraphFrames.Hit(g, new Point(x, y), zoom).Part;
        var r = big.Bounds;
        Assert.AreEqual(FrameHandle.Top | FrameHandle.Left, Pick(r.Left, r.Top));
        Assert.AreEqual(FrameHandle.Top | FrameHandle.Right, Pick(r.Right, r.Top));
        Assert.AreEqual(FrameHandle.Bottom | FrameHandle.Left, Pick(r.Left, r.Bottom));
        Assert.AreEqual(FrameHandle.Bottom | FrameHandle.Right, Pick(r.Right - 4, r.Bottom - 4));
        Assert.AreEqual(FrameHandle.Left, Pick(r.Left, r.Top + r.Height / 2));
        Assert.AreEqual(FrameHandle.Right, Pick(r.Right, r.Top + r.Height / 2));
        Assert.AreEqual(FrameHandle.Bottom, Pick(r.Left + r.Width / 2, r.Bottom));
        Assert.AreEqual(FrameHandle.Top, Pick(r.Left + r.Width / 2, r.Top));
        Assert.AreEqual(FrameHandle.None, Pick(r.Left + 90, r.Top + 70));
        var title = GraphFrames.Hit(g, new Point(small.X + 52, small.Y + 17), zoom);
        Assert.AreEqual(small.Id, title.Frame?.Id);
        Assert.AreEqual(FrameHandle.Title, title.Part);
    }

    [TestMethod]
    public void NestedMoveIsAppliedOnlyOnceAndCanBeCancelled()
    {
        var (g, small, big) = Nested();
        var saved = JsonSerializer.Serialize(g.ExportGraphModel("test"));
        double x = g.Nodes[1].X;
        var move = new FrameTransform(g, big, FrameHandle.Title, false);
        move.Apply(new Vector(100, 0)); move.Apply(new Vector(145, 14));
        Assert.AreEqual(x + 145, g.Nodes[1].X); Assert.AreEqual(small.X + 145, g.Frames[0].X);
        move.Cancel(); Assert.AreEqual(saved, JsonSerializer.Serialize(g.ExportGraphModel("test")));
        var alone = new FrameTransform(g, big, FrameHandle.Title, true);
        alone.Apply(new Vector(100, 0));
        Assert.AreEqual(x, g.Nodes[1].X); Assert.AreEqual(small, g.Frames[0]);
        Assert.AreEqual(big.X + 100, g.Frames[1].X);
    }

    [TestMethod]
    public void ResizeKeepsOppositeEdgesAndDoesNotMoveChildren()
    {
        var (g, small, big) = Nested();
        var edit = new FrameTransform(g, big, FrameHandle.Left | FrameHandle.Top, false);
        edit.Apply(new Vector(-40, -14));
        Assert.AreEqual(big.Bounds.BottomRight, g.Frames[1].Bounds.BottomRight);
        Assert.AreEqual(big.Width + 40, g.Frames[1].Width);
        Assert.AreEqual(big.Height + 14, g.Frames[1].Height);
        Assert.AreEqual(small, g.Frames[0]); Assert.AreEqual(450, g.Nodes[1].X);
        edit.Apply(new Vector(9999, 9999));
        Assert.AreEqual(GraphCommentFrame.MinWidth, g.Frames[1].Width);
        Assert.AreEqual(GraphCommentFrame.MinHeight, g.Frames[1].Height);
    }

    [TestMethod]
    public void LegacyGroupsRemainUntilEditedAndNewOuterCanBeRemoved()
    {
        var g = new GraphEditorService(); g.NewMainEventGraph();
        g.Nodes[0].Annotation = new GraphAnnotation("a", "旧版组");
        g.AddNode(new DelayNodeViewModel("delay") { X = 485, Y = 200 });
        var outer = GraphFrames.Wrap(g, g.Nodes.ToArray(), null, default);
        GraphFrames.Put(g, outer);
        Assert.AreEqual(2, GraphFrames.All(g).Count());
        Assert.AreEqual("a", g.Nodes[0].Annotation?.Id);
        var old = GraphFrames.Find(g, "a")!;
        GraphFrames.Put(g, old with { Text = "新标题", Tone = 3 });
        Assert.IsNull(g.Nodes[0].Annotation);
        Assert.AreEqual(2, g.Frames.Count);
        GraphFrames.Remove(g, outer.Id);
        Assert.AreEqual("新标题", g.Frames.Single().Text);
        var copy = GraphModelCopyMapper.Copy(g.ExportGraphModel("Test"));
        var reopened = new GraphEditorService();
        reopened.LoadFromModel(JsonSerializer.Deserialize<GraphFileModel>(JsonSerializer.Serialize(copy))!);
        Assert.AreEqual(g.Frames.Single(), reopened.Frames.Single());
        Assert.AreEqual(3, reopened.Frames.Single().Tone);
    }

    [TestMethod]
    public void EmptyAndCopiedFramesKeepIndependentIdsSizesAndColors()
    {
        var (g, small, big) = Nested();
        var free = GraphFrames.New(new Rect(403, 702, 500, 302), 4);
        GraphFrames.Put(g, free);
        var copy = new NodeClipboardService();
        copy.CopySelectedNodes(g.Nodes, g.Connections, g.Frames, free.Id);
        Assert.IsTrue(copy.HasClipboardContent); Assert.AreEqual(0, copy.ClipboardNodeCount);
        var pasted = copy.FramesAt(copy.Center + new Vector(10, 70)).Single();
        Assert.AreNotEqual(free.Id, pasted.Id);
        Assert.AreEqual(413, pasted.X); Assert.AreEqual(772, pasted.Y);
        Assert.AreEqual(4, pasted.Tone); Assert.AreEqual(free.Width, pasted.Width);
        copy.CopySelectedNodes(g.Nodes, g.Connections, g.Frames, big.Id);
        var pair = copy.FramesAt(copy.Center + new Vector(2000, 600)).ToArray();
        Assert.AreEqual(2, pair.Length);
        Assert.IsTrue(pair.Single(f => f.Text == big.Text).Includes(pair.Single(f => f.Text == small.Text)));
        Assert.IsTrue(pair.All(f => f.Id != big.Id && f.Id != small.Id));
    }

    [TestMethod]
    public void CustomFramePaintIsOneUndoAndPreservesNestedFramesAndClipboard()
    {
        var (graph, inner, outer) = Nested();
        var history = new GraphCommandService(graph, () => GraphAssetKind.EventGraph, () => { }, _ => { });
        var custom = inner with { CustomColor = "#EF6046", FillOpacityPercent = 15 };
        history.Execute("调色", () => GraphFrames.Put(graph, custom));
        Assert.AreEqual(outer, GraphFrames.Find(graph, outer.Id));
        Assert.AreEqual(.15, FramePaint.Opacity(custom, true));
        Assert.AreEqual(.15, FramePaint.Opacity(custom, false));
        Assert.IsTrue(history.Undo());
        Assert.AreEqual(inner, GraphFrames.Find(graph, inner.Id));
        Assert.IsTrue(history.Redo());
        Assert.AreEqual(custom, GraphFrames.Find(graph, inner.Id));

        var copy = new NodeClipboardService();
        copy.CopySelectedNodes(graph.Nodes, graph.Connections, graph.Frames, outer.Id);
        var pasted = copy.FramesAt(copy.Center + new Vector(300, 50)).Single(f => f.Text == inner.Text);
        Assert.AreNotEqual(custom.Id, pasted.Id);
        Assert.AreEqual(custom.CustomColor, pasted.CustomColor);
        Assert.AreEqual(custom.FillOpacityPercent, pasted.FillOpacityPercent);
        var preset = FramePaint.Preset(pasted, 5);
        Assert.IsNull(preset.CustomColor);
        Assert.IsNull(preset.FillOpacityPercent);
        Assert.AreEqual(5, preset.Tone);
    }

    [TestMethod]
    public void LegacyFrameColorsAndInvalidCustomValuesFallBackToPresets()
    {
        var original = GraphFrames.New(new Rect(0, 0, 180, 100), 3);
        string json = JsonSerializer.Serialize(original);
        Assert.IsFalse(json.Contains("CustomColor"));
        Assert.IsFalse(json.Contains("FillOpacityPercent"));
        Assert.AreEqual(original, FramePaint.Normalize(JsonSerializer.Deserialize<GraphCommentFrame>(json)!));
        Assert.AreEqual(original, FramePaint.Normalize(original with { CustomColor = "#GG12EF", FillOpacityPercent = 80 }));
        Assert.AreEqual(.055, FramePaint.Opacity(original, false));
        Assert.AreEqual(.095, FramePaint.Opacity(original, true));
        var valid = FramePaint.Normalize(original with { CustomColor = "00ccff", FillOpacityPercent = 122 });
        Assert.AreEqual("#00CCFF", valid.CustomColor);
        Assert.AreEqual(100, valid.FillOpacityPercent);
        Assert.AreEqual(0, FramePaint.Normalize(valid with { FillOpacityPercent = -2 }).FillOpacityPercent);
    }

    [TestMethod]
    public void HsvPreservesRgbAcrossHueBoundariesAndGrays()
    {
        foreach (var value in new[] { "#000000", "#FFFFFF", "#888888", "#FF0000", "#00FF00", "#0000FF", "#EF6046", "#FB09AE" })
        {
            Assert.IsTrue(FramePaint.TryRgb(value, out var color));
            HsvColor.FromColor(color, out double h, out double s, out double v);
            Assert.AreEqual(color, HsvColor.ToColor(h, s, v));
        }
        Assert.IsFalse(FramePaint.TryRgb("FF00", out _));
        Assert.IsFalse(FramePaint.TryRgb("11223344", out _));
    }

    [TestMethod]
    public void HelpExistsForAllNodesAndUsesActualDynamicPins()
    {
        var registry = NodeRegistry.CreateDefault();
        foreach (var d in registry.Definitions)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(NodeGuide.Explain(d.NodeKind)), d.TypeKey);
            Assert.AreEqual(NodeGuide.Explain(d.NodeKind), d.ValidationHints["description"]);
        }
        StringAssert.Contains(NodeGuide.Explain(NodeKind.MathLerp), "Alpha");
        StringAssert.Contains(NodeGuide.Sample(NodeKind.MathLerp), "150");
        var n = (ValueToolNodeViewModel)new NodeFactory().CreateNode(NodeKind.FormatText, 0, 0);
        n.ChangePattern("坐标：{位置}  目标 {名称}");
        var help = NodeGuide.Describe(n);
        StringAssert.Contains(help.Inputs, "位置");
        StringAssert.Contains(help.Inputs, "名称");
        StringAssert.Contains(help.Note, "无需执行线");
        var pointArray = new IterationNodeViewModel("a", NodeKind.ForEachLoop, PinKind.PointArray);
        StringAssert.Contains(NodeGuide.Describe(pointArray).Outputs, "当前元素 (坐标)");
    }

    [TestMethod]
    [DoNotParallelize]
    public void OrdinaryLogsRemainAndOnlyExplicitPrintsComeFromSuccessfulSteps()
    {
        var g = new GraphEditorService();
        g.LoadFromModel(StarterGraph.CreateIndexedArray("日志测试"));
        var journal = new ExecutionJournal();
        using var capture = Logger.BeginCapture();
        var runtime = new GraphRuntimeExecutor { Journal = journal };
        Logger.Info("用户输入：执行节点");
        var result = runtime.Execute(g.BuildExecutionPlan(), ".");
        Logger.Warn("普通提醒"); Logger.Error("普通错误");
        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "用户输入：执行节点", "[1] 200", "[3] 400", "普通提醒", "普通错误" },
            capture.Entries.Select(e => e.Message).ToArray());
        var steps = journal.Snapshot();
        CollectionAssert.AreEqual(new[] { "开始运行", "For 范围循环", "打印日志", "打印日志" }, steps.Select(r => r.Title).ToArray());
        CollectionAssert.AreEqual(steps.Select(t => t.Sequence).OrderBy(s => s).ToArray(), steps.Select(t => t.Sequence).ToArray());
    }

    [TestMethod]
    [DoNotParallelize]
    public void ErrorInNestedNodeProducesOneDiagnosticNotAnExecutionDump()
    {
        var g = new GraphEditorService();
        g.LoadFromModel(StarterGraph.CreateIndexedArray("错误"));
        var loop = g.Nodes.OfType<IterationNodeViewModel>().Single();
        loop.SetBound("step", 0);
        using var capture = Logger.BeginCapture();
        var result = new GraphRuntimeExecutor().Execute(g.BuildExecutionPlan(), ".");
        Assert.IsFalse(result.Success);
        var error = capture.Entries.Single();
        Assert.AreEqual(LogLevel.Error, error.Level);
        StringAssert.Contains(error.Message, "步长");
        Assert.IsFalse(error.Message.Contains("执行节点"));
    }
}
