using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    // Build an old-style draft (invalid keyboard name in an otherwise readable graph,
    // invalid uncommitted count). Never touch the real library or run the keyboard node.
    private static byte[] SeedRecovery()
    {
        Require(ApplicationPaths.IsReleaseTestMode, "Recovery probe must be isolated");
        var repo = new GraphLibraryService();
        var asset = new ContentAssetViewModel { Name = "恢复样例", IsScriptEnabled = false };
        var main = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        asset.EventGraphs.Add(main);
        repo.SaveContentLibrary([asset], asset.Id);
        var baseline = File.ReadAllBytes(repo.LibraryPath);
        var store = new WorkspaceRecoveryStore(repo.LibraryPath);
        store.SetBaseline();
        main.Graph.Nodes.Add(NodeSerializer.ToFileModel(new KeyboardNodeViewModel("legacy_keyboard")
            { Key = "Easda", OperationMode = PressReleaseMode.Press }));
        var draft = ScriptRunEdit.From(asset.RunSettings) with { Count = "半个数字" };
        store.Write(new GraphLibraryState { ContentAssets = [GraphLibraryMapper.ToContentAssetModel(asset)] },
            new Dictionary<string, ScriptRunEdit> { [asset.Id] = draft });
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, e) =>
        {
            if (sender is not Window dialog || e.OriginalSource != dialog || dialog is MainWindow) return;
            dialog.Opacity = 0;
            dialog.Dispatcher.BeginInvoke(() =>
            {
                if (dialog.Title == "恢复工作区")
                    Click(Visuals<Button>(dialog).Single(b => Equals(b.Content, "恢复草稿")));
                else if (dialog.IsVisible) dialog.Close();
            });
        }));
        return baseline;
    }

    private static void CheckRecovery(MainWindow w, byte[] baseline)
    {
        Until(w, () => w.ContentBrowserItems.Any(a => a.PendingRunEdit != null), "Recovery did not load.");
        var repo = new GraphLibraryService();
        var store = new WorkspaceRecoveryStore(repo.LibraryPath);
        var asset = w.ContentBrowserItems.Single();
        Require(asset.RunEditError != null && !asset.IsScriptEnabled && w.RunEditBadge.IsVisible,
            "Bad pending count lost on startup.");
        Click(w.SaveButton);
        Idle(w);
        Require(File.ReadAllBytes(repo.LibraryPath).SequenceEqual(baseline), "Failed validation overwrote the old saved version.");
        var session = w.EditorSessions.Single(s => s.IsActive);
        var settings = SettingsFor(w, session);
        var count = Visuals<TextBox>(settings).Single(t => AutomationProperties.GetName(t) == "循环次数");
        Require(count.Text == "半个数字", "Failed save discarded recovered text.");
        count.Text = "4";
        Idle(w);
        var key = session.Nodes.OfType<KeyboardNodeViewModel>().Single();
        var ctx = session.SurfaceContext!;
        ctx.SelectNode(key);
        Idle(w);
        var combo = Visuals<ComboBox>(session.Surface!.InspectorPanel)
            .Single(c => c.IsVisible && c.DataContext is InspectorFieldViewModel { Key: "key" });
        Require(combo.SelectedIndex < 0 && key.Key == "Easda" && key.OperationMode == PressReleaseMode.Press,
            "Loading an invalid key silently changed the old script.");
        combo.SelectedValue = "E";
        Idle(w);
        Click(w.SaveButton);
        Idle(w);
        var persisted = repo.LoadContentLibrary().Single();
        var restored = persisted.EventGraphs.Single().Graph.Nodes.Single(n => n.Id == "legacy_keyboard");
        Require(!store.HasDraft && persisted.RunSettings.LoopCount == 4 && !persisted.IsScriptEnabled &&
            restored.Key == "E" && restored.OperationMode == "Press", "Repair did not persist.");
        Require(w.Journal.Snapshot().Length == 0, "Recovery launched a script.");
        Console.WriteLine("PASS cold recovery: raw invalid settings and legacy key retained, saved library unchanged until repair, no run");
    }
}
