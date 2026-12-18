using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckIndependentDocks(MainWindow w)
    {
        T Part<T>(bool right, string name) where T : class => w.DockPart<T>(right, name);
        void Choose(bool right, Drawer kind)
        {
            Click(Visuals<Button>(right ? w.RightDockRail : w.LeftDockRail).Single(b => Equals(b.Tag, kind)));
            Idle(w);
        }
        bool Visible(bool right, string name) => Part<FrameworkElement>(right, name).IsVisible;
        string Text(bool right) => new TextRange(Part<RichTextBox>(right,"LogRichTextBox").Document.ContentStart,
            Part<RichTextBox>(right,"LogRichTextBox").Document.ContentEnd).Text;
        w.Width = 1650;
        w.Height = 910;
        Idle(w);
        Require(Visible(false, "AssetsPanel") && Visible(true, "LogPanel") && w.RightDockRail.IsVisible &&
            Selector.GetIsSelected(w.PinDrawerButton) && !w.IssuesTab.IsVisible, "Wrong first launch layout");
        var left = Part<ListBox>(false, "ContentBrowserListBox");
        var right = Part<ListBox>(true, "ContentBrowserListBox");
        var folder = new ContentAssetViewModel { Name = "图像处理", Kind = ContentAssetKind.Folder };
        var library = new ContentAssetViewModel { Name = "坐标计算", Kind = ContentAssetKind.FunctionLibrary, IsDirty = true };
        library.Functions.Add(GraphStructureNormalizer.CreateFunctionGraph("偏移"));
        w.ContentBrowserItems.Add(folder);
        w.ContentBrowserItems.Add(library);
        w.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
        Idle(w);
        var a = w.EditorSessions.Single(s => s.IsActive);
        w.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
        Idle(w);
        var b = w.EditorSessions.Single(s => s.IsActive);
        a.ContentAsset.Name = "屏幕找图";
        b.ContentAsset.Name = "按键循环";
        Logger.Print("开始查找目标");
        Logger.Warn("第 1 次未命中");
        Logger.Print("已找到坐标 (620, 315)");
        Until(w, () => Text(true).Contains("620"), "Default log was not live");
        Require(Visible(false, "AssetsPanel") && left.Items.Count == 4, "Assets hidden after open");
        var repo = new GraphLibraryService();
        Click(w.SaveButton);
        Idle(w);
        var saved = repo.LoadContentLibrary();
        Require(saved.Count == 4 && saved.All(x => !x.IsDirty), "Initial save failed");
        var graph = b.EditorService;
        var history = b.SurfaceContext!.CommandService;
        var count = graph.Nodes.Count;
        history.Execute("测试修改", () => graph.AddNode(new VariableNodeViewModel("temp01", NodeKind.GetVariable,
            new VariableBinding("延迟", Type: PinKind.Integer, Literal: "12")) { X = 790, Y = 600 }));
        Until(w, () => b.ContentAsset.HasUnsavedChanges, "Edit did not mark the asset");
        Require(history.Undo(), "Undo missing");
        Until(w, () => !b.ContentAsset.HasUnsavedChanges && !b.IsDirty, "Undo to saved state left the star behind");
        Require(history.Redo(), "Redo missing");
        Until(w, () => b.ContentAsset.HasUnsavedChanges, "Redo did not restore star");
        var edit = ScriptRunEdit.From(a.ContentAsset.RunSettings);
        a.ContentAsset.SetRunEdit(edit with { Count = "7", Start = edit.Start with { Key = "F9" } });
        left.SelectedItem = b.ContentAsset;
        Click(Part<Button>(false, "SaveSelection"));
        Idle(w);
        saved = repo.LoadContentLibrary();
        Require(saved.Single(s => s.Id == b.ContentAsset.Id).EventGraphs.Single().Graph.Nodes.Count == count+1 &&
            !b.ContentAsset.HasUnsavedChanges && a.ContentAsset.HasUnsavedChanges &&
            saved.Single(s => s.Id == a.ContentAsset.Id).RunSettings.LoopCount != 7 &&
            saved.Single(s => s.Id == a.ContentAsset.Id).RunSettings.StartHotkey.Key != "F9",
            "Single save leaked or lost an edit: " + w.StatusTextBlock.Text);
        var draft = new WorkspaceRecoveryStore(repo.LibraryPath);
        var state = new WorkspaceRevision(draft.DraftPath,"draft",true).Read();
        Require(state.PendingRunEdits?[a.ContentAsset.Id].Count == "7", "Peer draft missing after partial save");
        Console.WriteLine("PASS undo to clean, redo, selected save isolates graph, hotkeys and peer recovery");
        library.Name = "坐标工具";
        library.IsDirty = true;
        w.ContentBrowserItems.Add(new ContentAssetViewModel { Name = "识别", ParentFolderId = folder.Id, IsDirty = true });
        Until(w, () => folder.ShowDirtyMark, "Dirty descendant did not mark folder");
        var dirtyFilter = Part<Button>(false,"DirtyFilter");
        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            var star = Visuals<Border>(left).Single(n => n.Name == "DirtyCorner" && n.DataContext == a.ContentAsset);
            var toggle = Visuals<CheckBox>(left).Single(n => n.Name == "TileResponse" && n.DataContext == a.ContentAsset);
            var card = (ListBoxItem)left.ItemContainerGenerator.ContainerFromItem(a.ContentAsset);
            var aPos = star.TranslatePoint(new Point(), card);
            var bPos = toggle.TranslatePoint(new Point(), card);
            Require(star.IsVisible && toggle.IsVisible && aPos.X < 12 && aPos.Y < 12 && bPos.Y < 12 &&
                bPos.X + toggle.ActualWidth > card.ActualWidth-14 && bPos.X > aPos.X+star.ActualWidth,
                $"Corner collision: {aPos} {bPos} width={card.ActualWidth}");
            Capture(w,"Default170"+theme);
        }
        Choose(true, Drawer.Assets);
        Require(left.IsVisible && right.IsVisible && !ReferenceEquals(left,right) && left.Items.Count == right.Items.Count,
            "Same-type selection did not preserve left bank");
        // Run only the isolated local text lesson with one delay. Regression:
        // both banks, not merely the last clicked one, must lock and recover.
        history.Execute("测试延迟", () => Require(graph.InsertExecutionNode(
            graph.Connections.First(c => c.SourcePin.IsExecution),
            new DelayNodeViewModel("localWait") { DelayMs = 1000, X = 560, Y = 120 }), "Failed to attach delay"));
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Click(w.RunGraphButton);
            Until(w, () => w.IsExecuting && !left.IsEnabled && !right.IsEnabled, "Both browsers must lock while running");
            foreach (bool side in new[] { false, true })
                Require(ReferenceEquals(Part<ListBox>(side, "ContentBrowserListBox").Background, w.FindResource("EditorPanelElevatedBrush")) &&
                    ReferenceEquals(Part<ListBox>(side, "ContentFolderListBox").Background, w.FindResource("EditorPanelBackgroundBrush")),
                    $"Disabled browser lost its theme: {theme} right={side}");
            Until(w, () => !w.IsExecuting && left.IsEnabled && right.IsEnabled, "Browsers did not unlock");
        }
        Require(history.Undo(), "Failed to remove delay");
        Until(w, () => !b.ContentAsset.HasUnsavedChanges, "Undo after running left a dirty graph");
        Console.WriteLine("PASS live delay: simultaneous browser lock and recovery, light + dark");
        var secondSearch = Part<TextBox>(true,"ContentSearchInput");
        secondSearch.Text = "按键";
        Click(Part<Button>(true,"ViewModeButton"));
        Idle(w);
        Require(right.Items.Count == 1 && left.Items.Count == 4 && left.ItemTemplate != right.ItemTemplate &&
            left.SelectedItem == b.ContentAsset, $"Search/list state leaked {left.Items.Count}/{right.Items.Count}");
        Click(dirtyFilter);
        Idle(w);
        Require(left.Items.Count == 3 && !left.Items.Contains(b.ContentAsset) && right.Items.Count == 1, "Dirty filter scope");
        Capture(w,"DualAssets170");
        Click(w.SwapDrawerButton);
        Idle(w);
        Require(Part<ListBox>(false,"ContentBrowserListBox") == right && right.Items.Count == 1 && left.Items.Count == 3,
            "Swap lost view identity");
        Click(w.SwapDrawerButton);
        Idle(w);
        left.SelectedItems.Clear();
        left.SelectedItems.Add(a.ContentAsset);
        left.SelectedItems.Add(library);
        Click(Part<Button>(false,"SaveSelection"));
        Idle(w);
        saved = repo.LoadContentLibrary();
        Require(saved.Single(s => s.Id == a.ContentAsset.Id).RunSettings.LoopCount == 7 &&
            saved.Any(x => x.Name == library.Name) && saved.All(s => s.Name != "识别") && left.Items.Count == 1 &&
            right.Items.Count == 1, "Multi-save or filtered refresh failed: " + w.StatusTextBlock.Text);
        Click(dirtyFilter);
        Idle(w);
        Console.WriteLine("PASS two real asset trees, isolated query, tile/list, stars, folder, unsaved filter, swap and multi-save");
        var rightBox = Part<TextBox>(true, "ContentSearchInput");
        rightBox.Text = folder.Name;
        Idle(w);
        rightBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(w), 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        Idle(w);
        Require(right.Items.Count == 1 && left.Items.Count == 4, "Folder navigation changed the wrong browser");
        w.ApplyContentAssetDrop([a.ContentAsset], folder, copy: true);
        Idle(w);
        Require(right.Items.Count == 2 && left.Items.Count == 4 && a.ContentAsset.ParentFolderId == null,
            "Copy to peer folder lost the source or failed to refresh the destination");
        w.ApplyContentAssetDrop([b.ContentAsset], folder, copy: false);
        Idle(w);
        Require(b.ContentAsset.ParentFolderId == folder.Id && !left.Items.Contains(b.ContentAsset) &&
            right.Items.Contains(b.ContentAsset), "Move to peer did not refresh both views");
        Click(w.SaveButton);
        Idle(w);
        var route = new EditorCommandRouter();
        var ctrl = System.Windows.Input.ModifierKeys.Control;
        var saveKey = route.Resolve(System.Windows.Input.Key.S, ctrl, false);
        Require(saveKey == EditorShortcutAction.SaveCurrent &&
            route.Resolve(System.Windows.Input.Key.S, ctrl | System.Windows.Input.ModifierKeys.Shift, true)
                == EditorShortcutAction.SaveAll, "Save shortcuts missing");
        var editA = ScriptRunEdit.From(a.ContentAsset.RunSettings);
        var editB = ScriptRunEdit.From(b.ContentAsset.RunSettings);
        a.ContentAsset.SetRunEdit(editA with { Count = "bad" });
        b.ContentAsset.SetRunEdit(editB with { Count = "12" });
        b.Surface!.GraphViewport.Focus();
        Idle(w);
        Require(w.ExecuteWorkbenchCommand(EditorShortcutAction.SaveCurrent), "Unrouted save current");
        Idle(w);
        saved = repo.LoadContentLibrary();
        Require(saved.Single(s => s.Id == b.ContentAsset.Id).RunSettings.LoopCount == 12 &&
            a.ContentAsset.RunEditError != null && !b.ContentAsset.HasUnsavedChanges, "Unrelated invalid run draft prevented saving current");
        var beforeFailure = File.ReadAllBytes(repo.LibraryPath);
        b.ContentAsset.SetRunEdit(editB with { Count = "13" });
        Require(!w.SaveAssets([b.ContentAsset, a.ContentAsset]) && b.ContentAsset.HasUnsavedChanges &&
            beforeFailure.SequenceEqual(File.ReadAllBytes(repo.LibraryPath)), "Failed multi-save wrote a subset or cleared a star");
        a.ContentAsset.SetRunEdit(null);
        Click(w.SaveButton);
        Idle(w);
        Require(!draft.HasDraft && !b.ContentAsset.HasUnsavedChanges && !folder.ShowDirtyMark, "Saving all did not clear the draft");
        Console.WriteLine("PASS cross-browser copy and move, save current, multi-save rejection, no stale draft");
        Choose(false,Drawer.Log);
        Choose(true,Drawer.Log);
        var leftWarn = Part<RadioButton>(false,"FilterWarnRadio");
        leftWarn.IsChecked = true;
        Idle(w);
        Until(w,()=>Text(false).Contains("未命中") && Text(true).Contains("620"),"Dual log delivery missing");
        Require(!Text(false).Contains("620") && Text(true).Contains("未命中"), "Two filters interfered");
        Capture(w,"DualLogs170");
        Click(Part<Button>(false,"ClearLogButton"));
        Logger.Warn("清空后新消息");
        Until(w,()=>Text(false).Contains("清空后新消息") && Text(true).Contains("清空后新消息"),"Cleared view did not resume");
        Require(!Text(false).Contains("未命中") && Text(true).Contains("未命中"), "Peer log was cleared");
        w.ShowIssues([new GraphValidationIssue(GraphValidationSeverity.Error, "找图缺少目标图片")], "编译", true);
        Idle(w);
        Require(Visible(false,"LogPanel") && Visible(true,"LogPanel") && w.IssuesTab.IsVisible, "Automatic check stole the active pane");
        Click(Part<Button>(true,"OutputIssues"));
        Idle(w);
        Require(Visible(false,"LogPanel") && Visible(true,"IssuesPanel") && Part<ListBox>(true,"IssueList").Items.Count == 1,
            "Log/check tabs unavailable");
        Capture(w,"Output170");
        Click(Part<Button>(true,"CloseIssuesButton"));
        Idle(w);
        Require(!w.RightDockRail.IsVisible && Visible(false,"LogPanel") && Text(false).Contains("清空后新消息"),
            "Close did not preserve the correct peer");
        Click(w.SplitTab);
        Idle(w);
        Require(w.LeftDockRail.IsVisible && Visible(true,"IssuesPanel"), "Reopen lost the selected channel");
        Console.WriteLine("PASS output tabs, per-copy severity and view clear, new entry delivery, badge, close and reopen");
        Choose(true,Drawer.Assets);
        Choose(false,Drawer.Assets);
        Part<TextBox>(false, "ContentSearchInput").Text = "工具";
        Idle(w);
        Until(w, () =>
        {
            var config = new AppSettingsService().Load();
            return config.PinnedDrawer == Drawer.Split && config.SplitPanels == new DrawerPair(Drawer.Assets,Drawer.Assets) &&
                config.LeftDock?.Search == "工具" && config.RightDock?.FolderId == folder.Id && config.RightDock.List;
        }, "Independent layout preferences were not saved");
        var reopened = new MainWindow { Left = -22000, Top = -22000, Width = 1550, Height = 880,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        reopened.Show();
        Idle(reopened);
        Require(reopened.DockPart<TextBox>(false, "ContentSearchInput").Text == "工具" &&
            reopened.DockPart<ListBox>(false, "ContentBrowserListBox").Items.Count == 1 &&
            reopened.DockPart<ListBox>(true, "ContentBrowserListBox").Items.Count == 3 &&
            reopened.DockPart<ListBox>(true, "ContentBrowserListBox").IsVisible,
            "Fresh window failed to restore independent paths, filter or split");
        Console.WriteLine("PASS fresh window restored both browsers, path, filter and list view");
    }
}
