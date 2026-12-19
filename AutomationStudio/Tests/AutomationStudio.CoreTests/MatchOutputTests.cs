using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class MatchOutputTests
{
    [TestMethod]
    [DataRow(ImageSearchSourceMode.RealtimeScreenshot)]
    [DataRow(ImageSearchSourceMode.ManualImage)]
    public void CountChangesOnlyTheUnconnectedLastRow(ImageSearchSourceMode mode)
    {
        var find = new FindImageNodeViewModel("find") { SourceMode = mode };
        var matches = find.FindPin("matches")!;
        var center = find.FindPin("center")!;
        var anchor = find.GetPinAnchor(center);
        var small = find.Height;
        Assert.IsFalse(matches.IsShownOnCard);
        Assert.IsTrue(center.IsShownOnCard && find.FindPin("score")!.IsShownOnCard);
        Assert.IsFalse(NodeGuide.Describe(find).Outputs.Contains("坐标集"));
        find.MaxMatches = 20;
        // In manual mode the fifth row is already occupied by the connected
        // or connectable region pin. Revealing matches must not add a blank row.
        Assert.AreEqual(PinKind.Rect, find.FindPin("region")!.Kind);
        Assert.AreEqual(small + (mode == ImageSearchSourceMode.ManualImage ? 0 : PinViewModel.PinRowHeight), find.Height);
        Assert.AreEqual(NodeBaseViewModel.HeaderHeight + NodeBaseViewModel.PinAreaTopPadding +
            Math.Max(find.InputPins.Count,find.OutputPins.Count) * PinViewModel.PinRowHeight + 12, find.Height);
        Assert.IsTrue(matches.IsShownOnCard);
        StringAssert.Contains(NodeGuide.Describe(find).Outputs, "坐标集");
        Assert.AreEqual(anchor, find.GetPinAnchor(center));
        find.MaxMatches = 1;
        Assert.IsFalse(matches.IsShownOnCard);
        Assert.AreSame(matches, find.FindPin("matches"));
        Assert.AreEqual(small, find.Height);
    }

    [TestMethod]
    public void LegacySingleMatchGraphKeepsTheArrayUntilItsLastWireIsRemoved()
    {
        var factory = new NodeFactory();
        var graph = new GraphEditorService();
        graph.AddNode(factory.CreateStartNode());
        var find = factory.CreateFindImageNode();
        graph.AddNode(find);
        var output = find.FindPin("matches")!;
        var small = find.Height;
        find.MaxMatches = 3;
        for (int i = 0; i < 2; i++)
        {
            var each = factory.CreateNode(NodeKind.ForEachLoop, 500, 250 * i);
            graph.AddNode(each);
            graph.CreateConnection(output, each.FindPin("items")!);
        }
        find.MaxMatches = 1;
        Assert.IsTrue(output.IsShownOnCard);
        var json = JsonSerializer.Serialize(graph.ExportGraphModel("旧图表"));
        var restored = new GraphEditorService();
        restored.LoadFromModel(JsonSerializer.Deserialize<GraphFileModel>(json)!);
        var imported = restored.Nodes.OfType<FindImageNodeViewModel>().Single();
        var pin = imported.FindPin("matches")!;
        Assert.AreEqual(1, imported.MaxMatches);
        Assert.HasCount(2, restored.Connections);
        Assert.IsTrue(restored.Connections.All(c => c.SourcePin == pin));
        Assert.IsTrue(pin.IsShownOnCard);
        restored.RemoveConnection(restored.Connections[0]);
        Assert.IsTrue(pin.IsShownOnCard);
        restored.RemoveConnection(restored.Connections.Single());
        Assert.IsFalse(pin.IsShownOnCard);
        Assert.AreEqual(small, imported.Height);
        Assert.AreSame(pin, imported.FindPin("matches"));
    }
}
