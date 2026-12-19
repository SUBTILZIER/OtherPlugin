using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Services;

// Run in a separate STA process, not in the test runner's shared WPF application.
// Synthetic notifications target only our own test windows: no physical keyboard, mouse, or live user library.
internal static partial class Program
{
    private static int _dialogs;
    private static string _name = "";

    [STAThread]
    private static int Main(string[] args)
    {
        string root = Path.Combine(ReleaseTestEnvironment.AllowedRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ReleaseTestEnvironment.MarkerFileName), ReleaseTestEnvironment.MarkerContent);
        Environment.SetEnvironmentVariable("AUTOMATION_STUDIO_LIBRARY_DIR", null);
        ApplicationPaths.ConfigureReleaseTestRoot(root);
        Require(new GraphLibraryService().LibraryPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Editor smoke must use its own data directory.");
        App? app = null;
        try
        {
            if (args.Contains("--shutdown-guard"))
            {
                CheckShutdownGuard();
                return 0;
            }
            if (args.Contains("--run-clock"))
            {
                CheckRunClock();
                return 0;
            }
            app = CreateResourceHost();
            // Directly raised events need the same continuation context as Dispatcher.Run,
            // especially when an image inspector finishes loading during a layout switch.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var clean = new AppSettingsService().Load();
            Require(clean.ThemeMode == AppThemeMode.Light && clean.AccentColor == "#383D43",
                "First start should load light graphite.");
            byte[]? recoveryBaseline = args.Contains("--recovery") ? SeedRecovery() : null;
            var window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000,
                ShowActivated = false, ShowInTaskbar = false, Opacity = 0
            };
            window.Show();
            Idle(window);
            Require(((SolidColorBrush)window.FindResource("AccentBrush")).Color.ToString() == "#FF383D43" &&
                ((SolidColorBrush)window.FindResource("EditorCanvasBackgroundBrush")).Color.ToString() == "#FFE5E5E4",
                "Startup resources do not match light graphite.");
            if (recoveryBaseline != null)
            {
                CheckRecovery(window, recoveryBaseline);
                return 0;
            }
            Capture(window, "FirstLaunch");
            if (args.Contains("--courses"))
            {
                CheckCourses(window);
                return 0;
            }
            if (args.Contains("--loops"))
            {
                CheckLoopSampling(window);
                return 0;
            }
            if (args.Contains("--ime"))
            {
                CheckCanvasIme(window);
                return 0;
            }
            if (args.Contains("--blueprints"))
            {
                CheckBlueprints(window);
                return 0;
            }
            if (args.Contains("--picker"))
            {
                CheckFrozenColor(window, window, repetitions: 12);
                return 0;
            }
            if (args.Contains("--runtime-dialog"))
            {
                CheckRuntimeDialogs(window);
                return 0;
            }
            if (args.Contains("--save-recovery"))
            {
                CheckSaveRecovery(window);
                return 0;
            }
            if (args.Contains("--hotkey-lifetime"))
            {
                CheckHotkeyLifetime(window);
                return 0;
            }
            if (args.Contains("--hotkey-conflicts"))
            {
                CheckHotkeyConflicts(window);
                return 0;
            }
            if (args.Contains("--keyboard"))
            {
                CheckKeyboard(window);
                return 0;
            }
            if (args.FirstOrDefault() == "--endurance")
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(RespondToDialog));
                CheckEndurance(window, int.Parse(args[1]), args.Length > 2 ? int.Parse(args[2]) : 60, args.Contains("--logs"));
                return 0;
            }
            if (args.Contains("--logs"))
            {
                CheckLogs(window);
                return 0;
            }
            if (args.Contains("--docks"))
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(RespondToDialog));
                CheckIndependentDocks(window);
                return 0;
            }
            if (args.Contains("--variables"))
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(RespondToDialog));
                CheckVariableDetails(window);
                return 0;
            }
            if (args.Contains("--call-signatures"))
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(RespondToDialog));
                CheckCallSignatures(window);
                return 0;
            }
            if (args.Contains("--workbench"))
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(RespondToDialog));
                CheckWorkbench(window);
                return 0;
            }
            CheckAccentPresets(window);
            Console.WriteLine("PASS clean startup: Light / #383D43");
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(RespondToDialog));
            window.OpenLesson(Lessons.All.Single(l => l.Number == 7), false);
            Idle(window);
            var session = window.EditorSessions.Single(s => s.IsActive);
            var view = session.Surface!;
            var context = session.SurfaceContext!;
            var main = session.GraphListItems.Single();
            int nodes = session.Nodes.Count;
            Require(nodes > 0 && session.ContentAsset.IsPractice, "Missing practice graph.");
            view.SetPanel(true, true);
            Idle(window);

            foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
            {
                AppThemeService.Apply(new AppSettings { ThemeMode = theme });
                Idle(window);
                var addFunction = Visuals<Button>(view.FunctionPanel)
                    .Single(b => AutomationProperties.GetName(b) == "新增函数");
                Click(addFunction);
                Idle(window);
                session.FunctionListItems.Single().IsEditing = false;
                var list = view.FunctionListBox;
                list.Focus();
                Idle(window);
                if (theme == AppThemeMode.Dark)
                {
                    list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Delete)
                        { RoutedEvent = Keyboard.KeyDownEvent });
                }
                else
                {
                    var menu = list.ContextMenu;
                    menu.PlacementTarget = list;
                    menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "删除"))
                        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                Idle(window);
                Require(session.FunctionListItems.Count == 0 && context.ActiveAssetController?.ActiveItem == main &&
                        session.Nodes.Count == nodes && view.GraphListBox.SelectedItem == main, "Orphaned canvas after deletion.");
                Require(window.AddNodeButton.IsEnabled && window.CodeButton.IsEnabled &&
                        view.NewVariableButton.IsEnabled && view.NewVariableButton.IsVisible, "Graph commands are unavailable.");
                _name = "回归" + theme;
                int before = _dialogs;
                var plus = view.NewVariableButton;
                plus.BringIntoView();
                Idle(window);
                var center = plus.TranslatePoint(new Point(plus.ActualWidth / 2, plus.ActualHeight / 2), window);
                var hit = window.InputHitTest(center) as DependencyObject;
                Require(hit == plus || hit is not null && plus.IsAncestorOf(hit), "Variable + is obscured.");
                Click(plus);
                Idle(window);
                Require(_dialogs == before + 1 && session.EditorService.Variables.Any(v => v.Name == _name) &&
                        view.VariableList.Items.Count == _dialogs, "Variable creation failed.");
                foreach (var tag in new[] { "Get", "Set" })
                {
                    Click(Visuals<Button>(view.VariableList).First(b => Equals(b.Tag, tag)));
                    Idle(window);
                    Require(session.Nodes.Count == nodes + 1 && context.CommandService.Undo(), "Failed read/write or undo.");
                    Idle(window);
                }
                Require(context.CommandService.Undo() && context.CommandService.Redo(), "Variable edit history unavailable.");
                Require(session.Nodes.Count == nodes && window.ContentBrowserItems.Count == 0, "Practice altered library or graph.");
                Console.WriteLine($"PASS {theme}: delete last function, return to main, create variable, read/write, undo/redo");
            }
            // A personal copy must be independent of the still-open practice.
            window.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
            Idle(window);
            var personal = window.EditorSessions.Single(s => s.IsActive);
            var copy = personal.Surface!;
            copy.SetPanel(true, true);
            Idle(window);
            var personalMain = personal.GraphListItems.Single();
            Click(Visuals<Button>(copy.FunctionPanel).Single(b => AutomationProperties.GetName(b) == "新增函数"));
            Idle(window);
            var function = personal.FunctionListItems.Single();
            personal.SurfaceContext!.FunctionListController.DeleteSelected();
            Idle(window);
            Require(personal.FunctionListItems.Count == 0 && window.UndoButton.IsEnabled, "Missing function history.");
            Click(window.UndoButton);
            Idle(window);
            Require(personal.FunctionListItems.Single().Id == function.Id, "Undo changed function identity.");
            Click(window.RedoButton);
            Idle(window);
            Require(personal.FunctionListItems.Count == 0, "Redo failed.");
            var trash = new AssetRecovery(new GraphLibraryService().LibraryPath);
            Require(trash.Ids().Select(trash.Read).Any(t => t.Graph?.Item.Id == function.Id),
                "Deleted function missing from bin.");
            _name = "仅个人脚本";
            Click(copy.NewVariableButton);
            Idle(window);
            Require(personal.SurfaceContext.ActiveAssetController?.ActiveItem == personalMain &&
                    personal.EditorService.Variables.Single().Name == _name &&
                    session.EditorService.Variables.Count == 2 && window.ContentBrowserItems.Count == 1,
                "Practice and script were not isolated.");
            Console.WriteLine("PASS independent personal script, return to main, independent variable lists");
            window.OpenLesson(Lessons.All.Single(l => l.Number == 25), false);
            Idle(window);
            var caller = window.EditorSessions.Single(s => s.IsActive);
            caller.Surface!.FunctionListBox.SelectedItem = caller.FunctionListItems.Single();
            caller.SurfaceContext!.FunctionListController.DeleteSelected();
            Idle(window);
            Require(caller.FunctionListItems.Count == 1 && window.IssueList.Items.Count == 1 &&
                window.IssueDetails.Text.Contains("调用"),
                $"Reference check: remaining={caller.FunctionListItems.Count}, rows={window.IssueList.Items.Count}, " +
                $"status={window.StatusTextBlock.Text}, details={window.IssueDetails.Text}");
            Console.WriteLine("PASS function reference protection, toolbar undo/redo and recycle receipt");
            CheckInspectorActions(window);
            bool capture = !args.Contains("--no-pointer-capture");
            if (capture) CheckVariableDrag(window);
            else Console.WriteLine("SKIP pointer capture: variable drag and panel drag/drop (non-interactive session)");
            CheckColorWorkspace(window);
            CheckAssetWorkspace(window);
            CheckDocking(window, capture);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            if (app != null) app.Shutdown();
            else AutomationStudioWpf.Logging.Logger.FinishFileWrites(TimeSpan.FromSeconds(3));
            // This process created the unique, marked directory above.
            if (ApplicationPaths.ReleaseTestRoot == root) Directory.Delete(root, recursive: true);
        }
    }

    private static void CheckAccentPresets(MainWindow window)
    {
        string[] names = ["石墨", "海蓝", "松石", "松绿", "苔青", "赭金", "豆沙"];
        string[] colors = ["#383D43", "#226392", "#087B72", "#28754E", "#6A793E", "#AC7326", "#9D5B67"];
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            var settings = new AppSettings { ThemeMode = theme };
            settings.Normalize();
            AppThemeService.Apply(settings);
            var dialog = new AutomationStudioWpf.Interaction.SettingsWindow(window, settings, _ => false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000,
                ShowActivated = false, ShowInTaskbar = false, Opacity = 0
            };
            dialog.Show();
            Idle(dialog);
            var buttons = Visuals<Button>(dialog).Where(b => AutomationProperties.GetName(b).StartsWith("强调色：")).ToArray();
            Require(buttons.Length == colors.Length, "Unexpected accent preset count.");
            var hex = Visuals<TextBox>(dialog).Single(b => AutomationProperties.GetName(b) == "强调色颜色值");
            if (theme == AppThemeMode.Light) Require(hex.Text == "#383D43", "Default must stay graphite.");
            for (int i = 0; i < colors.Length; i++)
            {
                var b = buttons[i];
                Require(b.IsVisible && AutomationProperties.GetName(b) == "强调色：" + names[i] &&
                    b.Content is System.Windows.Shapes.Ellipse { Fill: SolidColorBrush brush } &&
                    AppThemeService.ToHex(brush.Color) == colors[i], $"Swatch {i + 1} mismatch.");
                Click(b);
                Idle(dialog);
                Require(hex.Text == colors[i], $"Accent {names[i]} did not set its HEX.");
                if (names[i] == "豆沙")
                {
                    Thread.Sleep(130);
                    Idle(dialog);
                    Capture(dialog, "Shanhai" + theme);
                }
            }
            dialog.Close();
            Idle(window);
            Require(settings.AccentColor == AppThemeService.DefaultAccent(theme), "Preview altered saved preferences.");
            Console.WriteLine($"PASS {theme}: all 7 Shanhai swatches and HEX, sea blue only at position 2, rose #9D5B67 at position 7");
        }
        AppThemeService.Apply(new AppSettings());
    }

    private static void CheckInspectorActions(MainWindow window)
    {
        window.OpenLesson(Lessons.All.Single(l => l.Number == 1), false);
        Idle(window);
        var session = window.EditorSessions.Single(s => s.IsActive);
        var ctx = session.SurfaceContext!;
        var view = session.Surface!;
        var find = session.Nodes.OfType<FindImageNodeViewModel>().Single();
        ctx.SelectNode(find);
        Idle(window);
        bool ShowsMatches() => Visuals<Button>(view.GraphViewport).Any(b =>
            b.DataContext == find.FindPin("matches") && b.IsVisible);
        Require(view.MatchCountBox.IsVisible && view.TestImageButton.IsVisible && !ShowsMatches(),
            "Single-target properties or pin visibility regressed.");
        view.MatchCountBox.SelectedIndex = 2;
        Idle(window);
        Require(find.MaxMatches == 3 && ShowsMatches(), "Missing multi-target output.");
        view.MatchCountBox.SelectedIndex = 0;
        Idle(window);
        Require(!ShowsMatches(), "Unwired array remained visible.");

        foreach (var kind in new[] { NodeKind.FindImage, NodeKind.WaitImage, NodeKind.PrintLog,
            NodeKind.Delay, NodeKind.ForLoop, NodeKind.StringConcat, NodeKind.FormatText, NodeKind.TextSplit, NodeKind.MakeArray })
        {
            var node = session.Nodes.FirstOrDefault(n => n.NodeKind == kind);
            if (node == null)
            {
                window.AddFromHandbook(kind);
                node = session.Nodes.Last(n => n.NodeKind == kind);
            }
            ctx.SelectNode(node);
            Idle(window);
            Require(!Visuals<Button>(view.InspectorPanel).Any(b => b.IsVisible && b.Name is
                "EachAction" or "RangeAction" or "FormatShortcut" or "FormatExample" or "ConvertLoop" or
                "NumericSourceButton" or "NumericSourceOptions" or "ConnectImageActionButton"), $"Preset button on {kind}.");
            var menu = view.ConversionMenu(view.GraphViewport, node);
            if (kind is not (NodeKind.ForLoop or NodeKind.StringConcat))
            {
                Require(menu is null, $"Unexpected conversion menu: {kind}.");
                continue;
            }
            var to = kind == NodeKind.ForLoop ? NodeKind.ForRange : NodeKind.FormatText;
            menu!.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Idle(window);
            Require(session.Nodes.Any(n => n.Id == node.Id && n.NodeKind == to), $"Conversion failed: {kind}.");
            Require(ctx.CommandService.Undo(), "Conversion did not record undo.");
            Idle(window);
            Require(session.Nodes.Any(n => n.Id == node.Id && n.NodeKind == kind), "Undo did not restore original.");
        }
        Console.WriteLine("PASS compact properties, target count, output visibility and reversible context conversions");
    }

    private static void CheckAssetWorkspace(MainWindow window)
    {
        window.ContentBrowserItems.Add(new ContentAssetViewModel { Name = "图像工具", Kind = ContentAssetKind.FunctionLibrary });
        foreach (var name in new[] { "图像识别", "键鼠操作", "文本处理", "流程控制", "公共函数" })
            window.ContentBrowserItems.Add(new ContentAssetViewModel { Name = name, Kind = ContentAssetKind.Folder });
        window.OpenLesson(Lessons.All.Single(l => l.Number == 1), true);
        Idle(window);
        var active = window.EditorSessions.Single(s => s.IsActive);
        if (window.RightDockRail.IsVisible) Click(window.CloseLogButton);
        Idle(window);
        active.SurfaceContext!.SelectNode(active.Nodes.OfType<FindImageNodeViewModel>().First());
        var asset = active.ContentAsset;
        var list = window.ContentBrowserListBox;
        if (!list.IsVisible) Click(window.AssetsTab);
        Idle(window);
        list.SelectedItem = asset;
        Require(window.AssetFacets.IsVisible && !window.ContentTypeFilter.IsVisible, "Default type rail is missing.");
        var height = window.LogRow.ActualHeight;
        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(window);
            void ToggleResponse()
            {
                var toggle = Visuals<CheckBox>(list).Single(c => c.IsVisible && ReferenceEquals(c.DataContext, asset));
                bool initial = asset.IsScriptEnabled;
                var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(toggle);
                ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
                // TogglePattern only changes the value; a real button also raises Click.
                toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Idle(window);
                Require(asset.IsScriptEnabled != initial && toggle.IsChecked == asset.IsScriptEnabled &&
                    Equals(toggle.Content, asset.ResponseLabel) && toggle.ActualWidth >= (window.IsAssetList ? 96 : 36) &&
                    System.Windows.Data.BindingOperations.IsDataBound(toggle, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty),
                    "Response switch lost state or binding.");
            }
            Require(Visuals<AssetThumbnail>(list).Any(a => a.Asset?.Kind == ContentAssetKind.FunctionLibrary), "Library mark missing.");
            ToggleResponse();
            Capture(window, "Dock" + theme);
            Click(Visuals<Button>(window.FacetButtons).Single(b => Equals(b.Tag, "1")));
            Idle(window);
            Click(Visuals<Button>(window.FacetButtons).Single(b => Equals(b.Tag, "0")));
            Idle(window);
            list.SelectedItem = asset;
            Idle(window);
            ToggleResponse();
            Click(window.ViewModeButton);
            Idle(window);
            ToggleResponse();
            Capture(window, "List" + theme);
            ToggleResponse();
            Click(window.ViewModeButton);
            Idle(window);
            Console.WriteLine($"PASS {theme}: fixed marks and two-way switch actions in tiles and rows");
            Click(window.ExpandAssetsButton);
            Idle(window);
            Require(window.AssetsMaximized && window.AssetDetails.IsVisible && !window.EditorArea.IsVisible &&
                window.AssetPreview.Asset == asset && asset.EventGraphs.Count > 0 && window.FacetButtons.Orientation == Orientation.Horizontal &&
                window.AssetDetailName.Text == asset.Name && list.SelectedItem == asset, "Expanded preview lost its selection.");
            Capture(window, "Expanded" + theme);
            // Exercise inherited disabled brushes in the maximized browser.
            // The child panel's IsEnabled is owned by the live runtime toolbar;
            // dirty reconciliation reapplies it. See --docks for actual execution.
            window.DrawerBody.IsEnabled = false;
            Idle(window);
            Require(!list.IsEnabled && ReferenceEquals(list.Background, window.FindResource("EditorPanelElevatedBrush")) &&
                ReferenceEquals(window.ContentFolderListBox.Background, window.FindResource("EditorPanelBackgroundBrush")),
                $"Disabled browser: enabled={list.IsEnabled}, list={list.Background}, tree={window.ContentFolderListBox.Background}");
            window.DrawerBody.IsEnabled = true;
            Click(Visuals<Button>(window.FacetButtons).Single(b => Equals(b.Tag, "3")));
            Idle(window);
            Require(window.ContentTypeFilter.SelectedIndex == 3 && list.Items.Count == 5 &&
                !window.AssetPreview.IsVisible, "Folder filter or stale preview.");
            Click(Visuals<Button>(window.FacetButtons).Single(b => Equals(b.Tag, "0")));
            window.ContentSearchInput.Text = asset.Name;
            Idle(window);
            Require(list.Items.Count == 1, "Asset query failed.");
            list.SelectedItem = asset;
            Click(window.ViewModeButton);
            Idle(window);
            Require(window.IsAssetList && window.AssetPreview.Asset == asset, "List view lost selection.");
            Click(window.ExpandAssetsButton);
            Idle(window);
            Require(!window.AssetsMaximized && window.EditorArea.IsVisible && list.SelectedItem == asset &&
                window.ContentSearchInput.Text == asset.Name && Math.Abs(window.LogRow.ActualHeight - height) <= 1,
                "Restore lost height, query or selection.");
            Click(window.ViewModeButton);
            Click(window.ClearContentSearch);
            Idle(window);
            Console.WriteLine($"PASS {theme}: three columns, maximize, folder filter, search, list, selection, restore");
        }
        list.SelectedItems.Add(window.ContentBrowserItems.First(a => a.IsFolder));
        Click(window.AssetPageTab);
        Idle(window);
        Require(window.AssetsMaximized && list.SelectedItems.Count == 2 && !window.AssetDetailOpen.IsVisible,
            "Maximize lost multiple selection or exposes a single-asset action.");
        Click(window.RestoreAssetPage);
        Idle(window);
        Require(!window.AssetsMaximized && list.SelectedItems.Count == 2, "Restore lost multiple selection.");
        Click(window.LogTab);
        Idle(window);
        Click(window.AssetPageTab);
        Idle(window);
        Require(window.AssetsMaximized && !window.LogPanel.IsVisible && list.IsVisible, "Page did not cover log.");
        Click(window.AssetPageTab);
        Idle(window);
        Require(window.LogPanel.IsVisible && !list.IsVisible, "Temporary page replaced the pinned log.");
        Console.WriteLine("PASS multiselect, temporary asset page and pinned log restore");
        Click(window.SplitTab);
        window.Width = 854;
        window.Height = 570;
        Idle(window);
        Capture(window, "CompactCheck");
        Require(window.LogPanel.IsVisible && window.ContentTypeFilter.IsVisible && !window.AssetFacets.IsVisible,
            $"Split mode needs compact controls. log={window.LogPanel.IsVisible}, asset={window.AssetsPanel.IsVisible}, width={window.AssetsPanel.ActualWidth}, type={window.ContentTypeFilter.IsVisible}, facets={window.AssetFacets.IsVisible}");
        Capture(window, "Compact");
        list.UnselectAll();
        list.SelectedItem = asset;
        Click(window.ExpandAssetsButton);
        Idle(window);
        Require(window.AssetsMaximized && !window.LogPanel.IsVisible && window.AssetDetails.IsVisible,
            "Expanded over split failed.");
        Require(window.AssetDetailOpen.IsVisible && window.AssetPreview.Asset == asset, "Single-asset action missing.");
        Click(window.AssetDetailOpen);
        Idle(window);
        Require(!window.AssetsMaximized && window.LogPanel.IsVisible && list.IsVisible && window.EditorArea.IsVisible,
            "Opening a script should return to the pinned split.");
        Console.WriteLine("PASS compact split, maximize and return to editor");
        Click(window.AssetPageTab);
        Idle(window);
        var folder = window.ContentBrowserItems.First(x => x.IsFolder);
        list.UnselectAll();
        list.SelectedItem = folder;
        Click(window.AssetDetailOpen);
        Idle(window);
        Require(window.AssetsMaximized && list.Items.Count == 0 && window.ContentEmptyPanel.IsVisible &&
            window.AssetPreview.Asset == null, "Entering an empty folder opened the editor or retained stale selection.");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Idle(window);
        Require(!window.AssetsMaximized && window.LogPanel.IsVisible && window.ContentEmptyPanel.IsVisible,
            "Escape lost the folder or layout.");
        Console.WriteLine("PASS disabled browser colors, folder navigation and Esc restore");
    }

    private static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("NODEMEOW_SMOKE_IMAGES") is not { Length: > 0 } output) return;
        var view = (FrameworkElement)window.Content;
        var target = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth,
            (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(view);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(target));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        png.Save(file);
    }

    private static App CreateResourceHost()
    {
        // Use the shipped App.xaml without starting the production single-instance
        // coordinator. WPF queues its startup callback during Application construction.
        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        DispatcherOperation? startup = null;
        void Capture(object? sender, DispatcherHookEventArgs e)
        {
            if (e.Operation.Priority == DispatcherPriority.Send) startup ??= e.Operation;
        }
        hooks.OperationPosted += Capture;
        App app;
        try { app = new App(); }
        finally { hooks.OperationPosted -= Capture; }
        Require(startup?.Abort() == true, "Cannot isolate application startup.");
        app.InitializeComponent();
        return app;
    }

    private static void RespondToDialog(object sender, RoutedEventArgs e)
    {
        if (sender is not Window dialog || e.OriginalSource != dialog || dialog is MainWindow) return;
        dialog.Opacity = 0;
        if (dialog is FrameColorPicker or RunnerWindow or AutomationStudioWpf.Interaction.MousePickOverlayWindow || dialog.Tag as string == "color-smoke") return;
        dialog.Dispatcher.BeginInvoke(() =>
        {
            if (dialog is VariableEditorWindow editor)
            {
                _dialogs++;
                editor.NameBox.Text = _name;
                Click(editor.Confirm);
            }
            else if (dialog.Title == "删除函数")
                Click(Visuals<Button>(dialog).Single(b => Equals(b.Content, "删除")));
            if (dialog.IsVisible) dialog.Close();
        });
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var sub in Visuals<T>(child)) yield return sub;
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Idle(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
