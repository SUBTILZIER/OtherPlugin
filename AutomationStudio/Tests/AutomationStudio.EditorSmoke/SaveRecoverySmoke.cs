using System.IO;
using System.Reflection;
using System.Windows.Controls;
using AutomationStudioWpf;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    // Run only against Program's disposable, marker-checked library. The fixture
    // never enables global input or sends a real desktop action.
    private static void CheckSaveRecovery(MainWindow window)
    {
        var repo = new GraphLibraryService();
        Require(ApplicationPaths.IsReleaseTestMode && repo.LibraryPath.StartsWith(
            ApplicationPaths.ReleaseTestRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Save recovery probe requires its isolated library.");
        var drafts = new WorkspaceRecoveryStore(repo.LibraryPath);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object?[] args) =>
            typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        ContentAssetViewModel Add(string name)
        {
            var asset = new ContentAssetViewModel { Name = name, IsScriptEnabled = false, IsDirty = true };
            asset.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("main"));
            window.ContentBrowserItems.Add(asset);
            return asset;
        }
        ContentAssetViewModel Live(string id) => window.ContentBrowserItems.Single(a => a.Id == id);
        ContentAssetViewModel Saved(string id) => repo.LoadContentLibrary().Single(a => a.Id == id);
        ContentAssetViewModel? Eligible(string id) => (ContentAssetViewModel?)Call("ListeningVersion", Live(id));
        void SaveAll()
        {
            Click(window.SaveButton);
            Idle(window);
            Require(!drafts.HasDraft, "Full save left a draft: " + window.StatusTextBlock.Text);
        }
        void Edit(string id, string count)
        {
            var asset = Live(id);
            var draft = ScriptRunEdit.From(asset.RunSettings) with { Count = count };
            Call("RememberRunEdit", asset, draft);
        }
        Guid Remove(params string[] ids)
        {
            var plan = ContentAssetDeletionPlanner.Build(window.ContentBrowserItems, ids.Select(Live), true);
            var batch = (TrashBatch)Call("MoveToTrash", plan)!;
            return batch.Id;
        }
        Guid Delete(params string[] ids)
        {
            var id = Remove(ids);
            SaveAll();
            return id;
        }
        void Restore(Guid id)
        {
            Call("RestoreDeleted", id);
            Idle(window);
            Require(drafts.HasDraft, "Restored content not retained for recovery");
        }
        bool OnDisk(Guid id) => new AssetRecovery(repo.LibraryPath).Ids().Contains(id);
        byte[] Formal() => File.ReadAllBytes(repo.LibraryPath);

        string a = Add("A").Id, b = Add("B").Id, c = Add("C").Id;
        Live(b).RunSettings.StartHotkey.Key = "F11"; // disabled script
        Live(c).IsScriptEnabled = true; // no key, tests eligibility without installing a hook
        SaveAll();
        Require(Eligible(c) is not null && Eligible(b) is null,
            "Initial published eligibility was not established.");
        var identical = Remove(a);
        Restore(identical);
        Call("ReconcileDirty");
        Require(Live(a).ShowDirtyMark && drafts.HasDraft && OnDisk(identical),
            "An identical restore must remain pending until explicitly saved.");
        Require(window.SaveAssets([Live(a)]) && !OnDisk(identical) && !Live(a).ShowDirtyMark,
            "Saving an identical restore did not settle the recovery transaction.");
        var group = Delete(a, b);
        Restore(group);
        var baseline = Formal();
        Require(!window.SaveAssets([Live(a)]) && Formal().SequenceEqual(baseline) &&
                window.StatusTextBlock.Text.Contains("一起保存") && drafts.HasDraft && OnDisk(group),
            "Split a single recycle receipt, leaving the uncommitted peer inaccessible.");
        Edit(c, "3");
        Require(window.SaveAssets([Live(c)]) && Saved(c).RunSettings.LoopCount == 3 &&
                OnDisk(group) && drafts.HasDraft, "Unrelated save consumed the pending receipt.");
        baseline = Formal();
        using (File.Open(repo.LibraryPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Require(!window.SaveAssets([Live(a), Live(b)]), "A locked library was overwritten.");
        Require(Formal().SequenceEqual(baseline) && OnDisk(group) && drafts.HasDraft &&
                Live(a).HasUnsavedChanges && Live(b).HasUnsavedChanges,
            "A failed save consumed a receipt or cleared the draft.");
        Require(window.SaveAssets([Live(a), Live(b)]) && !OnDisk(group) &&
                !Saved(a).IsScriptEnabled && !Saved(b).IsScriptEnabled && !drafts.HasDraft,
            "Saving the entire group left a stale receipt or enabled a script.");
        Console.WriteLine("PASS split/peer/locked/full selected save; no duplicate receipts after reopening");

        var single = Delete(a);
        Restore(single);
        Call("ApplyAssetHistory", false);
        Require(!window.ContentBrowserItems.Any(x => x.Id == a), "Undo restore did not move the asset back.");
        Call("ApplyAssetHistory", true);
        Require(window.SaveAssets([Live(a)]) && !OnDisk(single) && !new AssetRecovery(repo.LibraryPath).Ids().Any(),
            "Undo/redo then partial save retained a duplicate receipt.");

        var crash = Delete(b);
        Restore(crash);
        Edit(c, "12");
        Require((bool)Call("TryCheckpointWorkspace", false, false)!, "Draft write failed.");
        var recovered = new WorkspaceRecoveryStore(repo.LibraryPath).Read()!;
        baseline = Formal();
        Require(Eligible(c)?.RunSettings.LoopCount == 3, "Pending edits replaced the active version.");
        Call("RestoreDraft", recovered);
        Idle(window);
        Require(window.ExecuteWorkbenchCommand(EditorShortcutAction.SaveCurrent) &&
                !window.SaveAssets([Live(c)]) && window.StatusTextBlock.Text.Contains("保存全部"),
            "Recovery should block both partial-save routes.");
        Require(Formal().SequenceEqual(baseline) && Live(c).PendingRunEdit?.Count == "12" &&
                !Live(b).IsScriptEnabled && Eligible(c) is null && Eligible(b) is null && OnDisk(crash) && drafts.HasDraft,
            "Restoring a draft modified the official library before Save All.");
        SaveAll();
        Require(Saved(c).RunSettings.LoopCount == 12 && !Saved(b).IsScriptEnabled &&
                Eligible(c)?.RunSettings.LoopCount == 12 && Eligible(b) is null && Saved(b).RunSettings.StartHotkey.Key == "F11" &&
                !OnDisk(crash) && window.Journal.Snapshot().Length == 0,
            "Full save after recovery did not settle the exact receipt.");
        Console.WriteLine("PASS undo/redo, recovered draft barrier, pending settings, disabled script and receipt retirement");

        var peer = Delete(a);
        window.Width = 1650;
        window.Height = 910;
        Idle(window);
        Click(Visuals<Button>(window.RightDockRail).Single(button => Equals(button.Tag, Drawer.Assets)));
        Idle(window);
        Button? Action(bool right, string text) => Visuals<Button>(window.DockPart<WrapPanel>(right, "ShelfCards"))
            .SingleOrDefault(button => Equals(button.Content, text));
        foreach (bool right in new[] { false, true })
        {
            var open = window.DockPart<Button>(right, "TrashShelfButton");
            Call("ActivateBank", Call("SourceBank", open));
            Click(open);
            Idle(window);
            Require(Action(right, "恢复")?.IsEnabled == true, "Missing recovery card in a dock.");
        }
        Click(Action(true, "恢复")!);
        Idle(window);
        Require(Action(false, "永久删除") == null && Action(false, "恢复") == null &&
            !window.DockPart<Button>(false, "ShelfEmptyTrash").IsEnabled && OnDisk(peer),
            "The other dock still allowed purging an uncommitted restoration.");
        SaveAll();
        Require(!OnDisk(peer), "Restored receipt did not retire on Save All.");
        Console.WriteLine("PASS peer recycle shelves, pending receipt protected until Save All");
    }
}
