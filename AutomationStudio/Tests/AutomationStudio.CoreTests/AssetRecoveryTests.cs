using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class AssetRecoveryTests
{
    private sealed class Temp : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("node-recovery-").FullName;
        public string FileName => Path.Combine(Folder, "library.json");
        public void Dispose() => Directory.Delete(Folder, true);
    }

    private static ContentAssetViewModel Folder(string name) => new()
        { Kind = ContentAssetKind.Folder, Name = name, Id = Guid.NewGuid().ToString("N") };

    [STATestMethod]
    public void RestoreAfterRestartKeepsGraphKeysAndIncompleteSettingsButDisarmsTriggers()
    {
        using var temp = new Temp();
        var bin = new AssetRecovery(temp.FileName);
        var folder = Folder("组");
        var item = TestGraphFactory.Script("我的脚本");
        item.ParentFolderId = folder.Id;
        item.IsScriptEnabled = true;
        item.RunSettings.StartHotkey.Key = "F10";
        item.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("事件"));
        var edit = ScriptRunEdit.From(item.RunSettings) with { Seconds = "未填完" };
        var id = bin.Store([folder, item], "内容 / 组", [], new() { [item.Id] = edit }).Id;
        var oldId = item.EventGraphs[0].Id;
        item.EventGraphs.Clear();
        var reopened = new AssetRecovery(temp.FileName);
        var batch = reopened.Read(id);
        Assert.AreEqual(edit, batch.PendingEdits![item.Id]);
        var results = AssetRecovery.Materialize(batch, [Folder("组")]);
        Assert.AreEqual("组（恢复 1）", results[0].Name);
        Assert.AreEqual(folder.Id, results[1].ParentFolderId);
        Assert.AreEqual(oldId, results[1].EventGraphs.Single().Id);
        Assert.IsFalse(results[1].IsScriptEnabled);
        Assert.AreEqual("F10", results[1].RunSettings.StartHotkey.Key);
        Assert.IsTrue(results[1].IsDirty);
        reopened.MarkRestored(batch);
        Assert.IsEmpty(reopened.Ids().ToList());
        Assert.AreEqual(id, new AssetRecovery(temp.FileName).Ids().Single());
        reopened.ForgetPending();
        Assert.AreEqual(id, reopened.Ids().Single());
        reopened.MarkRestored(batch);
        reopened.CompleteSave(results);
        Assert.IsEmpty(new AssetRecovery(temp.FileName).Ids().ToList());
    }

    [STATestMethod]
    public void RefusesLiveIdOrGraphConflictAndRetainsReceipt()
    {
        using var temp = new Temp();
        var bin = new AssetRecovery(temp.FileName);
        var item = TestGraphFactory.Script("A");
        item.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("main"));
        var batch = bin.Store([item], "A", []);
        Assert.ThrowsExactly<InvalidOperationException>(() => AssetRecovery.Materialize(batch, [item]));
        var other = TestGraphFactory.Script("other");
        other.EventGraphs.Add(item.EventGraphs[0]);
        Assert.ThrowsExactly<InvalidOperationException>(() => AssetRecovery.Materialize(batch, [other]));
        Assert.AreEqual(batch.Id, bin.Ids().Single());
        batch.Items[0].ParentFolderId = "missing";
        Assert.IsNull(AssetRecovery.Materialize(batch, []).Single().ParentFolderId);
    }

    [TestMethod]
    public void FolderPromotionResolvesMultipleCollisionsBeforeDeletion()
    {
        var a = Folder("A"); var b = Folder("B"); var old = Folder("同名");
        var one = Folder("同名"); one.ParentFolderId = a.Id;
        var two = Folder("同名"); two.ParentFolderId = b.Id;
        ContentAssetViewModel[] all = [a,b,old,one,two];
        var plan = ContentAssetDeletionPlanner.Build(all, [a,b], deleteFolderContents: false);
        var after = AssetRecovery.PlanPromotions(all, plan);
        Assert.HasCount(2, after);
        Assert.AreEqual("同名1", after[one.Id].Name);
        Assert.AreEqual("同名2", after[two.Id].Name);
        Assert.IsNull(after[one.Id].Parent);
        Assert.AreEqual("同名", one.Name);
        Assert.AreEqual(b.Id, two.ParentFolderId);
    }

    [TestMethod]
    public void CyclicTrashAndUnwritableStorageLeaveSourceUntouched()
    {
        using var temp = new Temp();
        var a = Folder("A"); var b = Folder("B");
        a.ParentFolderId = b.Id;
        b.ParentFolderId = a.Id;
        var bin = new AssetRecovery(temp.FileName);
        var batch = bin.Store([a,b], "A", []);
        Assert.ThrowsExactly<InvalidDataException>(() => AssetRecovery.Materialize(batch, []));
        using var locked = new Temp();
        File.WriteAllText(Path.Combine(locked.Folder, "RecycleBin"), "occupied");
        Assert.Throws<IOException>(() => new AssetRecovery(locked.FileName).Store([a,b], "A", []));
        Assert.AreEqual(b.Id, a.ParentFolderId);
        Assert.AreEqual(a.Id, b.ParentFolderId);
    }

    [TestMethod]
    public void CancelledUndoDoesNotConsumeHistoryAndPurgingOnlyDropsRelatedEntries()
    {
        var history = new AssetHistory();
        var a = Folder("A");
        var id = Guid.NewGuid();
        history.Record(new("新建", [], [AssetPlace.Of(a)]));
        history.Record(new("删除", [AssetPlace.Of(a)], [], id));
        Assert.IsFalse(history.Apply(false, _ => null));
        Assert.AreEqual("删除", history.UndoName);
        Assert.IsTrue(history.Apply(false, c => c));
        Assert.AreEqual("删除", history.RedoName);
        history.Forget(id);
        Assert.IsNull(history.RedoName);
        Assert.AreEqual("新建", history.UndoName);
        Assert.IsTrue(history.Apply(false, c => c));
        history.Record(new("新操作", [], [AssetPlace.Of(Folder("B"))]));
        Assert.IsNull(history.RedoName);
    }

    [TestMethod]
    public void HistoryKeepsManualDraftAndCurrentPendingEditsOutsideCheckpointRotation()
    {
        using var temp = new Temp();
        var store = new WorkspaceRecoveryStore(temp.FileName);
        store.SetBaseline();
        var form = ScriptRunEdit.From(new ScriptRunSettings()) with { Count = "9." };
        var state = new GraphLibraryState { LastSelectedContentId = "source" };
        store.Write(state, new() { ["source"] = form });
        store.Discard(archive: true);
        for (var i = 0; i < 15; ++i)
        {
            Thread.Sleep(2);
            state.LastSelectedContentId = i.ToString();
            store.Checkpoint(state, new() { ["source"] = form }, i % 2 == 0);
        }
        var entries = store.Revisions().ToArray();
        Assert.HasCount(13, entries);
        var archived = entries.Single(s => s.Kind == "保留的草稿").Read();
        Assert.AreEqual("source", archived.Library.LastSelectedContentId);
        Assert.AreEqual(form, archived.PendingRunEdits!["source"]);
        Assert.AreEqual("14", entries.First(s => s.Kind == "编译前").Read().Library.LastSelectedContentId);
        Assert.AreEqual("13", entries.First(s => s.Kind == "恢复前").Read().Library.LastSelectedContentId);
        Assert.AreEqual(form, entries.First().Read().PendingRunEdits!["source"]);
        Assert.IsFalse(store.HasDraft);
        Assert.IsFalse(File.Exists(temp.FileName));
        Assert.IsEmpty(store.History().ToArray());
    }

    [STATestMethod]
    public void MigrationSeparatesOnlyUnchangedExamplesAndBacksUpTheOriginal()
    {
        using var temp = new Temp();
        var root = new ContentAssetViewModel { Id = DemoLibrary.RootId, Kind = ContentAssetKind.Folder, Name = "演示案例" };
        var original = new List<ContentAssetViewModel> { root };
        for (int i = 0; i < Lessons.Groups.Length; i++)
        {
            original.Add(new ContentAssetViewModel
            {
                Id = DemoLibrary.GroupId(i), ParentFolderId = root.Id,
                Kind = ContentAssetKind.Folder, Name = $"{i + 1:00} · {Lessons.Groups[i]}",
            });
        }
        // Reconstruct the actual 1.6.0 library, not lessons added after startup
        // seeding was removed.
        var originals = Lessons.All.Where(l => l.Number < 26).ToArray();
        Assert.HasCount(26, originals);
        foreach (var lesson in originals)
        {
            var dto = GraphLibraryMapper.ToContentAssetModel(DemoLibrary.Reference(lesson));
            dto.Id = lesson.AssetId;
            dto.ParentFolderId = DemoLibrary.GroupId(lesson.Group);
            original.Add(GraphLibraryMapper.ToContentAssetViewModel(dto));
        }
        var list = original.Select(a => GraphLibraryMapper.ToContentAssetViewModel(
            JsonSerializer.Deserialize<ContentAssetModel>(JsonSerializer.Serialize(GraphLibraryMapper.ToContentAssetModel(a)))!)).ToList();
        var scripts = list.Where(a => a.Kind == ContentAssetKind.Script).ToArray();
        scripts[0].Name = "用户版";
        scripts[1].EventGraphs[0].Graph.Nodes[0].X += 1;
        scripts[2].RunSettings.LoopCount = 4;
        scripts[3].IsScriptEnabled = true;
        var handmade = Folder("用户文件夹");
        handmade.ParentFolderId = DemoLibrary.GroupId(0);
        list.Add(handmade);
        File.WriteAllText(temp.FileName, "before");
        Assert.AreEqual(originals.Length - 4, LessonUpgrade.Separate(list, temp.FileName));
        Assert.IsTrue(list.Contains(handmade));
        Assert.IsTrue(scripts.Take(4).All(list.Contains));
        Assert.AreEqual("before", File.ReadAllText(temp.FileName + ".pre-1.6.1.bak"));
        Assert.AreEqual("before", File.ReadAllText(temp.FileName));
        Assert.AreEqual(0, LessonUpgrade.Separate(list, temp.FileName));
        var unedited = original.Select(a => GraphLibraryMapper.ToContentAssetViewModel(GraphLibraryMapper.ToContentAssetModel(a))).ToList();
        var pending = originals.First().AssetId;
        Assert.AreEqual(originals.Length - 1, LessonUpgrade.Separate(unedited, null, new HashSet<string> { pending }));
        Assert.IsTrue(unedited.Any(a => a.Id == pending));
        Assert.AreEqual(originals.Length, LessonUpgrade.Separate(original, null));
        Assert.IsEmpty(original);
    }
}
