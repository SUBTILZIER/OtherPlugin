using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckCallSignatures(MainWindow w)
    {
        var repo = new GraphLibraryService();
        Require(ApplicationPaths.IsReleaseTestMode && repo.LibraryPath.StartsWith(
            ApplicationPaths.ReleaseTestRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Call signature test requires its own data directory.");
        object? Invoke(string method, params object?[] args) =>
            typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);
        if (w.CloseAssetsButton.IsVisible) Click(w.CloseAssetsButton);
        var library = new ContentAssetViewModel { Kind = ContentAssetKind.FunctionLibrary, Name = "API", IsDirty = true };
        var fn = GraphStructureNormalizer.CreateFunctionGraph("转换");
        fn.IsPublicToLibrary = true;
        var output = new GraphParameterDefinition { Id = "flag", Name = "测试" };
        var input = new GraphParameterDefinition { Id = "inputFlag", Name = "输入测试" };
        static GraphParameterFileModel FilePin(GraphParameterDefinition p) =>
            new() { Id = p.Id, Name = p.Name, Type = p.Type, DefaultValue = p.DefaultValue };
        fn.Graph.Nodes.Single(n => n.NodeTypeKey == "function_return").Parameters.Add(FilePin(output));
        fn.Graph.Nodes.Single(n => n.NodeTypeKey == "function_entry").Parameters.Add(FilePin(input));
        library.Functions.Add(fn);
        w.ContentBrowserItems.Add(library);

        ContentAssetViewModel Make(string name, string literal, bool wired = true)
        {
            var asset = new ContentAssetViewModel
                { Name = name, Kind = ContentAssetKind.Script, IsDirty = true, IsScriptEnabled = false };
            var graph = new GraphEditorService();
            graph.NewMainEventGraph();
            var call = new FunctionCallNodeViewModel("invoke", fn.Id, fn.Name);
            call.ConfigurePins([input], [output]);
            call.InputParameters.Single().DefaultValue = literal;
            graph.AddNode(call);
            if (wired)
            {
                var writer = new VariableNodeViewModel("writer", NodeKind.SetVariable,
                    new VariableBinding("测试", Type: PinKind.Boolean, Literal: "False"));
                graph.AddNode(writer);
                graph.CreateConnection(call.FindPin(output.Id)!, writer.FindPin("input")!);
            }
            var item = GraphStructureNormalizer.CreateMainEventGraph("main");
            item.Graph = graph.ExportGraphModel("main");
            asset.EventGraphs.Add(item);
            w.ContentBrowserItems.Add(asset);
            return asset;
        }

        var a = Make("A", "True");
        var b = Make("B", "False");
        var closed = Make("C", "False", wired: false);
        EditorSessionViewModel Open(ContentAssetViewModel item)
        {
            Invoke("OpenContentAsset", item);
            Idle(w);
            return w.EditorSessions.Single(e => e.ContentAsset == item);
        }
        var sa = Open(a);
        var sb = Open(b);
        var sl = Open(library);
        var surface = sl.Surface!;
        surface.SetPanel(true, true);
        surface.SetPanel(false, true);
        var ctrl = sl.CommandService!;
        void Library(bool inputs = false)
        {
            Open(library);
            var list = surface.FunctionListBox;
            var item = sl.FunctionListItems.Single();
            list.ScrollIntoView(item);
            Idle(w);
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item);
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Idle(w);
            Click(inputs ? surface.ShowInputs : surface.ShowOutputs);
            Idle(w);
        }

        void Delete()
        {
            Click(Visuals<Button>(surface.ParameterRowsPanel).Single(btn => Equals(btn.Content, "×")));
            Idle(w);
        }

        static FunctionCallNodeViewModel Caller(EditorSessionViewModel session) =>
            session.Nodes.OfType<FunctionCallNodeViewModel>().Single();
        int Wires(EditorSessionViewModel session) => session.EditorService.Connections.Count(c => c.SourcePin.Name == output.Id);
        static int Ports(EditorSessionViewModel session) => Caller(session).OutputParameters.Count;
        int OutputCount() => sl.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.Count;
        static string Value(EditorSessionViewModel session) => Caller(session).InputParameters.Single().DefaultValue;
        GraphFileModel Saved(ContentAssetViewModel owner) =>
            repo.LoadContentLibrary().Single(row => row.Id == owner.Id).EventGraphs.Single().Graph;
        int SavedWires(ContentAssetViewModel owner) => Saved(owner).Connections.Count(c => c.SourcePinName == output.Id);
        void Unwire(EditorSessionViewModel session)
        {
            if (session.DockMode == EditorDockMode.Detached) Invoke("ActivateEditorSessionForSurfaceInteraction", session);
            else Open(session.ContentAsset);
            var edge = session.EditorService.Connections.Single(c => c.SourcePin.Name == output.Id);
            session.CommandService!.Execute("断开返回", () => session.EditorService.RemoveConnection(edge));
            Idle(w);
        }

        Click(w.SaveButton);
        Idle(w);
        Require(SavedWires(a) == 1 && SavedWires(b) == 1, "Initial callers not saved.");
        // Attach an actual second host without activating a foreground window.
        var detached = new DetachedEditorWindow(sb, w, _ => { }, _ => { }, (_, _) => { })
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -26000, Top = -26000,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0
        };
        sb.DetachedWindow = detached;
        sb.DockMode = EditorDockMode.Detached;
        Invoke("AttachSessionSurfaceToDetachedWindow", sb, detached);
        detached.Show();
        Idle(w);
        try
        {
            Require(detached.IsVisible && sb.Surface!.IsLoaded, "Detached editor not loaded.");
            Library();
            Delete();
            Require(OutputCount() == 1 && Wires(sa) == 1 && Wires(sb) == 1, "Failed to protect both windows.");
            Unwire(sa);
            Library();
            Delete();
            Require(OutputCount() == 1 && Wires(sa) == 0 && Wires(sb) == 1, "Ignored the detached caller.");
            Unwire(sb);
            Library();
            Delete();
            Require(OutputCount() == 0 && Ports(sa) == 0 && Ports(sb) == 0 && closed.ShowDirtyMark &&
                closed.EventGraphs.Single().Graph.Nodes.Single(n => n.Id == "invoke").OutputParameters.Count == 0,
                "Open or closed callers still contain old pins.");
            Require(!sa.CommandService!.Undo() && !sb.CommandService!.Undo(), "An obsolete wire was reintroduced.");
            Require(!w.SaveAssets([library]) && !w.SaveAssets([a]) && SavedWires(a) == 1 && SavedWires(b) == 1,
                "An incompatible signature was saved across the transaction.");
            Require(ctrl.Undo(), "Missing library signature history.");
            Idle(w);
            Require(Ports(sa) == 1 && Ports(sb) == 1 && OutputCount() == 1, "Signature undo failed.");
            Require(w.SaveAssets([library]) && SavedWires(a) == 1 && SavedWires(b) == 1, "Caller drafts leaked.");
            Require(w.SaveAssets([a]) && SavedWires(a) == 0 && SavedWires(b) == 1, "Saving A published B.");
            Require(w.SaveAssets([b]) && SavedWires(b) == 0, "Saving B lost edits.");
            Open(a);
            Require(sa.CommandService.Undo(), "Retrying A's history failed.");
            Invoke("ActivateEditorSessionForSurfaceInteraction", sb);
            Require(sb.CommandService!.Undo(), "Retrying B's history failed.");
            Library();
            Require(!ctrl.Redo() && OutputCount() == 1, "Redo now removes wired pins.");
            Require(w.SaveAssets([b]) && SavedWires(a) == 0 && SavedWires(b) == 1, "Saving B published A.");
            Require(w.SaveAssets([a]) && SavedWires(a) == 1, "Lost A's restored wire.");
            Library(inputs: true);
            Delete();
            Require(Value(sa) == "True" && Value(sb) == "False" && w.StatusTextBlock.Text.Contains("自定义值"),
                "An independent custom input was lost.");
            Console.WriteLine("PASS shared library: main, detached, closed callers, separate saves and history retry");

            Unwire(sa);
            Unwire(sb);
            Library();
            Delete();
            Require(w.SaveAssets([library, a, b, closed]) &&
                Saved(closed).Nodes.Single(n => n.Id == "invoke").OutputParameters.Count == 0,
                "A closed script persisted a deleted library pin.");
        }
        finally
        {
            detached.CloseFromOwner();
            sb.DetachedWindow = null;
            sb.DockMode = EditorDockMode.Tab;
        }
        CheckPracticeSignatures(w);
    }

    private static void CheckPracticeSignatures(MainWindow w)
    {
        var library = new GraphLibraryService();
        var saved = File.ReadAllBytes(library.LibraryPath);
        w.OpenLesson(Lessons.All.Single(l => l.Number == 7), false);
        Idle(w);
        if (w.CloseAssetsButton.IsVisible) Click(w.CloseAssetsButton);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        Require(session.ContentAsset.IsPractice, "Expected a temporary exercise.");
        var view = session.Surface!;
        var ctx = session.SurfaceContext!;
        var graph = session.EditorService;
        var commands = ctx.CommandService;
        var main = session.GraphListItems.Single();
        view.SetPanel(true, true);
        view.SetPanel(false, true);

        void OpenRow(ListBox list, GraphListItemViewModel item)
        {
            list.ScrollIntoView(item);
            Idle(w);
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item);
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Idle(w);
            Require(view.GraphDetails.IsVisible && view.GraphDetails.DataContext == item, "Wrong selection");
        }
        void DeletePin()
        {
            Click(Visuals<Button>(view.ParameterRowsPanel).Single(b => Equals(b.Content, "×")));
            Idle(w);
        }

        Click(Visuals<Button>(view.FunctionPanel).Single(b => AutomationProperties.GetName(b) == "新增函数"));
        Idle(w);
        var function = session.FunctionListItems.Single();
        function.IsEditing = false;
        Idle(w);
        OpenRow(view.FunctionListBox, function);
        Click(view.AddParameterButton);
        Idle(w);
        var entry = graph.Nodes.OfType<FunctionEntryNodeViewModel>().Single();
        var pin = entry.Parameters.Single();
        var sink = new VariableNodeViewModel("sink", NodeKind.SetVariable,
            new VariableBinding("局部写入", Type: PinKind.Boolean, Literal: "False"));
        graph.AddNode(sink);
        graph.CreateConnection(entry.FindPin(pin.Id)!, sink.FindPin("input")!);
        Idle(w);
        OpenRow(view.FunctionListBox, function);
        DeletePin();
        Require(entry.Parameters.Count == 1 && graph.Connections.Any(c => c.SourcePin.Name == pin.Id) &&
            w.StatusTextBlock.Text.Contains("本图仍连接"), "A local wire was removed with its parameter.");
        Click(view.ShowOutputs);
        Idle(w);
        Click(view.AddParameterButton);
        Idle(w);
        var output = graph.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.Single();
        OpenRow(view.GraphListBox, main);
        var call = new FunctionCallNodeViewModel("call", function.Id, "自定标题");
        call.ConfigurePins([pin], [output]);
        var target = new VariableNodeViewModel("writer", NodeKind.SetVariable,
            new VariableBinding("目标", Type: PinKind.Boolean, Literal: "False"));
        graph.AddNode(call);
        graph.AddNode(target);
        graph.CreateConnection(call.FindPin(output.Id)!, target.FindPin("input")!);
        var edge = graph.Connections.Single(c => c.SourcePin.Owner == call);
        // This clipboard is the editor's in-memory DTO, not the desktop clipboard.
        var copied = new NodeClipboardService();
        call.IsSelected = target.IsSelected = true;
        copied.CopySelectedNodes(graph.Nodes, graph.Connections);
        var pasted = copied.PasteNodesAt(default, session.NodeFactory.CreateNodeId, out var wires);
        Require(wires.Count == 1, "No call edge copied.");
        commands.Execute("断开参数", () => graph.RemoveConnection(edge));
        Idle(w);
        OpenRow(view.FunctionListBox, function);
        Click(view.ShowOutputs);
        Idle(w);
        DeletePin();
        OpenRow(view.GraphListBox, main);
        var refreshed = graph.Nodes.OfType<FunctionCallNodeViewModel>().Single();
        Require(refreshed.Title == "自定标题" && refreshed.OutputParameters.Count == 0,
            "A reopened caller kept an old pin or lost its label.");
        Require(!commands.Undo() && commands.UndoName == "断开参数" &&
            !ctx.NodeDragSelectionController.AllowPaste!(pasted, wires) && graph.Connections.All(c => c.SourcePin.Owner != refreshed),
            "A stale caller was restored from history or clipboard.");
        OpenRow(view.FunctionListBox, function);
        Require(commands.Undo(), "Missing definition undo.");
        OpenRow(view.GraphListBox, main);
        Require(commands.Undo() && ctx.NodeDragSelectionController.AllowPaste!(pasted, wires) &&
            graph.Connections.Any(c => c.SourcePin.Name == output.Id), "History retry failed.");
        var evt = new CustomEventNodeViewModel("event", "local-event");
        evt.AddParameter();
        var invoke = new CustomEventCallNodeViewModel("invoke", evt.CustomEventId, "调用事件");
        invoke.ConfigurePins(evt.Parameters);
        graph.AddNode(evt);
        graph.AddNode(invoke);
        ctx.SelectNode(evt);
        Idle(w);
        DeletePin();
        Require(evt.Parameters.Count == 0 && invoke.InputParameters.Count == 0, "The event caller was stale.");
        Require(commands.Undo() && graph.Nodes.OfType<CustomEventCallNodeViewModel>().Single().InputParameters.Count == 1,
            "Undo lost event input.");
        Require(saved.AsSpan().SequenceEqual(File.ReadAllBytes(library.LibraryPath)),
            "The exercise changed the user's saved library.");
        Console.WriteLine("PASS practice: local wires, parked history, stale clipboard, event call and caller caption");
    }
}
