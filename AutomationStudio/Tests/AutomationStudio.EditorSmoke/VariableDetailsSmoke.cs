using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckVariableDetails(MainWindow w)
    {
        w.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
        Idle(w);
        if (w.CloseAssetsButton.IsVisible) Click(w.CloseAssetsButton);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        var view = session.Surface!;
        var ctx = session.SurfaceContext!;
        var graph = session.EditorService;
        var main = session.GraphListItems.Single();
        view.SetPanel(true, true);
        view.SetPanel(false, false);
        var scalar = new VariableBinding("等待时间", VariableScope.Local, PinKind.Float, "1.25");
        var colors = new VariableBinding("主题色", VariableScope.Local, PinKind.ColorArray, "[\"#012345\",\"#227799\"]");
        var shared = new VariableBinding("计数", VariableScope.Script, PinKind.Integer, "12");
        graph.Variables.AddRange([scalar, colors, shared]);
        graph.AddNode(new VariableNodeViewModel("read", NodeKind.GetVariable, scalar) { X = 110, Y = 560 });
        graph.AddNode(new VariableNodeViewModel("write", NodeKind.SetVariable, scalar with { Literal = "8" }) { X = 450, Y = 560 });
        view.ApplyLayout(250, 400);
        ctx.FitGraphToView();
        ctx.SelectNode(session.Nodes.First());
        Idle(w);
        Border Row(string name) => Visuals<Border>(view.VariableList).Single(b =>
            b.Name == "VariableHandle" && AutomationProperties.GetName(b) == name);
        VariableEditorForm Form() => (VariableEditorForm)view.DefinitionHost.Content;
        void Pick(string name)
        {
            int count = session.Nodes.Count;
            var row = Row(name);
            row.BringIntoView();
            Idle(w);
            void MouseEvent(RoutedEvent route) => row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0,
                System.Windows.Input.MouseButton.Left) { RoutedEvent = route });
            MouseEvent(UIElement.PreviewMouseLeftButtonDownEvent);
            MouseEvent(UIElement.PreviewMouseLeftButtonUpEvent);
            Idle(w);
            Require(view.HasVariableSelection && view.VariableDetails.IsVisible && Form().NameBox.Text == name &&
                !view.ScriptPropertiesSummaryHost.IsVisible && !view.NodeBasicsSection.IsVisible &&
                session.Nodes.Count == count && !session.Nodes.Any(n => n.IsSelected) &&
                Equals(Row(name).Background, view.FindResource("EditorListSelectedBrush")),
                $"Bad details: {name} selection={view.HasVariableSelection} visible={view.VariableDetails.IsVisible}, " +
                $"script={view.ScriptPropertiesSummaryHost.IsVisible}, node={view.NodeBasicsSection.IsVisible}");
        }
        void CaptureDetails(string name)
        {
            if (Environment.GetEnvironmentVariable("NODEMEOW_SMOKE_IMAGES") is not { Length: > 0 } output) return;
            var details = view.VariableDetails;
            var bounds = new Rect(details.RenderSize);
            var image = new System.Windows.Media.DrawingVisual();
            using (var dc = image.RenderOpen())
            {
                dc.DrawRectangle(view.InspectorPanel.Background, null, bounds);
                var brush = new System.Windows.Media.VisualBrush(details)
                {
                    ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute, Viewbox = bounds,
                    Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left,
                    AlignmentY = System.Windows.Media.AlignmentY.Top
                };
                dc.DrawRectangle(brush, null, bounds);
            }
            var target = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(bounds.Width),
                (int)Math.Ceiling(bounds.Height), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            target.Render(image);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(target));
            using var stream = File.Create(Path.Combine(output, name + ".png"));
            png.Save(stream);
        }

        var example = new VariableBinding("变量1", VariableScope.Local, PinKind.Float, "0");
        graph.Variables.Add(example);
        graph.NotifyMetadataChanged();
        Idle(w);
        var before = ctx.CommandService.UndoName;
        view.ApplyLayout(250, 488);
        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Pick(example.Name);
            var inline = Form();
            Require(!inline.Actions.IsVisible && !inline.Message.IsVisible && inline.EditName.IsVisible &&
                !view.VariableReferencesExpander.IsExpanded && inline.ScopeDescription.Text.Contains("当前图表"),
                "Inline default state or scope hint is incorrect");
            Capture(w, "CompactVariable" + theme);
            CaptureDetails("Panel" + theme);
            Click(inline.EditName);
            Require(inline.NameBox.SelectedText == example.Name, "Pencil did not select the name");
            inline.NameBox.Text = "修改中";
            Idle(w);
            Require(inline.Actions.IsVisible && inline.Confirm.IsEnabled && inline.Cancel.IsEnabled, "Draft action row is missing");
            inline.AsArray.IsChecked = true;
            Idle(w);
            Require(inline.ArrayEditor.IsVisible && !inline.ScalarEditor.IsVisible, "Array toggle failed");
            inline.AsArray.IsChecked = false;
            inline.ScopeBox.SelectedIndex = 1;
            Idle(w);
            Require(inline.ScalarEditor.IsVisible && inline.ScopeDescription.Text.Contains("共享"), "Scalar/scope switch failed");
            view.ApplyLayout(245, 300);
            Idle(w);
            Require(inline.TypeBox.ActualWidth >= 148 && inline.AsArray.ActualWidth > 120 &&
                inline.AsArray.TranslatePoint(new Point(), inline).Y > inline.TypeBox.TranslatePoint(new Point(), inline).Y,
                "Narrow layout clips type or array control");
            Capture(w, "CompactNarrow" + theme);
            CaptureDetails("Narrow" + theme);
            Click(inline.Cancel);
            Idle(w);
            Require(Form().NameBox.Text == example.Name && !Form().Actions.IsVisible &&
                graph.Variables.Contains(example), "Cancel changed the definition");
            view.ApplyLayout(250, 488);
            Idle(w);
        }
        Console.WriteLine("PASS compact inspector, light/dark, 488/300, pencil, type, array, scope, dirty-only actions, rollback");
        Pick(scalar.Name);
        Require(ctx.CommandService.UndoName == before && view.DefinitionReferences.Items.Count == 2 &&
            !Form().TypeBox.IsEnabled && !view.HasPendingInput, "Selection changed history, type lock or references");
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Pick(scalar.Name);
            Capture(w, "Variable" + theme);
            Require(!view.VariableReferencesExpander.IsExpanded && !Form().Actions.IsVisible &&
                !Form().Message.IsVisible && Form().NameBox.FontSize >= 18, "Expected a clean compact initial state");
            view.VariableReferencesExpander.IsExpanded = true;
            Idle(w);
            Require(view.DefinitionReferences.IsVisible && view.DefinitionReferences.Items.Count == 2, "Missing expanded references");
            CaptureDetails("References" + theme);
            Click(Visuals<Button>(view.DefinitionReferences).Last());
            Idle(w);
            Require(!view.HasVariableSelection && session.Nodes.Single(n => n.IsSelected).Id == "write" &&
                view.VariableEditor.IsVisible, "Reference did not navigate to SET");
            Click(view.DefinitionAction);
            Idle(w);
            Require(view.VariableDetails.IsVisible && !view.VariableEditor.IsVisible, "Return to variable definition failed");
            ctx.SelectNode(null);
            Idle(w);
            Require(!view.HasVariableSelection && view.ScriptPropertiesSummaryHost.IsVisible, "Blank did not restore script settings");
        }
        Console.WriteLine("PASS light/dark click, reveal closed inspector, no node creation or undo, reference navigation, canvas deselection");
        Pick(scalar.Name);
        Form().NameBox.Text = "取消这次输入";
        Idle(w);
        Form().NameBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Idle(w);
        Require(Form().NameBox.Text == scalar.Name && !view.HasPendingInput, "Esc failed to cancel details");
        view.IsExecutionFrozen = true;
        Require(!Form().IsEnabled && view.HasVariableSelection, "Running graph left details editable");
        view.IsExecutionFrozen = false;
        Form().NameBox.Text = colors.Name;
        Idle(w);
        var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent };
        w.SaveButton.RaiseEvent(mouse);
        Require(mouse.Handled && !Form().Confirm.IsEnabled && graph.Variables[0] == scalar, "Duplicate was accepted");
        Form().NameBox.Text = "间隔";
        Form().ScalarBox.Text = "oops";
        Idle(w);
        Require(!view.FinishPendingInput(), "Invalid literal passed");
        Click(Form().Cancel);
        Idle(w);
        Require(Form().NameBox.Text == scalar.Name && Form().ScalarBox.Text == scalar.Literal, "Draft cancel lost original");
        Form().NameBox.Text = "间隔";
        Form().ScalarBox.Text = "3.5";
        Idle(w);
        Click(Form().Confirm);
        Idle(w);
        Require(graph.Variables[0].Name == "间隔" && graph.Variables[0].Literal == "3.5" &&
            graph.Nodes.OfType<VariableNodeViewModel>().All(n => n.Binding.Name == "间隔" && n.Binding.Literal == (n.IsWrite ? "8" : "3.5")),
            "Name, GET fallback or SET input lost");
        Require(ctx.CommandService.Undo(), "Missing undo");
        Idle(w);
        Require(graph.Variables[0] == scalar && Form().NameBox.Text == scalar.Name && ctx.CommandService.Redo(), "Undo lost selection");
        Idle(w);
        Require(Form().NameBox.Text == "间隔" && Form().ScalarBox.Text == "3.5", "Redo stale details");
        Console.WriteLine("PASS duplicate + bad number blocked, cancel, rename GET + SET, retain write input, undo/redo");
        var rowKey = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent };
        Row(colors.Name).RaiseEvent(rowKey);
        Idle(w);
        Require(rowKey.Handled && Form().NameBox.Text == colors.Name, "Keyboard selection did not open details");
        Pick(colors.Name);
        view.ApplyLayout(245, 300);
        Idle(w);
        Require(Visuals<TextBox>(Form()).Where(b => b.IsVisible && b.Name == "Cell").All(b => b.ActualWidth >= 85),
            "HEX fields clipped at minimum inspector width");
        view.ApplyLayout(245, 400);
        Idle(w);
        Capture(w, "VariableArray");
        CaptureDetails("PanelArray");
        var field = Visuals<ColorField>(Form()).First(c => c.IsVisible && c.Active);
        Click(Visuals<Button>(field).Single(b => b.Name == "SwatchButton"));
        Idle(w);
        var palette = Application.Current.Windows.OfType<FrameColorPicker>().Single();
        palette.HexBox.Text = "#0E9F8A";
        Click(palette.ApplyButton);
        Idle(w);
        Click(Form().AddRow);
        Idle(w);
        Require(view.FinishPendingInput() && graph.Variables[1].Literal.Contains("#0E9F8A") && Form().Elements.Items.Count == 3,
            "Inline palette or array update failed");
        Pick(shared.Name);
        Form().TypeBox.SelectedIndex = 3;
        Form().BoolBox.SelectedIndex = 1;
        Form().ScopeBox.SelectedIndex = 0;
        Idle(w);
        Click(w.SaveButton);
        Idle(w);
        Require(graph.Variables[2] is { Scope: VariableScope.Local, Type: PinKind.Boolean, Literal: "True" } &&
            File.Exists(new GraphLibraryService().LibraryPath) && !view.HasPendingInput, "Save All did not publish variable changes");
        Console.WriteLine("PASS inline color array picker, add row, type + scope + bool, Save All");
        Form().ScopeBox.SelectedIndex = 1;
        Idle(w);
        Click(Form().Confirm);
        Idle(w);
        // The main graph's undo stack was recorded before the function existed.
        // A later GET in that function must protect the declaration on both paths.
        Pick(shared.Name);
        Form().TypeBox.SelectedIndex = 0;
        Idle(w);
        Form().ScalarBox.Text = "17";
        Idle(w);
        Click(Form().Confirm);
        Idle(w);
        Click(Visuals<Button>(view.FunctionPanel).Single(b => AutomationProperties.GetName(b) == "新增函数"));
        Idle(w);
        var function = session.FunctionListItems.Single();
        function.IsEditing = false;
        Idle(w);
        Require(!view.HasVariableSelection, "Graph switch kept previous selection");
        Pick(shared.Name);
        Require(!Form().IsEnabled && view.DefinitionLink.IsVisible, "Shared definition editable in wrong graph");
        Click(Visuals<Button>(view.VariableList).First(b => Equals(b.Tag, "Get")));
        Idle(w);
        var created = session.Nodes.OfType<VariableNodeViewModel>().Single();
        Require(session.Nodes.Where(n => n != created).All(n => !new Rect(n.X, n.Y, n.Width, n.Height)
            .IntersectsWith(new Rect(created.X, created.Y, created.Width, created.Height))), "GET covered the function signature");
        Pick(shared.Name);
        Click(view.DefinitionLink);
        Idle(w);
        Require(ctx.ActiveAssetController?.ActiveItem == main && view.HasVariableSelection &&
            Form().NameBox.IsReadOnly && !Form().ScopeBox.IsEnabled && view.DefinitionReferences.Items.Count == 1, "Missing cross-graph lock");
        var commands = ctx.CommandService;
        string? nextUndo = commands.UndoName;
        Require(nextUndo == "修改变量" && !commands.Undo() && commands.UndoName == nextUndo,
            "Undo changed a referenced definition or consumed its history");
        Idle(w);
        var sharedNow = graph.Variables.Single(v => v.Name == shared.Name);
        var otherGet = function.Graph.Nodes.Single(n => n.Variable != null).Variable!;
        var runtime = new AutomationStudioWpf.Runtime.RuntimeVariables();
        runtime.Initialize(graph.Variables);
        Require(sharedNow.Type == PinKind.Integer && (long)runtime.Child().Read(otherGet) == 17 &&
            Form().NameBox.IsReadOnly && w.StatusTextBlock.Text.Contains(shared.Name),
            $"Rejected edit: {sharedNow}, read={runtime.Child().Read(otherGet)}, locked={Form().NameBox.IsReadOnly}, status={w.StatusTextBlock.Text}, tip={w.StatusTextBlock.ToolTip}");
        ctx.ActiveAssetController!.SnapshotActive();
        session.SaveToAsset();
        var check = AutomationStudioWpf.GraphCore.GraphWorkspaceReadModel.Create(w.ContentBrowserItems);
        Require(new GraphValidationService().ValidateWorkspace(check.Snapshot, check.DependencyIndex).Count == 0,
            "A rejected undo introduced a validation error");
        Console.WriteLine("PASS cross-graph undo: reference intact, history retained, child reads 17 and validation clean");
        view.VariableReferencesExpander.IsExpanded = true;
        Idle(w);
        Click(Visuals<Button>(view.DefinitionReferences).First());
        Idle(w);
        Require(ctx.ActiveAssetController?.ActiveItem == function && session.Nodes.OfType<VariableNodeViewModel>().Single().IsSelected,
            "Cross graph reference location failed");
        Console.WriteLine("PASS shared variable read-only, jump to owner, cross-graph reference protection and backlink");

        // Simulate an older GET fallback in a detached plan; do not start
        // the image matcher or edit the graph that the undo tests exercise.
        var preview = view.PreviewPlan();
        var stale = preview.Nodes.Single(n => n.NodeKind == NodeKind.GetVariable) with
        {
            Variable = sharedNow with { Literal = "74" }
        };
        var find = GraphRuntimeNode.ForFindImage("image", "找图", "", "", ImageSearchSourceMode.ManualImage,
            80, false, 0, 0, 0, 0);
        var sample = new GraphExecutionPlan([stale, find],
            [new(stale.Id, "value", PinKind.Integer, find.Id, AutomationStudioWpf.GraphCore.WaitInputs.Threshold, PinKind.Float)])
            { Variables = preview.Variables };
        Require(GraphRuntimeExecutor.PreviewImageInputs(sample, find.Id, default).SimilarityThresholdPercent == 17,
            "Image preview used a stale GET instead of the script declaration.");
        Console.WriteLine("PASS function image preview: live script threshold 17, not stale 74");

        void OpenRow(ListBox list, GraphListItemViewModel item)
        {
            list.ScrollIntoView(item);
            Idle(w);
            var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item);
            container.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Idle(w);
            Require(view.GraphDetails.IsVisible && !view.HasVariableSelection && view.GraphDetails.DataContext == item &&
                view.GraphNameEditor.Text == item.Name && view.InspectorOpen, $"Wrong details after click: {item.Name} visible={view.GraphDetails.IsVisible}, active={ctx.ActiveAssetController?.ActiveItem?.Name}, name={view.GraphNameEditor.Text}, var={view.HasVariableSelection}, ctx={view.GraphDetails.DataContext == item}, open={view.InspectorOpen}");
        }
        OpenRow(view.FunctionListBox, function);
        ctx.FunctionListController.RenameSelected();
        Idle(w);
        var beforeRename = function.Name;
        var nameEditor = Visuals<TextBox>(view.FunctionListBox).First(b => b.IsVisible);
        nameEditor.SetCurrentValue(TextBox.TextProperty, "应当撤销");
        nameEditor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), 0, Key.Escape)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Idle(w);
        Require(function.Name == beforeRename && !function.IsEditing && view.GraphNameEditor.Text == beforeRename,
            "Sidebar Escape did not restore graph name");
        Require(view.SignatureSwitch.IsVisible && view.AddParameterButton.IsVisible &&
            !view.NodeBasicsSection.IsVisible && view.ParameterInspectorTitle.Text == "输入", "Function inputs unavailable");
        view.GraphNameEditor.SetCurrentValue(TextBox.TextProperty, "计算用时");
        Require(view.FinishPendingInput() && function.Name == "计算用时" && view.GraphNameEditor.Text == function.Name, "Rename did not reach sidebar");
        ctx.ApplyInspectorChanges();
        Require(session.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Title == "计算用时开始",
            "Hidden node editor overwrote the function title");
        Click(view.AddParameterButton);
        Idle(w);
        Require(session.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Parameters.Count == 1 &&
            view.GraphDetails.IsVisible && view.ShowOutputs.IsVisible, "Input addition left graph details");
        Visuals<TextBox>(view.ParameterRowsPanel).First().Text = "需要等待";
        Click(view.ShowOutputs);
        Idle(w);
        Require(session.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Parameters.Single().Name == "需要等待",
            "Switch to outputs dropped input name");
        Click(view.AddParameterButton);
        Idle(w);
        Require(session.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.Count == 1 &&
            view.ParameterInspectorTitle.Text == "输出" && view.GraphDetailsSummary.Text == "输入 1   ·   输出 1",
            "Output addition failed: " + view.GraphDetailsSummary.Text);
        Capture(w, "FunctionDetails");
        view.GraphNameEditor.SetCurrentValue(TextBox.TextProperty, "合计耗时");
        Require(view.FinishPendingInput() && function.Name == "合计耗时", "Second rename failed");
        Idle(w);
        Require(ctx.CommandService.Undo(), "Output undo failed");
        Idle(w);
        Require(session.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Title == "合计耗时开始",
            "Structural undo rolled back the unrelated function title");
        Require(session.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.Count == 0 &&
            view.GraphDetails.IsVisible && ctx.CommandService.Redo(), "Undo lost function details");
        Idle(w);
        Require(session.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Title == "合计耗时开始",
            "Structural redo rolled back the unrelated function title");
        Click(w.SaveButton);
        Idle(w);
        var savedFunction = new GraphLibraryService().LoadContentLibrary().Single(a => a.Id == session.ContentAsset.Id)
            .Functions.Single(g => g.Id == function.Id);
        Require(savedFunction.Name == "合计耗时" && savedFunction.Graph.Name == savedFunction.Name &&
            savedFunction.Graph.Nodes.Single(n => n.NodeTypeKey == "function_entry").Title == "合计耗时开始",
            "Save/reload persisted the wrong entry title");
        Console.WriteLine("PASS signature undo/redo after rename, then disk reload");
        var inputs = graph.Nodes.OfType<FunctionEntryNodeViewModel>().Single().Parameters.ToArray();
        var outputs = graph.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.ToArray();
        OpenRow(view.GraphListBox, main);
        var call = new FunctionCallNodeViewModel("call", function.Id, function.Name);
        call.ConfigurePins(inputs, outputs);
        var writer = new VariableNodeViewModel("target", NodeKind.SetVariable,
            new VariableBinding("输出测试", Type: PinKind.Boolean, Literal: "False"));
        graph.AddNode(call);
        graph.AddNode(writer);
        graph.CreateConnection(call.FindPin(outputs.Single().Id)!, writer.FindPin("input")!);
        OpenRow(view.FunctionListBox, function);
        Click(view.ShowOutputs);
        Idle(w);
        Click(Visuals<Button>(view.ParameterRowsPanel).Single(b => Equals(b.Content, "×")));
        Idle(w);
        Require(graph.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.Count == 1 &&
            w.StatusTextBlock.Text.Contains("仍连接参数"), "Deleting an output silently invalidated the caller");
        var typeSelector = Visuals<ComboBox>(view.ParameterRowsPanel).First(b =>
            b.SelectedItem is ComboBoxItem { Tag: GraphParameterType });
        typeSelector.SelectedItem = typeSelector.Items.OfType<ComboBoxItem>().First(i => Equals(i.Tag, GraphParameterType.Integer));
        Idle(w);
        Require(typeSelector.SelectedItem is ComboBoxItem { Tag: GraphParameterType.Boolean } &&
            commands.UndoName == "添加参数" && !commands.Undo() && commands.UndoName == "添加参数",
            "Type switch or undo discarded a wired parameter");
        OpenRow(view.GraphListBox, main);
        var wire = graph.Connections.Single(c => c.SourcePin.Owner.Id == call.Id);
        graph.RemoveConnection(wire);
        OpenRow(view.FunctionListBox, function);
        Require(commands.Undo() && graph.Nodes.OfType<FunctionReturnNodeViewModel>().Single().Parameters.Count == 0 &&
            commands.Redo(), "Unwired caller should permit retrying the same undo");
        OpenRow(view.GraphListBox, main);
        Console.WriteLine("PASS connected caller: delete/type/undo blocked, disconnect then undo and redo");
        Pick(colors.Name);
        var remove = view.VariableMenu(Row(colors.Name), graph.Variables.Single(v => v.Name == colors.Name))
            .Items.OfType<MenuItem>().Single(i => Equals(i.Tag, "delete"));
        remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Idle(w);
        Require(!view.HasVariableSelection && view.ScriptPropertiesSummaryHost.IsVisible &&
            graph.Variables.All(v => v.Name != colors.Name), "Deleted variable left stale details");
        Require(ctx.CommandService.Undo(), "Missing variable delete history");
        Idle(w);
        Pick(colors.Name);
        Form().NameBox.Text = "填充色";
        Idle(w);
        var other = Row("间隔");
        other.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Idle(w);
        Require(Row("间隔") == other && graph.Variables.Any(v => v.Name == "填充色"), "Change of row discarded pending edit or hit target");
        Pick("间隔");
        OpenRow(view.GraphListBox, main);
        Require(view.ScriptPropertiesSummaryHost.IsVisible && view.RevealStart.IsVisible, "Main graph lost script settings");
        Click(view.RevealStart);
        Idle(w);
        Require(!view.GraphDetails.IsVisible && session.Nodes.OfType<StartNodeViewModel>().Single().IsSelected,
            "Start did not resolve");
        Click(Visuals<Button>(view.GraphSidebar).Single(b => AutomationProperties.GetName(b) == "新增图表"));
        Idle(w);
        var aux = session.GraphListItems.Last();
        aux.IsEditing = false;
        OpenRow(view.GraphListBox, aux);
        Require(view.HasAuxiliaryDetails && !view.ScriptPropertiesSummaryHost.IsVisible && !view.RevealStart.IsVisible,
            "Auxiliary graph showed script settings");
        Click(view.CreateEvent);
        Idle(w);
        var custom = session.Nodes.OfType<CustomEventNodeViewModel>().Single();
        OpenRow(view.GraphListBox, aux);
        Click(Visuals<Button>(view.EventLinks).Single());
        Idle(w);
        Require(custom.IsSelected && view.AddParameterButton.IsVisible && !view.GraphDetails.IsVisible,
            "Event link failed to show parameter editor");
        Console.WriteLine("PASS graph reselection, name, function input/output, undo/redo, main start, auxiliary event creation + navigation");
        Console.WriteLine("PASS Esc, execution lock, keyboard, delete + undo, automatic placement, row switch and hidden title guard");
        var legacy = new VariableBinding("仅引用", VariableScope.Local, PinKind.Integer, "4");
        graph.AddNode(new VariableNodeViewModel("ref", NodeKind.GetVariable, legacy));
        Idle(w);
        Pick(legacy.Name);
        Require(!Form().IsEnabled && view.DefinitionLink.IsVisible && !graph.Variables.Contains(legacy),
            "Legacy variable was silently materialized");
        _name = legacy.Name;
        Click(view.DefinitionLink);
        Idle(w);
        Require(view.HasVariableSelection && Form().IsEnabled && graph.Variables.Contains(legacy),
            "Legacy reference was not promoted to an editable definition");
        Console.WriteLine("PASS reference-only variable: explicit promotion then edit");
    }
}
