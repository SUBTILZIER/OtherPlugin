using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class LegacyLessonNotesTests
{
    [STATestMethod]
    public void TeachingFramesMatchAcrossPreviewPracticeAndPersonalCopy()
    {
        var original = Lessons.All.Where(l => l.Number < 43).ToArray();
        Assert.HasCount(43, original);
        foreach (var lesson in original)
        {
            var preview = DemoLibrary.Preview(lesson);
            var practice = DemoLibrary.Practice(lesson);
            var copy = DemoLibrary.Fresh(lesson);
            static string[] Captions(GraphFileModel graph) =>
                graph.Frames!.Select(f => f.Text).ToArray();
            CollectionAssert.AreEqual(Captions(preview), Captions(practice.EventGraphs.Single().Graph), lesson.Title);
            CollectionAssert.AreEqual(Captions(preview), Captions(copy.EventGraphs.Single().Graph), lesson.Title);

            foreach (var item in practice.EventGraphs.Concat(practice.Functions))
            {
                var editor = new GraphEditorService();
                editor.LoadFromModel(item.Graph);
                var frames = GraphFrames.All(editor).ToArray();
                Assert.IsTrue(frames.Length >= 2, lesson.Title);
                foreach (var frame in frames)
                {
                    Assert.IsTrue(frame.Valid && !string.IsNullOrWhiteSpace(frame.Text), lesson.Title);
                    Assert.IsTrue(frame.CustomColor is null && frame.Tone >= 0 && frame.Tone < GraphFrames.Brushes.Length);
                    foreach (var other in frames.Where(f => f != frame && f.Bounds.IntersectsWith(frame.Bounds)))
                        Assert.IsTrue(lesson.Number == 18 && (frame.Includes(other) || other.Includes(frame)), lesson.Title);
                }
                foreach (var node in editor.Nodes)
                {
                    var rect = new Rect(node.X, node.Y, node.Width, node.Height);
                    Assert.IsTrue(frames.Any(f => f.Includes(node)), $"{lesson.Title} · {node.Title}");
                    foreach (var f in frames.Where(f => f.Bounds.IntersectsWith(rect)))
                        Assert.IsTrue(f.Includes(node) && f.Y + GraphCommentFrame.Header <= node.Y,
                            $"{lesson.Title} · {f.Text} 遮挡了 {node.Title}");
                }
            }
        }
    }

    [TestMethod]
    public void AnnotationsDoNotChangeTheHistoricalMigrationReference()
    {
        var lesson = Lessons.All.Single(l => l.Number == 3);
        var practice = DemoLibrary.Practice(lesson);
        practice.EventGraphs.Single().Graph.Frames!.Clear();
        var original = DemoLibrary.Reference(lesson).EventGraphs.Single().Graph;
        Assert.IsTrue(original.Frames is not { Count: > 0 });
        Assert.AreEqual("试试把概率改为 0 或 100", original.Nodes.Single(n => n.Annotation != null).Annotation!.Text);
        Assert.IsTrue(DemoLibrary.Fresh(lesson).EventGraphs.Single().Graph.Frames is { Count: > 0 });
    }

    [STATestMethod]
    [DataRow(7)]
    [DataRow(11)]
    [DataRow(12)]
    [DataRow(14)]
    [DataRow(17)]
    [DataRow(20)]
    [DataRow(22)]
    [DataRow(23)]
    public void LiteralOutputExamplesMatchTheVisibleLog(int number)
    {
        var lesson = Lessons.All.Single(l => l.Number == number);
        var asset = DemoLibrary.Practice(lesson);
        var plan = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([asset]), asset.Id);
        Assert.IsTrue(plan.Success && !plan.Reachability.RequiresPython, lesson.Title);
        using var capture = Logger.BeginCapture();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = new GraphRuntimeExecutor().Execute(plan.MainPlan!, ".", plan.AssetLibrary!, stop.Token);
        Assert.IsTrue(result.Success, result.Message);
        var output = string.Join("\n", capture.Entries.Select(e => e.Message)).ReplaceLineEndings("\n");
        Assert.AreEqual(lesson.Expected, output, lesson.Title);
    }
}
