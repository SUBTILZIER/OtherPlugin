using System.Drawing;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Key = System.Windows.Input.Key;
using Modifiers = System.Windows.Input.ModifierKeys;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class GraphAutomationTests
{
    private static GraphCommandService History(GraphEditorService editor) =>
        new(editor, () => editor.CurrentAssetKind, () => { }, _ => { });

    [TestMethod]
    public void VariableCallsShareOnlyTheScriptAndBranchesPublishNeitherScope()
    {
        using var caller = new RuntimeContext();
        var local = new VariableBinding("值", VariableScope.Local, PinKind.Integer, "5");
        var script = local with { Scope = VariableScope.Script, Literal = "10" };
        caller.Variables.Write(local, 9L);
        caller.Variables.Write(script, 12L);
        using var child = caller.CreateChild();
        Assert.AreEqual(5L, child.Variables.Read(local));
        Assert.AreEqual(12L, child.Variables.Read(script));
        child.Variables.Write(script, 16L);
        child.Variables.Write(local, -20L);
        Assert.AreEqual(9L, caller.Variables.Read(local));
        Assert.AreEqual(16L, caller.Variables.Read(script));
        using var branch = caller.Fork(caller.SnapshotValues());
        Assert.AreEqual(16L, branch.Variables.Read(script));
        Assert.AreEqual(9L, branch.Variables.Read(local));
        branch.Variables.Write(script, 0L);
        branch.Variables.Write(local, 1L);
        Assert.AreEqual(9L, caller.Variables.Read(local));
        Assert.AreEqual(16L, caller.Variables.Read(script));
        using var fresh = new RuntimeContext();
        Assert.AreEqual(10L, fresh.Variables.Read(script));
    }

    [TestMethod]
    public void EveryVariableKindPersistsAndParses()
    {
        foreach (var kind in Enum.GetValues<PinKind>().Where(k => k != PinKind.Execution))
        {
            var binding = new VariableBinding("值", VariableScope.Script, kind, VariableBinding.Default(kind));
            var write = new VariableNodeViewModel("n", NodeKind.SetVariable, binding);
            Assert.AreEqual(kind, write.FindPin("input")!.Kind);
            Assert.AreEqual(kind, write.FindPin("value")!.Kind);
            var copy = (VariableNodeViewModel)NodeSerializer.FromFileModel(GraphModelCopyMapper.Copy(NodeSerializer.ToFileModel(write)))!;
            Assert.AreEqual(binding, NodeSerializer.ToRuntimeNode(copy).Variable);
            Assert.IsNotNull(RuntimeVariables.Parse(binding));
        }
        Assert.AreEqual(new Point(-220, 65), RuntimeVariables.Parse(new("位置", Type: PinKind.Vector2D, Literal: "-220,65")));
        Assert.AreEqual("#4FA3FF", RuntimeContext.FormatValue(RuntimeVariables.Parse(new("颜色", Type: PinKind.Color, Literal: "#4fa3ff"))));
    }

    [TestMethod]
    public void InvalidLiteralsAndTypeCollisionsAreReported()
    {
        foreach (var (kind, text) in new[] { (PinKind.Integer, "3.5"), (PinKind.Float, "NaN"), (PinKind.Rect, "-4,5,0,1"),
            (PinKind.Color, "#FFFF"), (PinKind.Array, "{}"), (PinKind.Vector2D, "x,y") })
            Assert.ThrowsExactly<FormatException>(() => RuntimeVariables.Parse(new("bad", Type: kind, Literal: text)));
        var g = new GraphEditorService();
        g.NewMainEventGraph();
        g.AddNode(new VariableNodeViewModel("a", NodeKind.SetVariable, new("Tag", Type: PinKind.String)));
        g.AddNode(new VariableNodeViewModel("b", NodeKind.GetVariable, new("tag", Type: PinKind.Boolean, Literal: "true")));
        var issues = new GraphValidator().Validate(g.BuildExecutionPlan()).Issues;
        Assert.IsTrue(issues.Any(i => i.NodeId == "b" && i.Message.Contains("类型不一致")));
    }

    [TestMethod]
    public void ChangingConnectedTypeNeverDetachesPins()
    {
        var variable = new VariableNodeViewModel("x", NodeKind.GetVariable, new("V"));
        var pin = variable.FindPin("value")!;
        pin.HasConnection = true;
        Assert.ThrowsExactly<InvalidOperationException>(() => variable.Binding = new("V", Type: PinKind.Boolean));
        Assert.AreSame(pin, variable.FindPin("value"));
        Assert.AreEqual(PinKind.String, variable.Binding.Type);
    }

    [TestMethod]
    public void ParkedUndoAndRedoRemainIndependentAndStaleStacksAreDropped()
    {
        var editor = new GraphEditorService();
        var history = History(editor);
        var first = GraphStructureNormalizer.CreateMainEventGraph("A");
        var second = GraphStructureNormalizer.CreateFunctionGraph("B");
        void Switch(GraphListItemViewModel item)
        {
            editor.LoadFromModel(item.Graph);
            history.SwitchGraph(item);
        }
        Switch(first);
        history.Execute("A", () => editor.AddNode(new DelayNodeViewModel("delay")));
        first.Graph = history.Capture();
        Switch(second);
        Assert.IsFalse(history.CanUndo);
        history.Execute("B", () => editor.AddNode(new PrintLogNodeViewModel("log")));
        second.Graph = history.Capture();
        Switch(first);
        Assert.IsTrue(history.Undo());
        Assert.IsFalse(editor.Nodes.Any(n => n.Id == "delay"));
        first.Graph = history.Capture();
        Switch(second);
        Assert.AreEqual("B", history.UndoName);
        Assert.IsFalse(history.CanRedo);
        Switch(first);
        Assert.IsTrue(history.Redo());
        Assert.IsTrue(editor.Nodes.Any(n => n.Id == "delay"));
        second.Graph.Nodes[0].Title = "修复后的签名";
        Switch(second);
        Assert.IsFalse(history.CanUndo);
    }

    [TestMethod]
    public void InsertionAndDeletionRespectExistingExecutionWires()
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        var start = editor.Nodes[0];
        var log = new PrintLogNodeViewModel("log");
        var wait = new DelayNodeViewModel("wait") { IsSelected = true };
        editor.AddNode(log);
        editor.AddNode(wait);
        editor.CreateConnection(start.FindPin("exec_out")!, log.FindPin("exec_in")!);
        Assert.IsTrue(editor.InsertExecutionNode(editor.Connections[0], wait, existing: true));
        Assert.AreEqual(2, editor.Connections.Count);
        Assert.IsFalse(editor.InsertExecutionNode(editor.Connections[0], wait, existing: true));
        Assert.IsTrue(editor.DeleteAndReconnect());
        Assert.AreSame(log, editor.Connections.Single().TargetPin.Owner);
        Assert.AreSame(start, editor.Connections.Single().SourcePin.Owner);
    }

    [TestMethod]
    public void ReconnectDoesNotSilentlyDropAnExternalDataConsumer()
    {
        var editor = new GraphEditorService();
        editor.NewMainEventGraph();
        var source = new FindImageNodeViewModel("find") { IsSelected = true };
        var log = new PrintLogNodeViewModel("log");
        editor.AddNode(source);
        editor.AddNode(log);
        editor.CreateConnection(editor.Nodes[0].FindPin("exec_out")!, source.FindPin("exec_in")!);
        editor.CreateConnection(source.FindPin("exec_out")!, log.FindPin("exec_in")!);
        editor.CreateConnection(source.FindPin("result")!, log.FindPin("message")!);
        Assert.IsFalse(editor.DeleteAndReconnect());
        Assert.AreEqual(3, editor.Connections.Count);
    }

    [TestMethod]
    public void NewBindingsStayCanvasOnlyAndConflictFree()
    {
        var router = new EditorCommandRouter();
        Assert.IsEmpty(ShortcutBindingService.FindConflicts(ShortcutBindingService.CreateDefaults()));
        Assert.AreEqual(EditorShortcutAction.DuplicateNodes, router.Resolve(Key.D, Modifiers.Control, false));
        Assert.IsNull(router.Resolve(Key.D, Modifiers.Control, true));
        Assert.AreEqual(EditorShortcutAction.CommentSelection, router.Resolve(Key.C, Modifiers.None, false));
        Assert.AreEqual(EditorShortcutAction.ToggleBreakpoint, router.Resolve(Key.F9, Modifiers.None, false));
        Assert.AreEqual(EditorShortcutAction.StepDebug, router.Resolve(Key.F10, Modifiers.None, false));
        Assert.AreEqual(EditorShortcutAction.ExtractFunction, router.Resolve(Key.G, Modifiers.Control | Modifiers.Shift, false));
    }

    [TestMethod]
    public async Task DebugGateReleasesExactlyOneWaitingBranchAndCancelUnblocksTheRest()
    {
        var session = new ManualDebugSession(new(PauseAtEntry: true));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var first = GraphRuntimeNode.ForStart("a", "A") with { NodeKind = NodeKind.Delay };
        var second = first with { Id = "b" };
        var plan = new GraphExecutionPlan([first, second], []);
        var stoppedA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppedB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Task.Run(() => session.Before(plan, first, () => stoppedA.SetResult(), cts.Token));
        await stoppedA.Task.WaitAsync(cts.Token);
        var b = Task.Run(() => session.Before(plan, second, () => stoppedB.SetResult(), cts.Token));
        await stoppedB.Task.WaitAsync(cts.Token);
        Assert.AreEqual("a", session.Current?.NodeId);
        session.Step();
        await a.WaitAsync(cts.Token);
        Assert.AreEqual("b", session.Current?.NodeId);
        Assert.IsFalse(b.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await b);
        Assert.IsNull(session.Current);
    }

    [TestMethod]
    public void StartingFromSelectionRequiresIndependentInputs()
    {
        var find = NodeSerializer.ToRuntimeNode(new FindImageNodeViewModel("find"));
        var click = NodeSerializer.ToRuntimeNode(new MouseClickNodeViewModel("click"));
        var plan = new GraphExecutionPlan([find, click],
        [
            new("find", "exec_out", PinKind.Execution, "click", "exec_in", PinKind.Execution),
            new("find", "center", PinKind.Vector2D, "click", "position", PinKind.Vector2D),
        ]) { GraphId = "main" };
        Assert.IsNotNull(ManualDebugSession.ValidateEntry(plan, new(false, "main", "click")));
        Assert.IsNotNull(ManualDebugSession.ValidateEntry(plan, new(false, "other", "find")));
        Assert.IsNull(ManualDebugSession.ValidateEntry(plan, new(false, "main", "find")));
    }

    [TestMethod]
    public void ExtractAndUndoPreserveAnEditedFunction()
    {
        var editor = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode();
        var delay = factory.CreateNode(NodeKind.Delay, 300, 200);
        delay.IsSelected = true;
        editor.AddNode(start);
        editor.AddNode(delay);
        editor.CreateConnection(start.FindPin("exec_out")!, delay.FindPin("exec_in")!);
        var extraction = FunctionExtraction.Plan(editor, factory, "子流程");
        var functions = new List<GraphListItemViewModel>();
        var history = History(editor);
        history.Extract(extraction, new(functions, [], extraction.Function, "source"));
        Assert.AreEqual(1, functions.Count);
        extraction.Function.Graph.Nodes[0].Title = "用户已修改";
        Assert.IsTrue(history.Undo());
        Assert.AreEqual("用户已修改", functions.Single().Graph.Nodes[0].Title);
        Assert.IsTrue(editor.Nodes.Any(n => n.NodeKind == NodeKind.Delay));
        Assert.IsTrue(history.Redo());
        Assert.AreEqual(1, functions.Count);
    }
}
