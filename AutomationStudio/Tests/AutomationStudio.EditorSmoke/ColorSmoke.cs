using System.Windows;
using System.Windows.Controls;
using AutomationStudioWpf;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckColorWorkspace(MainWindow window)
    {
        window.OpenLesson(Lessons.All.Single(l => l.Number == 2), false);
        Idle(window);
        Idle(window);
        var session = window.EditorSessions.Single(s => s.IsActive);
        var view = session.Surface!;
        var ctx = session.SurfaceContext!;
        var graph = session.EditorService;
        ctx.CanvasPanZoomController.ResetView();
        view.SetPanel(false, true);
        Idle(window);
        ctx.CanvasPanZoomController.ResetView();
        view.GraphPanTransform.X = -5000;
        view.GraphPanTransform.Y = -4000;
        var split = new ValueToolNodeViewModel("color-test-split", ValueToolCatalog.Find(NodeKind.BreakColor)!)
            { X = 5420, Y = 4100 };
        var combine = new ValueToolNodeViewModel("color-test-compose", ValueToolCatalog.Find(NodeKind.MakeColor)!)
            { X = 5030, Y = 4100 };
        graph.AddNode(split);
        graph.AddNode(combine);

        ColorField Field(NodeBaseViewModel node, bool compact)
        {
            Idle(window);
            var fields = Visuals<ColorField>(view).Where(f => f.IsVisible && f.Active && f.Compact == compact
                && f.Pin?.Owner == node).ToList();
            Require(fields.Count == 1, $"{node.Title}: found {fields.Count} visible fields, compact={compact}.");
            return fields.Single();
        }
        Button Swatch(ColorField f) => Visuals<Button>(f).Single(b => b.Name == "SwatchButton");
        FrameColorPicker OpenPicker(ColorField field)
        {
            var button = Swatch(field);
            Require(button.IsEnabled, "Swatch unexpectedly locked.");
            Click(button);
            Idle(window);
            var picker = Application.Current.Windows.OfType<FrameColorPicker>().Single();
            Require(!picker.Alpha.IsVisible && !picker.BackButton.IsVisible && picker.Slots.Children.Count == 4,
                "Unexpected frame settings on RGB picker.");
            return picker;
        }

        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            ctx.SelectNode(split);
            var chip = Field(split, true);
            var editor = Field(split, false);
            var palette = OpenPicker(chip);
            palette.HexBox.Text = "#123";
            Require(!palette.ApplyButton.IsEnabled, "Invalid HEX accepted.");
            palette.HexBox.Text = "#40CEA1";
            Idle(window);
            Require(palette.RBox.Text == "64" && palette.GBox.Text == "206" && palette.BBox.Text == "161",
                "HEX to RGB mismatch.");
            Require(chip.DisplayColor == palette.SelectedColor && editor.DisplayColor == palette.SelectedColor &&
                split.Default("color") == "#4FA3FF", $"Preview: {chip.DisplayColor} {editor.DisplayColor} {palette.SelectedColor} {editor.IsVisible} {palette.IsVisible} {split.Default("color")}");
            Capture(window, "Color" + theme);
            Capture(palette, "Picker" + theme);
            palette.Close();
            Idle(window);
            Require(AppThemeService.ToHex(chip.DisplayColor!.Value) == "#4FA3FF", "Cancel failed.");
            var input = OpenPicker(editor);
            input.RBox.Text = "255";
            input.GBox.Text = "128";
            input.BBox.Text = "17";
            Require(input.HexBox.Text == "#FF8011", "RGB to HEX mismatch.");
            Click(input.ApplyButton);
            Idle(window);
            Require(split.Default("color") == "#FF8011", "Inspector apply failed.");
            var reset = OpenPicker(Field(split, true));
            reset.HexBox.Text = "#4FA3FF";
            Click(reset.ApplyButton);
            Idle(window);
            Require(split.Default("color") == "#4FA3FF", "Chip apply failed.");
            Console.WriteLine($"PASS {theme}: canvas/inspector live preview, invalid HEX, RGB, dismiss and apply");
        }

        ctx.SelectNode(combine);
        var picker = OpenPicker(Field(combine, false));
        picker.HexBox.Text = "#010203";
        Require(combine.FindPin("b")!.LiteralText == "3" && combine.Default("b") == "0", "Draft RGB leaked into graph.");
        Click(picker.ApplyButton);
        Idle(window);
        Require(combine.Default("r") == "1" && combine.Default("g") == "2" && combine.Default("b") == "3", "MakeColor channels failed.");
        Require(ctx.CommandService.Undo(), "MakeColor undo failed.");
        Idle(window);
        combine = graph.Nodes.OfType<ValueToolNodeViewModel>().Single(n => n.Id == combine.Id);
        Require(combine.Default("r") == "0" && combine.Default("g") == "0" && combine.Default("b") == "0", "RGB should undo in a single command.");
        Require(ctx.CommandService.Redo(), "MakeColor redo failed.");
        Idle(window);
        combine = graph.Nodes.OfType<ValueToolNodeViewModel>().Single(n => n.Id == combine.Id);
        split = graph.Nodes.OfType<ValueToolNodeViewModel>().Single(n => n.Id == split.Id);
        graph.CreateConnection(combine.OutputPins[0], split.FindPin("color")!);
        ctx.SelectNode(split);
        var linked = Field(split, false);
        Require(!Swatch(linked).IsEnabled && !Swatch(Field(split, true)).IsEnabled &&
            AppThemeService.ToHex(linked.DisplayColor!.Value) == "#010203", "Linked field failed.");
        graph.ClearConnectionsForPin(split.FindPin("color")!);
        ctx.SelectNode(split);
        Require(Swatch(Field(split, false)).IsEnabled && split.Default("color") == "#4FA3FF", "Lost local color.");
        Console.WriteLine("PASS composition, single undo/redo, linked preview, disconnect restores default");
        foreach (var type in new[] { PinKind.Color, PinKind.ColorArray })
        {
            var draft = new VariableBinding("颜色", Type: type, Literal: type == PinKind.Color ? "#000000" : "[\"#012345\"]");
            var dialog = new VariableEditorWindow(draft, "颜色输入") { Owner = window, Tag = "color-smoke", Opacity = 0, ShowInTaskbar = false };
            dialog.Show();
            Idle(window);
            var field = Visuals<ColorField>(dialog).Single(x => x.IsVisible && x.Active);
            var edit = OpenPicker(field);
            edit.HexBox.Text = "#0E9F8A";
            Click(edit.ApplyButton);
            Idle(window);
            Click(dialog.Confirm);
            Idle(window);
            Require(dialog.Result?.Literal.Contains("#0E9F8A") == true, $"Color draft lost value: {type}, {dialog.Result?.Literal}");
        }
        var variable = new VariableNodeViewModel("setColor", NodeKind.SetVariable,
            new VariableBinding("颜色变量", Type: PinKind.Color, Literal: "#112233"));
        graph.AddNode(variable);
        ctx.SelectNode(variable);
        var color = OpenPicker(Field(variable, false));
        color.HexBox.Text = "#4512AB";
        Click(color.ApplyButton);
        Idle(window);
        Require(variable.Binding.Literal == "#4512AB" && Field(variable, true).DisplayColor == color.SelectedColor,
            "Variable SET not synchronized.");
        var make = new ValueToolNodeViewModel("arraycolor", ArrayToolCatalog.For(NodeKind.MakeArray, PinKind.ColorArray));
        graph.AddNode(make);
        ctx.SelectNode(make);
        Idle(window);
        var arrayFields = Visuals<ColorField>(view).Where(f => f.IsVisible && f.Active && !f.Compact && f.Pin?.Owner == make).ToList();
        Require(arrayFields.Count == 2, $"Color array expected two editable elements, got {arrayFields.Count}.");
        var element = OpenPicker(arrayFields[1]);
        element.HexBox.Text = "#125D7E";
        Click(element.ApplyButton);
        Idle(window);
        Require(make.Default("item_1") == "#125D7E" && make.Default("item_0") == "#FFFFFF", "Wrong array element changed.");
        Console.WriteLine("PASS color scalar, array drafts, variable SET and typed array pins");

        var entry = new CustomEventNodeViewModel("color-event") { Title = "颜色事件" };
        var argument = new GraphParameterDefinition { Name = "主色", Type = GraphParameterType.Color, DefaultValue = "#223344" };
        entry.Parameters.Add(argument);
        entry.SyncPins();
        graph.AddNode(entry);
        ctx.SelectNode(entry);
        var parameter = OpenPicker(Field(entry, false));
        parameter.HexBox.Text = "#44FFAA";
        Click(parameter.ApplyButton);
        Idle(window);
        Require(argument.DefaultValue == "#44FFAA", "Parameter default was lost.");
        var call = new CustomEventCallNodeViewModel("color-call", entry.CustomEventId, "调用颜色事件");
        call.ConfigurePins(entry.Parameters);
        graph.AddNode(call);
        ctx.SelectNode(call);
        var local = OpenPicker(Field(call, true));
        local.HexBox.Text = "#997744";
        Click(local.ApplyButton);
        Idle(window);
        Require(argument.DefaultValue == "#44FFAA" && call.InputParameters.Single().DefaultValue == "#997744",
            "Call value overwrote declaration or was lost.");
        var function = new FunctionCallNodeViewModel("func-call", "func", "函数调用");
        function.ConfigurePins([argument], []);
        graph.AddNode(function);
        ctx.SelectNode(function);
        var functionColor = OpenPicker(Field(function, false));
        functionColor.HexBox.Text = "#AFE901";
        Click(functionColor.ApplyButton);
        Idle(window);
        Require(function.InputParameters.Single().DefaultValue == "#AFE901", "Function call lost RGB.");
        Console.WriteLine("PASS declaration, custom event and function call color overrides");

        var frame = GraphFrames.Wrap(graph, [split], null, default);
        GraphFrames.Put(graph, frame);
        ctx.SelectNode(split);
        Idle(window);
        view.OpenFrameColorPicker(frame.Id);
        Idle(window);
        var framePicker = Application.Current.Windows.OfType<FrameColorPicker>().Single();
        Require(framePicker.Alpha.IsVisible && framePicker.BackButton.IsVisible, "Missing frame opacity.");
        framePicker.HexBox.Text = "#B886FF";
        framePicker.Alpha.Value = 37;
        Click((Button)framePicker.Slots.Children[0]);
        Click(framePicker.ApplyButton);
        Idle(window);
        var applied = GraphFrames.Find(graph, frame.Id);
        Require(applied?.CustomColor == "#B886FF" && applied.FillOpacityPercent == 37, "Frame did not commit.");
        ctx.SelectNode(split);
        var shared = OpenPicker(Field(split, false));
        Click((Button)shared.Slots.Children[0]);
        Require(shared.HexBox.Text == "#B886FF" && shared.FillPercent == 100, "RGB swatch leaked frame opacity.");
        Click(shared.ApplyButton);
        Idle(window);
        Require(split.Default("color") == "#B886FF", "Shared palette did not apply.");
        Console.WriteLine("PASS shared slots, frame opacity, node RGB isolation");
        CheckFrozenColor(window, view.FrameColor);

    }

    private static void CheckFrozenColor(MainWindow window, FrameworkElement anchor, int repetitions = 1)
    {
        string status = "";
        using var controller = new MousePickController(window, s => status = s, () => new System.IO.MemoryStream());
        using var image = new System.Drawing.Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        image.SetPixel(4, 5, System.Drawing.Color.FromArgb(16, 96, 250));
        var frame = ScreenPixelSampler.FromBitmap(new System.Drawing.Rectangle(-24000, -24000, 32, 32), image);
        image.SetPixel(4, 5, System.Drawing.Color.Black);
        FrameColorPicker Open()
        {
            var p = new FrameColorPicker(System.Windows.Media.Colors.White, null, anchor, new FramePickerSettings(), () => { }, controller)
                { Opacity = 0, ShowInTaskbar = false };
            p.Show();
            Idle(window);
            Require(p.IsVisible, $"Picker closed before pickup; anchor={anchor.IsVisible}, owner={window.IsVisible}");
            Require(!System.Windows.Input.InputMethod.GetIsInputMethodEnabled(p.Plane) &&
                !System.Windows.Input.InputMethod.GetIsInputMethodEnabled(p.HexBox), "Picker commands or HEX can enter IME composition");
            Require(!Press(p.HexBox, System.Windows.Input.Key.I), "HEX editing activated the picker");
            return p;
        }
        void WaitFor(Task task, string phase)
        {
            Until(window, () => task.IsCompleted, phase + ": picker did not complete");
            task.GetAwaiter().GetResult();
            Idle(window);
            Require(!controller.IsActive, phase + ": overlay remained active");
        }

        for (int i = 0; i < repetitions; ++i)
        {
            var picker = Open();
            foreach (bool cancel in new[] { false, true })
            {
                string phase = $"round={i + 1} cancel={cancel}";
                var task = picker.PickScreenAsync(() => [frame]);
                Until(window, () => controller.IsActive || task.IsCompleted, phase + ": overlay not ready");
                Require(controller.IsActive && !picker.IsVisible, $"{phase}: not suspended, active={controller.IsActive} shown={picker.IsVisible} owner={window.IsVisible} task={task.Status} status={status}");
                if (cancel) controller.Stop();
                else controller.Select(-23996, -23995);
                WaitFor(task, phase);
                Require(picker.IsVisible && picker.HexBox.Text == "#1060FA",
                    $"{phase}: visible={picker.IsVisible}, anchor={anchor.IsVisible}, owner={window.IsVisible}, hex={picker.HexBox.Text}");
            }
            picker.Close();
        }

        var retry = Open();
        retry.HexBox.Text = "#AC1093";
        WaitFor(retry.PickScreenAsync(() => []), "empty capture");
        Require(retry.IsVisible && retry.HexBox.Text == "#AC1093", "Capture failure lost draft");
        var pending = retry.PickScreenAsync(() => [frame]);
        Until(window, () => controller.IsActive, "Retry failed");
        retry.Close();
        WaitFor(pending, "close while sampling");
        Require(!retry.IsVisible, "Closed picker resurrected");
        var outside = Open();
        window.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
            0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
        Idle(window);
        Require(!outside.IsVisible, "Owner click did not dismiss the picker");
        Console.WriteLine($"PASS frozen eyedropper: {repetitions} select/cancel pairs, failed capture, retry, close during pickup");
    }
}
