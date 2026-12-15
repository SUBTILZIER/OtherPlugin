using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class WorkbenchLayoutTests
{
    [TestMethod]
    public void LayoutIsIdempotentAndPreservesLogicalConnectionsEvenWithCycles()
    {
        var editor = new GraphEditorService();
        editor.LoadFromModel(StarterGraph.Create("arrange"));
        var source = editor.Nodes[3];
        editor.CreateConnection(source.FindPin("exec_out")!, editor.Nodes[1].FindPin("exec_in")!);
        editor.AddNode(new DelayNodeViewModel("spare"));
        var wires = editor.Connections.ToArray();
        foreach (var node in editor.Nodes) { node.X = 15; node.Y = 37; }

        var placements = GraphArrangeService.Plan(editor);
        var occupied = new List<Rect>();
        foreach (var (node, point) in placements)
        {
            node.X = point.X;
            node.Y = point.Y;
            var box = new Rect(point.X, point.Y, node.Width, node.Height);
            Assert.IsFalse(occupied.Any(box.IntersectsWith));
            occupied.Add(box);
        }
        Assert.HasCount(editor.Nodes.Count, placements);
        foreach (var (node, point) in GraphArrangeService.Plan(editor))
            Assert.AreEqual(placements[node], point);
        CollectionAssert.AreEqual(wires, editor.Connections.ToArray());
    }

    [TestMethod]
    public void SelectingTwoNodesDoesNotRearrangeOtherNodes()
    {
        var editor = new GraphEditorService();
        editor.LoadFromModel(StarterGraph.Create("selection"));
        editor.Nodes[0].IsSelected = editor.Nodes[1].IsSelected = true;
        var placements = GraphArrangeService.Plan(editor);
        Assert.HasCount(2, placements);
        Assert.IsTrue(placements.Keys.All(n => n.IsSelected));
    }

    [TestMethod]
    public void InsertionIsOneUndoStepAndRejectsAmbiguousOrStaleInputs()
    {
        var editor = new GraphEditorService();
        editor.LoadFromModel(StarterGraph.Create("wire"));
        var history = new GraphCommandService(editor, () => editor.CurrentAssetKind, () => { }, _ => { });
        var original = editor.Connections.First();
        Assert.IsFalse(editor.InsertExecutionNode(original, new IfNodeViewModel("ambiguous")));
        Assert.HasCount(4, editor.Connections);
        history.Execute("插入", () => Assert.IsTrue(editor.InsertExecutionNode(original, new DelayNodeViewModel("extra"))));
        Assert.IsFalse(editor.InsertExecutionNode(original, new DelayNodeViewModel("stale")));
        Assert.HasCount(5, editor.Connections);
        Assert.AreEqual(2, editor.Connections.Count(c => c.SourcePin.Owner.Id == "extra" || c.TargetPin.Owner.Id == "extra"));
        Assert.IsTrue(history.Undo());
        Assert.IsFalse(history.CanUndo);
        Assert.HasCount(5, editor.Nodes);
        Assert.HasCount(4, editor.Connections);
        Assert.IsTrue(history.Redo());
        Assert.HasCount(6, editor.Nodes);
    }
}
