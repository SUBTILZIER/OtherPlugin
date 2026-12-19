using System.IO.Compression;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ProjectRecoveryTests
{
    private DirectoryInfo _test = null!;
    private string PathOf(string name) => Path.Combine(_test.FullName, name);

    [TestInitialize]
    public void Open() => _test = Directory.CreateTempSubdirectory("AutomationStudio-recovery-test-");

    [TestCleanup]
    public void Close() => _test.Delete(true);

    [TestMethod]
    public async Task QueuedRecoveryNeverOverwritesTheOfficialLibraryOrRevivesDiscardedWork()
    {
        var file = PathOf("graph-library.json");
        File.WriteAllText(file, "{}");
        var store = new WorkspaceRecoveryStore(file);
        store.SetBaseline();
        store.Write(new GraphLibraryState { LastSelectedId = "draft" });
        Assert.AreEqual("draft", store.Read()!.Library.LastSelectedId);
        var tasks = Enumerable.Range(0, 24).Select(i => store.WriteAsync(new GraphLibraryState { LastSelectedId = $"queued{i}" })).ToArray();
        store.Discard();
        await Task.WhenAll(tasks);
        Assert.IsFalse(store.HasDraft);
        Assert.AreEqual("{}", File.ReadAllText(file));
    }

    [TestMethod]
    public void StaleDraftDetectedAndArchivable()
    {
        var file = PathOf("graph-library.json");
        var store = new WorkspaceRecoveryStore(file);
        store.SetBaseline();
        store.Write(new GraphLibraryState());
        Assert.IsTrue(store.MatchesBase(store.Read()!));
        File.WriteAllText(file, "{}");
        store.SetBaseline();
        Assert.IsFalse(store.MatchesBase(store.Read()!));
        store.Discard(archive: true);
        Assert.IsFalse(store.HasDraft);
        Assert.AreEqual(1, Directory.GetFiles(PathOf("Recovery"), "*.json").Length);
    }

    [TestMethod]
    public void HistoryIsBoundedAndNeverRemovesUnrelatedFiles()
    {
        var file = PathOf("graph-library.json");
        var store = new WorkspaceRecoveryStore(file);
        Directory.CreateDirectory(store.HistoryDirectory);
        string unrelated = Path.Combine(store.HistoryDirectory, "workspace-other.json");
        File.WriteAllText(unrelated, "untouched");
        for (int i = 0; i <= 17; i++)
        {
            AtomicJsonFileStore.Write(file, new GraphLibraryState { LastSelectedId = i.ToString() }, new JsonSerializerOptions());
            store.OnCommitted();
        }
        Assert.AreEqual(12, store.History().Count());
        Assert.AreEqual("16", JsonSerializer.Deserialize<GraphLibraryState>(File.ReadAllBytes(store.History().First()))!.LastSelectedId);
        Assert.AreEqual("untouched", File.ReadAllText(unrelated));
    }

    [TestMethod]
    public void BrokenDraftRecoversPreviousSnapshotOnly()
    {
        var store = new WorkspaceRecoveryStore(PathOf("graph-library.json"));
        store.SetBaseline();
        store.Write(new GraphLibraryState { LastSelectedId = "previous" });
        store.Write(new GraphLibraryState { LastSelectedId = "latest" });
        File.WriteAllText(store.DraftPath, "{not-json");
        Assert.AreEqual("previous", store.Read()!.Library.LastSelectedId);
        Assert.IsFalse(File.Exists(PathOf("graph-library.json")));
    }

    [TestMethod]
    public void JsonImportResolvesRelativeImagesWithoutRewritingMessages()
    {
        var file = new GraphFileModel
        {
            Nodes =
            [
                new() { NodeTypeKey = "find_image", ImagePath = "image.png", SourceImagePath = "input.jpg", ImageSearchSourceMode = "ManualImage" },
                new() { NodeTypeKey = "print_log", ImagePath = "legacy.txt" },
            ],
        };
        GraphResources.ResolveImportedPaths(file, PathOf("source.json"));
        Assert.AreEqual(PathOf("image.png"), file.Nodes[0].ImagePath);
        Assert.AreEqual(PathOf("input.jpg"), file.Nodes[0].SourceImagePath);
        Assert.AreEqual("legacy.txt", file.Nodes[1].ImagePath);
    }

    [TestMethod]
    public void BlueprintExercisesKeepDynamicPinsVariablesAndTypesAfterProjectImport()
    {
        foreach (var lesson in AutomationStudioWpf.Help.Lessons.All.Where(l => l.Number >= 26))
        {
            var script = AutomationStudioWpf.Help.DemoLibrary.Fresh(lesson);
            var file = PathOf(lesson.Key+".aspack");
            ProjectArchive.Write(file,ProjectArchive.Create([script],script),_test.FullName);
            var imported = ProjectArchive.Materialize(ProjectArchive.Read(file),[script],null).RootClones.Single();
            Assert.AreNotEqual(script.Id,imported.Id);
            Assert.IsFalse(imported.IsScriptEnabled);
            var before = script.EventGraphs.Single().Graph;
            var after = imported.EventGraphs.Single().Graph;
            CollectionAssert.AreEquivalent(before.Nodes.Select(n=>n.NodeTypeKey).ToArray(),after.Nodes.Select(n=>n.NodeTypeKey).ToArray());
            Assert.AreEqual(before.Connections.Count,after.Connections.Count);
            Assert.AreEqual(before.Variables?.Count ?? 0,after.Variables?.Count ?? 0);
            var prepared = new GraphExecutionPreflightService().Prepare(
                AutomationStudioWpf.GraphCore.GraphWorkspaceReadModel.Create([imported]),imported.Id);
            Assert.IsTrue(prepared.Success,lesson.Title);
            Assert.AreEqual(before.Connections.Count,prepared.MainPlan!.Connections.Count);
        }
    }

    [TestMethod]
    public void ProjectArchiveRetainsCustomFrameColorAndTransparentFill()
    {
        var script = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "带注释框" };
        var graph = GraphStructureNormalizer.CreateMainEventGraph("entry");
        graph.Graph.Frames = [new GraphCommentFrame("custom", "备注", 10, 20, 300, 120, 2)
            { CustomColor = "#72A3DE", FillOpacityPercent = 0 }];
        script.EventGraphs.Add(graph);
        var file = PathOf("color.aspack");
        ProjectArchive.Write(file, ProjectArchive.Create([script], script), _test.FullName);
        var copy = ProjectArchive.Materialize(ProjectArchive.Read(file), [script], null);
        var frame = copy.RootClones.Single().EventGraphs.Single().Graph.Frames!.Single();
        Assert.AreEqual("#72A3DE", frame.CustomColor);
        Assert.AreEqual(0, frame.FillOpacityPercent);
    }

    [TestMethod]
    public void ProjectArchiveIsolatedCopyRemapsFunctionCallsAndExcludesOtherScripts()
    {
        var script = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "测试", IsScriptEnabled = true };
        var library = new ContentAssetViewModel { Kind = ContentAssetKind.FunctionLibrary, Name = "库" };
        var function = GraphStructureNormalizer.CreateFunctionGraph("used");
        function.IsPublicToLibrary = true;
        library.Functions.Add(function);
        library.Functions.Add(GraphStructureNormalizer.CreateFunctionGraph("private"));
        var graph = GraphStructureNormalizer.CreateMainEventGraph("entry");
        graph.Graph.Nodes.Add(new NodeFileModel { Id = "caller", NodeTypeKey = "function_call", FunctionId = function.Id });
        script.EventGraphs.Add(graph);
        var project = ProjectArchive.Create([script, library, new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "unrelated" }], script);
        Assert.AreEqual(2, project.Assets.Count);
        Assert.AreEqual(1, project.Assets[1].Functions.Count);
        string file = PathOf("project.aspack");
        Assert.AreEqual(0, ProjectArchive.Write(file, project, _test.FullName));
        var copy = ProjectArchive.Materialize(ProjectArchive.Read(file), [script, library], null);
        Assert.AreEqual(2, copy.RootClones.Count);
        var imported = copy.RootClones[0];
        Assert.AreNotEqual(script.Name, imported.Name);
        Assert.AreNotEqual(script.Id, imported.Id);
        Assert.IsFalse(imported.IsScriptEnabled);
        Assert.AreEqual(copy.RootClones[1].Functions.Single().Id,
            imported.EventGraphs.Single().Graph.Nodes.Single(n => n.Id == "caller").FunctionId);
        Assert.IsTrue(script.IsScriptEnabled);
    }

    [TestMethod]
    public void ProjectReaderRejectsNonImageEntriesAndDuplicateHeaders()
    {
        var script = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "A" };
        script.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("entry"));
        var project = ProjectArchive.Create([script], script);
        foreach (var path in new[] { "../x.txt", "Images/../../x.txt", "project.json", "Images/not-a-hash.png", "program.exe" })
        {
            string file = PathOf("invalid.aspack");
            ProjectArchive.Write(file, project, _test.FullName);
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
                zip.CreateEntry(path);
            Assert.ThrowsExactly<InvalidDataException>(() => ProjectArchive.Read(file));
            Assert.IsFalse(File.Exists(PathOf("x.txt")));
        }
    }
}
