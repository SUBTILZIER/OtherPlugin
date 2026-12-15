using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class WorkbenchCommandTests
{
    private static GraphCommandService History(GraphEditorService editor) =>
        new(editor, () => editor.CurrentAssetKind, () => { }, _ => { });

    [TestMethod]
    public void PropertyEditsCoalesceWithinFieldAndPreserveSelection()
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        var node = new FindImageNodeViewModel("find") { IsSelected = true };
        editor.AddNode(node);
        var history = History(editor);
        object field = new();
        foreach (int threshold in new[] { 9, 91 })
        {
            var old = NodeSerializer.ToFileModel(node);
            node.SimilarityThresholdPercent = threshold;
            history.RecordNodeEdit(old, node, field);
        }
        Assert.IsTrue(history.Undo());
        var restored = editor.Nodes.OfType<FindImageNodeViewModel>().Single();
        Assert.AreEqual(80, restored.SimilarityThresholdPercent);
        Assert.IsTrue(restored.IsSelected);
        Assert.IsFalse(history.CanUndo);
        Assert.IsTrue(history.Redo());
        Assert.AreEqual(91, editor.Nodes.OfType<FindImageNodeViewModel>().Single().SimilarityThresholdPercent);
    }

    [TestMethod]
    public void CancelledFieldEditLeavesNoUndoEntry()
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        var node = editor.Nodes.Single();
        var history = History(editor);
        object field = new();
        string initial = node.Title;
        foreach (string text in new[] { "临时", initial })
        {
            var old = NodeSerializer.ToFileModel(node);
            node.Title = text;
            history.RecordNodeEdit(old, node, field);
        }
        Assert.IsFalse(history.CanUndo);
    }

    [TestMethod]
    public void LayoutUndoDoesNotReloadTheGraphAndSurvivesStructuralUndo()
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        var start = editor.Nodes.Single();
        var history = History(editor);
        int moved = 0;
        history.LayoutRestored += () => moved++;
        double oldX = start.X;
        start.X = 236;
        history.RecordMove("移动", [(start, oldX, start.Y)]);
        Assert.IsTrue(history.Undo());
        Assert.AreSame(start, editor.Nodes.Single());
        Assert.AreEqual(oldX, start.X);
        Assert.IsTrue(history.Redo());
        Assert.AreEqual(236d, start.X);
        history.Execute("添加", () => editor.AddNode(new DelayNodeViewModel("wait")));
        Assert.IsTrue(history.Undo());
        Assert.IsTrue(history.Undo());
        Assert.AreEqual(oldX, editor.Nodes.Single().X);
        Assert.AreEqual(3, moved);
    }

    [TestMethod]
    public void HistoryNeverInsertsAStartNodeInAnAuxiliaryGraph()
    {
        var editor = new GraphEditorService();
        editor.NewAuxiliaryEventGraph();
        var history = History(editor);
        history.Execute("添加", () => editor.AddNode(new DelayNodeViewModel("wait")));
        Assert.IsTrue(history.Undo());
        Assert.AreEqual(0, editor.Nodes.Count);
        Assert.IsTrue(history.Redo());
        Assert.AreEqual(NodeKind.Delay, editor.Nodes.Single().NodeKind);
    }

    [TestMethod]
    public void MovingBackToOriginIsNotAChange()
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        var node = editor.Nodes.Single();
        var history = History(editor);
        Assert.IsFalse(history.RecordMove("移动", [(node, node.X, node.Y)]));
        Assert.IsFalse(history.CanUndo);
    }
}
