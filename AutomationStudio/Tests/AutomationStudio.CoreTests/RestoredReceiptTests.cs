using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RestoredReceiptTests
{
    private static string NewPath()
    {
        Assert.IsTrue(ApplicationPaths.IsReleaseTestMode);
        var directory = Directory.CreateDirectory(Path.Combine(ApplicationPaths.ReleaseTestRoot!,
            "receipts", Guid.NewGuid().ToString("N")));
        return Path.Combine(directory.FullName, "library.json");
    }

    private static ContentAssetViewModel Script(string name)
    {
        var script = TestGraphFactory.Script(name);
        script.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主事件图"));
        return script;
    }

    [STATestMethod]
    public void RecoverySnapshotsRetainOnlyTheExactUnsettledReceiptAcrossRestart()
    {
        string path = NewPath();
        var bin = new AssetRecovery(path);
        var pair = bin.Store([Script("A"), Script("B")], "组", []);
        var single = bin.Store([Script("C")], "其他", []);
        var workspace = AssetRecovery.Materialize(pair, []);
        workspace.AddRange(AssetRecovery.Materialize(single, workspace));
        bin.MarkRestored(pair);
        bin.MarkRestored(single);
        var pending = bin.PendingRestores()!;
        var store = new WorkspaceRecoveryStore(path);
        store.SetBaseline();
        var state = new GraphLibraryState
        {
            ContentAssets = workspace.Select(GraphLibraryMapper.ToContentAssetModel).ToList()
        };
        store.Checkpoint(state, null, beforeCompile: true, restores: pending);
        var writing = store.WriteAsync(state, restores: pending);
        bin.ForgetPending();
        writing.GetAwaiter().GetResult();
        Assert.IsFalse(File.Exists(path));
        var reopened = new WorkspaceRecoveryStore(path);
        var draft = reopened.Read()!;
        Assert.HasCount(2, draft.PendingRestores!);
        Assert.HasCount(2, reopened.Revisions().Single().Read().PendingRestores!);
        var rows = GraphLibraryService.MapContentLibrary(draft.Library);
        var resumed = new AssetRecovery(path);
        resumed.ResumeRestores(draft.PendingRestores!, rows);
        Assert.IsEmpty(resumed.Ids().ToArray());
        Assert.IsFalse(resumed.Purge(pair.Id), "Stale peer dock purged a pending receipt.");
        Assert.HasCount(2, new AssetRecovery(path).Ids().ToArray());
        var split = new HashSet<string> { rows[0].Id };
        Assert.ThrowsExactly<InvalidOperationException>(() => resumed.ValidateSelection(split));
        var unrelated = new HashSet<string> { rows[2].Id };
        resumed.ValidateSelection(unrelated);
        resumed.CompleteSave([rows[2]], unrelated);
        Assert.AreEqual(pair.Id, new AssetRecovery(path).Ids().Single());
        Assert.AreEqual(pair.Id, resumed.PendingRestores()!.Keys.Single());
        rows[0].Name = "允许重命名";
        split.Add(rows[1].Id);
        resumed.ValidateSelection(split);
        resumed.CompleteSave(rows, split);
        Assert.IsEmpty(new AssetRecovery(path).Ids().ToArray());
    }

    [STATestMethod]
    public void UnknownChangedOrIncompleteReceiptsCannotAuthorizeCleanup()
    {
        string path = NewPath();
        var bin = new AssetRecovery(path);
        var pair = bin.Store([Script("A"), Script("B")], "组", []);
        var rows = AssetRecovery.Materialize(pair, []);
        bin.MarkRestored(pair);
        var pending = bin.PendingRestores()!;
        var resumed = new AssetRecovery(path);

        void Retained() => Assert.AreEqual(pair.Id, new AssetRecovery(path).Ids().Single());
        resumed.ResumeRestores(new Dictionary<Guid, string> { [pair.Id] = "wrong" }, rows);
        Assert.AreEqual(pair.Id, resumed.Ids().Single());
        resumed.ResumeRestores(pending, [rows[0]]);
        Assert.AreEqual(pair.Id, resumed.Ids().Single());
        resumed.ResumeRestores(pending, [rows[0], rows[1], rows[1]]);
        Assert.AreEqual(pair.Id, resumed.Ids().Single());
        var graph = rows[1].EventGraphs.Single();
        rows[1].EventGraphs.Clear();
        resumed.ResumeRestores(pending, rows);
        Assert.AreEqual(pair.Id, resumed.Ids().Single());
        rows[1].EventGraphs.Add(graph);
        resumed.ResumeRestores(pending, rows);
        Assert.IsEmpty(resumed.Ids().ToArray());
        resumed.CompleteSave([rows[0]]); // second asset was deleted again before full save
        Retained();

        string file = Path.Combine(Path.GetDirectoryName(path)!, "RecycleBin", $"{pair.Id:N}.json");
        var replacement = pair with { Location = "另一条记录" };
        File.WriteAllText(file, JsonSerializer.Serialize(replacement));
        resumed.ResumeRestores(pending, rows);
        Assert.AreEqual(pair.Id, resumed.Ids().Single());
        bin.CompleteSave(rows); // replacement between restore and save
        Retained();
        Assert.AreEqual(replacement.Location, new AssetRecovery(path).Read(pair.Id).Location);
    }

    [STATestMethod]
    public void GraphReceiptRequiresOriginalOwnerGraphAndUndoSnapshot()
    {
        string path = NewPath();
        var owner = TestGraphFactory.FunctionLibrary("A");
        var other = TestGraphFactory.FunctionLibrary("B");
        var graph = GraphStructureNormalizer.CreateFunctionGraph("函数");
        var removal = RemovedGraph.Capture(owner, graph, 0);
        var bin = new AssetRecovery(path);
        var id = bin.StoreGraph(removal, owner.Name);
        bin.MarkGraphRestored(id, removal with { OwnerId = other.Id });
        Assert.AreEqual(id, bin.Ids().Single());
        bin.MarkGraphRestored(id, removal);
        var pending = bin.PendingRestores()!;
        var resumed = new AssetRecovery(path);
        other.Functions.Add(graph);
        resumed.ResumeRestores(pending, [owner, other]);
        Assert.AreEqual(id, resumed.Ids().Single());
        owner.Functions.Add(graph);
        resumed.ResumeRestores(pending, [owner, other]);
        Assert.AreEqual(id, resumed.Ids().Single(), "A graph with ambiguous ownership retired a receipt.");
        other.Functions.Clear();
        resumed.ResumeRestores(pending, [owner, other]);
        Assert.IsEmpty(resumed.Ids().ToArray());
        resumed.CompleteSave([owner, other], new HashSet<string> { other.Id });
        Assert.AreEqual(id, new AssetRecovery(path).Ids().Single());
        owner.Functions.Clear(); // Undo/redo deleted the graph again.
        resumed.CompleteSave([owner]);
        Assert.AreEqual(id, new AssetRecovery(path).Ids().Single());
        Assert.AreEqual(id, resumed.Ids().Single());
    }
}
