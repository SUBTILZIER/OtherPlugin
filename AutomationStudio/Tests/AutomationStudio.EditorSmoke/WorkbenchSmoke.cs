using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using AutomationStudioWpf.Controls;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void Until(MainWindow window, Func<bool> condition, string message)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Idle(window);
            if (condition()) return;
            Thread.Sleep(10);
        } while (timer.Elapsed < TimeSpan.FromSeconds(8));
        throw new InvalidOperationException($"{message} (status: {window.StatusTextBlock.Text})");
    }

    private static void RouteKey(Window window, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(e);
        Idle(window);
        Require(e.Handled, $"Unhandled command {key}");
    }

    private static void CheckWorkbench(MainWindow window)
    {
        window.Width = 1500;
        window.Height = 900;
        var folder = new ContentAssetViewModel { Name = "工作目录", Kind = ContentAssetKind.Folder };
        var library = new ContentAssetViewModel { Name = "函数工具", Kind = ContentAssetKind.FunctionLibrary };
        library.Functions.Add(GraphStructureNormalizer.CreateFunctionGraph("计算"));
        window.ContentBrowserItems.Add(folder);
        window.ContentBrowserItems.Add(library);
        var lesson = Lessons.All.Single(l => l.Number == 7); // log only; no desktop interaction
        window.OpenLesson(lesson, true);
        Idle(window);
        var a = window.EditorSessions.Single(s => s.IsActive);
        window.OpenLesson(lesson, true);
        Idle(window);
        var b = window.EditorSessions.Single(s => s.IsActive);
        var list = window.ContentBrowserListBox;
        var aGraph = a.GraphListItems.Single().Id;
        var bGraph = b.GraphListItems.Single().Id;
        Require(aGraph != bGraph, "Expected two independent graphs.");
        void OpenBrowser(params ContentAssetViewModel[] selection)
        {
            if (!window.AssetsMaximized) Click(window.AssetPageTab);
            Idle(window);
            list.SelectedItems.Clear();
            foreach (var item in selection) list.SelectedItems.Add(item);
            Idle(window);
            Require(list.IsVisible && list.SelectedItems.Count == selection.Length, $"Cannot set browser selection: visible={list.IsVisible} active={window.ContentBrowserListBox==list} count={list.SelectedItems.Count}/{selection.Length} items={list.Items.Count} max={window.AssetsMaximized}.");
        }
        foreach (var invalid in new[] { Array.Empty<ContentAssetViewModel>(), [folder], [library], [a.ContentAsset, b.ContentAsset] })
        {
            OpenBrowser(invalid);
            foreach (var key in new[] { Key.F5, Key.F10, Key.F7 })
            {
                if (invalid.Length == 1 && invalid[0] == library && key == Key.F7) continue;
                RouteKey(window, key);
                Require(!window.IsExecuting && window.AssetsMaximized && b.IsActive &&
                    window.Journal.Snapshot().Length == 0, $"Background command escaped: {key}.");
            }
        }
        OpenBrowser(a.ContentAsset);
        Capture(window, "BrowserTarget");
        RouteKey(window, Key.F5);
        Until(window, () => !window.IsExecuting, "Trial never returned.");
        var steps = window.Journal.Snapshot();
        Require(!window.AssetsMaximized && a.IsActive && steps.Length > 0 &&
            steps.All(s => s.RootGraphId == aGraph), $"Trial did not select A. {window.StatusTextBlock.Text}");
        OpenBrowser(b.ContentAsset);
        RouteKey(window, Key.F7);
        Require(!window.AssetsMaximized && b.IsActive && window.Journal.Snapshot().Length == steps.Length,
            "Compile should target B without running it.");
        OpenBrowser(a.ContentAsset);
        window.Journal.Clear();
        RouteKey(window, Key.F10);
        Until(window, () => window.Journal.Snapshot().Any(s => s.State == StepState.Paused), "F10 did not pause.");
        Require(a.IsActive && window.Journal.Snapshot().All(s => s.RootGraphId == aGraph), "Debug targeted hidden script.");
        RouteKey(window, Key.Escape);
        Until(window, () => !window.IsExecuting, "Esc failed to stop debug.");
        OpenBrowser(library);
        RouteKey(window, Key.F7);
        Require(!window.AssetsMaximized && window.EditorSessions.Single(s => s.IsActive).ContentAsset == library,
            "F7 should compile the visible library.");
        OpenBrowser(b.ContentAsset);
        RouteKey(window, Key.F5);
        Until(window, () => !window.IsExecuting, "Trial from library did not return.");
        Require(b.IsActive && window.Journal.Snapshot().Last().RootGraphId == bGraph, "F5 from library did not use B.");
        Console.WriteLine("PASS maximized browser: F5/F7/F10, A/B targets, library, folder, empty and multi-selection, Esc");
        CheckPublication(window, a, b);
        CheckInputGuards(window);
    }

    private static ScriptPropertiesSummaryControl SettingsFor(MainWindow window, EditorSessionViewModel session)
    {
        var view = session.Surface!;
        view.SetPanel(true, true);
        session.SurfaceContext!.SelectNode(null);
        Idle(window);
        Require(window.TryShowScriptPropertiesInInspector(session, view), "Cannot show settings.");
        Idle(window);
        return (ScriptPropertiesSummaryControl)view.ScriptPropertiesSummaryHost.Content;
    }

    private static void CheckPublication(MainWindow window, EditorSessionViewModel a, EditorSessionViewModel b)
    {
        var asset = b.ContentAsset;
        var list = window.ContentBrowserListBox;
        var form = SettingsFor(window, b);
        TextBox Count() => Visuals<TextBox>(form).Single(t => AutomationProperties.GetName(t) == "循环次数");
        void Activate(EditorSessionViewModel session)
        {
            Click(window.AssetPageTab);
            Idle(window);
            list.SelectedItem = session.ContentAsset;
            Idle(window);
            Click(window.AssetDetailOpen);
            Idle(window);
            Require(session.IsActive, "Tab did not activate");
        }
        Click(window.SaveButton);
        Idle(window);
        Require(!asset.IsScriptEnabled && !asset.HasUnsavedChanges, "Lesson copies should stay disarmed.");
        Count().Text = "7";
        Idle(window);
        Require(asset.EditingSettings.LoopCount == 7 && asset.HasUnsavedChanges && b.IsDirty &&
            window.RunEditBadge.IsVisible, "Pending edit missing.");
        Activate(a);
        Activate(b);
        form = SettingsFor(window, b);
        Require(Count().Text == "7", "Tab switch lost auto draft");
        Click(Visuals<Button>(form).Single(c => Equals(c.Content, "还原参数")));
        Idle(window);
        Require(Count().Text == "1" && !asset.HasUnsavedChanges && !window.RunEditBadge.IsVisible, "Revert kept draft.");
        Count().Text = "0";
        Activate(a);
        Click(window.SaveButton);
        Idle(window);
        Require(b.IsActive && asset.RunEditError != null && window.StatusTextBlock.Text.Contains("正整数"),
            "Invalid draft did not reveal B: " + window.StatusTextBlock.Text);
        form = SettingsFor(window, b);
        Require(Count().Text == "0", "Failure discarded edit text");
        Count().Text = "3";
        Click(window.SaveButton);
        Idle(window);
        Require(!window.RunEditBadge.IsVisible && !asset.IsScriptEnabled && asset.RunSettings.LoopCount == 3 &&
                new GraphLibraryService().LoadContentLibrary().Single(x => x.Id == asset.Id).RunSettings.LoopCount == 3,
            "Save did not apply draft.");
        Count().Text = "5";
        Idle(window);
        Require(asset.SavedRunSummary == "运行 3 次" && asset.LiveLine == "运行 3 次" &&
            asset.PendingLine == "运行 5 次", "Published and draft counts were mixed.");
        window.RunOptionsButton.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Require(window.RunConfiguredItem.IsEnabled && window.RunConfiguredItem.Header.ToString()!.Contains("3"),
            "Manual action should use saved count even when disabled.");
        window.Journal.Clear();
        window.RunConfiguredItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Until(window, () => !window.IsExecuting, "Manual run never completed.");
        var steps = window.Journal.Snapshot();
        Require(steps.Select(s => s.RunId).Distinct().Count() == 3 && asset.EditingSettings.LoopCount == 5 &&
            !asset.IsScriptEnabled && steps.All(s => s.RootGraphId == b.GraphListItems.Single().Id),
            "Manual run did not separate draft from published version.");
        Console.WriteLine("PASS live run settings, switch, undo draft, invalid and recovery, disabled manual run uses saved 3 not draft 5");
        var noSelection = new RunnerWindow();
        Require(noSelection.Scripts.Items.Count == 2 && !noSelection.RunOnce.IsEnabled &&
            noSelection.Scripts.SelectedItem == null, "Runner must not guess which of multiple scripts to execute.");
        noSelection.Close();
        var unsaved = new RunnerWindow(new HashSet<string> { asset.Id }, "unsaved");
        Require(!unsaved.RunOnce.IsEnabled && unsaved.Scripts.SelectedItem == null, "Runner silently replaced unsaved script.");
        unsaved.Close();
        var runner = new RunnerWindow(new HashSet<string> { asset.Id }, asset.Id)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0
        };
        runner.Show();
        Idle(runner);
        Require(runner.Scripts.Items.Count == 1 && runner.RunOnce.IsEnabled, "Runner hid disabled script.");
        Click(runner.RunOnce);
        Until(window, () => runner.RunOnce.IsVisible, "Saved runner did not return.");
        Require(runner.Footer.Text.Contains("共 2 步"), "Runner must run one pass. " + runner.Details.Text);
        Capture(runner, "ManualRunner");
        runner.Close();
        Console.WriteLine("PASS runner can explicitly run disarmed saved scripts once");
        CheckConflictTarget(window, a, b);
    }

    private static void CheckConflictTarget(MainWindow w, EditorSessionViewModel a, EditorSessionViewModel b)
    {
        var unrelated = new ContentAssetViewModel { Name = "无关草稿", IsScriptEnabled = false };
        unrelated.SetRunEdit(ScriptRunEdit.From(unrelated.RunSettings) with { Count = "4" });
        w.ContentBrowserItems.Insert(0, unrelated);
        var start = ScriptRunEdit.From(a.ContentAsset.RunSettings);
        a.ContentAsset.IsScriptEnabled = b.ContentAsset.IsScriptEnabled = true;
        a.ContentAsset.SetRunEdit(start with { Start = start.Start with { Key = "F8" }, Stop = start.Stop with { Key = "F9" } });
        b.ContentAsset.SetRunEdit(start with { Start = start.Start with { Key = "F9", Count = "2" } });
        Click(w.SaveButton);
        Idle(w);
        Require(b.IsActive && w.StatusTextBlock.Text.Contains("终止键") && w.StatusTextBlock.Text.Contains("F9"),
            "Wrong conflict target: " + w.StatusTextBlock.Text);
        Require(a.ContentAsset.PendingRunEdit != null && b.ContentAsset.PendingRunEdit != null &&
            unrelated.PendingRunEdit != null && !new GraphLibraryService().LoadContentLibrary().Any(x => x.IsScriptEnabled),
            "Conflict partially published a batch.");
        foreach (var asset in new[] { a.ContentAsset, b.ContentAsset })
        {
            asset.IsScriptEnabled = false;
            asset.SetRunEdit(null);
        }
        w.ContentBrowserItems.Remove(unrelated);
        Console.WriteLine("PASS conflict targets actual edit instead of unrelated first pending script; no partial publish");
    }
}
