using System.Text.Json;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ImageSourceModeTests
{
    private sealed class Probe(bool disappear) : IPythonScriptAdapter
    {
        internal string? Mode;
        public PythonScriptResult RunJsonScript(string path, object payload, TimeSpan timeout, CancellationToken token)
        {
            Mode = JsonSerializer.SerializeToElement(payload).GetProperty("source_mode").GetString();
            string response = disappear ? """{"found":false}""" : """{"found":true,"centerX":5,"centerY":8}""";
            return new(true, 0, response, "", "");
        }
    }

    [TestMethod]
    [DataRow(NodeKind.FindImage)]
    [DataRow(NodeKind.WaitImage)]
    [DataRow(NodeKind.WaitImageDisappear)]
    public void InvalidExplicitSourceCannotFallBackToScreenCapture(NodeKind kind)
    {
        var graph = new BlueprintGraph();
        var image = graph.Add(kind);
        graph.Link(graph.Start, image);
        var raw = graph.Canvas.ExportGraphModel("source");
        var file = raw.Nodes.Single(n => n.Id == image.Id);
        string existing = typeof(ImageSourceModeTests).Assembly.Location;
        file.ImagePath = file.Text = file.SourceImagePath = file.Text3 = existing;
        foreach (var (input, expected) in new (string?, string?)[]
        {
            ("ManualIm", null), ("2", null), ("-1", null), ("ManualImage,RealtimeScreenshot", null),
            ("ManualImage", "ManualImage"), ("0", "ManualImage"), (" manualimage ", "ManualImage"),
            ("1", "RealtimeScreenshot"), ("RealtimeScreenshot", "RealtimeScreenshot"),
            ("", "RealtimeScreenshot"), (null, "RealtimeScreenshot")
        })
        {
            file.ImageSearchSourceMode = file.Text2 = input;
            var editor = new GraphEditorService();
            editor.LoadFromModel(raw);
            var plan = editor.BuildExecutionPlan();
            var check = new GraphValidator().Validate(plan);
            Assert.AreEqual(expected == null, check.HasErrors, input);
            var probe = new Probe(kind == NodeKind.WaitImageDisappear);
            var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, null!, null!, null!, probe, null!),
                NodeRegistry.CreateDefault());
            using var timeout = new CancellationTokenSource(3000);
            var result = runtime.Execute(plan, ".", timeout.Token);
            Assert.AreEqual(expected != null, result.Success, result.Message);
            Assert.AreEqual(expected, probe.Mode, input);
            if (expected == null)
            {
                Assert.IsTrue(check.Issues.Any(i => i.NodeId == image.Id && i.Message.Contains(ImageSearchSources.Error)));
                StringAssert.Contains(result.Message, ImageSearchSources.Error);
            }
        }
    }

    [TestMethod]
    [DataRow(NodeKind.FindImage)]
    [DataRow(NodeKind.WaitImage)]
    [DataRow(NodeKind.WaitImageDisappear)]
    public void InvalidSelectionKeepsTheExistingSourceWireForRepair(NodeKind kind)
    {
        var graph = new BlueprintGraph();
        var image = graph.Add(kind);
        graph.Link(graph.Start, image);
        static void Manual(NodeBaseViewModel node)
        {
            if (node is FindImageNodeViewModel find) find.SourceMode = ImageSearchSourceMode.ManualImage;
            else ((CommonNodeViewModel)node).Text2 = "ManualImage";
        }
        Manual(image);
        graph.Link(graph.Add(NodeKind.StringConcat), image, "value", "source_image_path");
        var raw = graph.Canvas.ExportGraphModel("source");
        var file = raw.Nodes.Single(n => n.Id == image.Id);
        file.ImageSearchSourceMode = file.Text2 = "broken";
        var editor = new GraphEditorService();
        editor.LoadFromModel(raw);
        Assert.AreEqual(2, editor.Connections.Count);
        Manual(editor.Nodes.Single(n => n.Id == image.Id));
        Assert.IsTrue(editor.BuildExecutionPlan().Index.HasInputConnection(image.Id, "source_image_path"));
    }
}
