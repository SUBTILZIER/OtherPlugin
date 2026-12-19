using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class PortableImageTests
{
    private static readonly byte[] First = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
    private static readonly byte[] Second = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private static string Folder() => Directory.CreateDirectory(Path.Combine(
        ApplicationPaths.ReleaseTestRoot!, Guid.NewGuid().ToString("N"))).FullName;

    private static ContentAssetViewModel Script(string key, bool wired)
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        script.EventGraphs.Add(main);
        var node = TestGraphFactory.Node("find", key);
        if (key == "find_image")
            (node.ImagePath, node.SourceImagePath, node.ImageSearchSourceMode) = ("target.png", "scene.png", "ManualImage");
        else
            (node.Text, node.Text3, node.Text2) = ("target.png", "scene.png", "ManualImage");
        main.Graph.Nodes.Add(node);
        if (wired)
        {
            main.Graph.Nodes.Add(TestGraphFactory.Node("text", "string_concat"));
            foreach (var pin in new[] { "image_path", "source_image_path" })
                main.Graph.Connections.Add(new ConnectionFileModel
                    { SourceNodeId = "text", SourcePinName = "value", TargetNodeId = node.Id, TargetPinName = pin });
        }
        return script;
    }

    [STATestMethod]
    [DataRow("find_image", true)]
    [DataRow("find_image", false)]
    [DataRow("wait_image", true)]
    [DataRow("wait_image", false)]
    [DataRow("wait_image_disappear", true)]
    [DataRow("wait_image_disappear", false)]
    public void JSONRelativeDefaultsCannotResolveToAnUnrelatedSameNamedImage(string key, bool wired)
    {
        var source = Folder();
        var destination = Folder();
        foreach (string name in new[] { "scene.png", "target.png" })
        {
            File.WriteAllBytes(Path.Combine(source, name), First);
            File.WriteAllBytes(Path.Combine(destination, name), Second);
        }
        var script = Script(key, wired);
        var main = script.EventGraphs.Single();
        var json = Path.Combine(source, "graph.json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(main.Graph);
        File.WriteAllBytes(json, bytes);
        var editor = new GraphEditorService();
        editor.LoadFromModel(GraphListController.ReadGraphFile(json));
        main.Graph = editor.ExportGraphModel("main");
        Assert.HasCount(wired ? 2 : 0, main.Graph.Connections);
        Assert.IsEmpty(GraphResources.Inspect([script], destination));
        var package = Path.Combine(destination, "graph.aspack");
        Assert.AreEqual(1, ProjectArchive.Write(package, ProjectArchive.Create([script], script), destination));
        var imported = ProjectArchive.Read(package);
        CollectionAssert.AreEqual(First, imported.Images.Values.Single());

        editor.RemoveConnections(editor.Connections.ToArray());
        var active = GraphResources.Images(editor.ExportGraphModel("main")).ToList();
        Assert.HasCount(2, active);
        Assert.IsTrue(active.All(r => Path.GetDirectoryName(r.Path) == source));
        var other = new GraphEditorService();
        other.LoadGraph(json);
        other.SaveGraph(Path.Combine(destination, "new.json"));
        Assert.IsTrue(GraphResources.Images(other.ExportGraphModel("main"), true)
            .All(r => Path.GetDirectoryName(r.Path) == source));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(json));
    }

    [STATestMethod]
    [DataRow("find_image")]
    [DataRow("wait_image")]
    [DataRow("wait_image_disappear")]
    public void MissingBackupsAreVisibleToResourceCheckButAreNotActiveInputs(string key)
    {
        var script = Script(key, true);
        var root = Folder();
        var main = script.EventGraphs.Single();
        var issues = GraphResources.Inspect([script], root);
        Assert.HasCount(2, issues);
        Assert.IsTrue(issues.All(i => i.Severity == GraphValidationSeverity.Warning &&
            i.NodeId == "find" && i.Message.Contains("备用图")));
        main.Graph.Connections.Clear();
        var errors = GraphResources.Inspect([script], root);
        Assert.HasCount(2, errors);
        Assert.IsTrue(errors.All(i => i.Severity == GraphValidationSeverity.Error));
    }

    [STATestMethod]
    public void ADormantManualSourceKeepsItsJSONDirectoryWithoutBeingExported()
    {
        string folder = Folder();
        var script = Script("find_image", false);
        var graph = script.EventGraphs.Single().Graph;
        var node = graph.Nodes.Single(n => n.Id == "find");
        node.ImageSearchSourceMode = "RealtimeScreenshot";
        node.ImagePath = "asset://" + new string('1', 64) + ".png";
        GraphResources.ResolveImportedPaths(graph, Path.Combine(folder, "graph.json"));
        Assert.AreEqual(Path.Combine(folder, "scene.png"), node.SourceImagePath);
        Assert.AreEqual(node.ImagePath, ProjectArchive.Create([script], script).References().Single().Path);
        Assert.IsTrue(node.ImagePath!.StartsWith("asset://", StringComparison.Ordinal));
    }

    private static VariableBinding Image(string path, bool array) =>
        new("Cover", VariableScope.Script, array ? PinKind.ImageArray : PinKind.Image,
            array ? JsonSerializer.Serialize(new[] { path, path }) : path);

    private static ContentAssetViewModel ScriptWithRead(string old, string current, bool array)
    {
        var g = new BlueprintGraph();
        var asset = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        asset.EventGraphs.Add(main);
        var fn = GraphStructureNormalizer.CreateFunctionGraph("child");
        asset.Functions.Add(fn);
        var initial = Image(old, array);
        VariableDefinitions.Save(g.Canvas, null, initial);
        var child = new GraphEditorService();
        child.NewFunctionGraph();
        var read = new VariableNodeViewModel("read", NodeKind.GetVariable, initial with { Name = "cover" });
        child.AddNode(read);
        if (!array)
        {
            child.RemoveConnections(child.Connections.ToArray());
            var output = new PrintLogNodeViewModel("print");
            child.AddNode(output);
            child.CreateConnection(child.Nodes.OfType<FunctionEntryNodeViewModel>().Single().FindPin("exec_out")!,
                output.FindPin("exec_in")!);
            child.CreateConnection(output.FindPin("exec_out")!,
                child.Nodes.OfType<FunctionReturnNodeViewModel>().Single().FindPin("exec_in")!);
            child.CreateConnection(read.FindPin("value")!, output.FindPin("message")!);
        }
        fn.Graph = child.ExportGraphModel(fn.Name, GraphAssetKind.Function);
        var call = g.Factory.CreateFunctionCallNode(fn.Id, fn.Name, [], [], 0, 0);
        g.Canvas.AddNode(call);
        g.Link(g.Start, call);
        VariableDefinitions.Save(g.Canvas, initial, Image(current, array), [read.Binding]);
        main.Graph = g.Canvas.ExportGraphModel(main.Name);
        return asset;
    }

    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void ChildGETUsesCurrentDeclarationForInspectionReviewAndExport(bool array, bool oldMissing)
    {
        string root = Folder(), old = Path.Combine(root, "old.png"), current = Path.Combine(root, "current.png");
        if (!oldMissing) File.WriteAllBytes(old, First);
        File.WriteAllBytes(current, Second);
        var script = ScriptWithRead(old, current, array);
        var copyBefore = JsonSerializer.Serialize(GraphLibraryMapper.ToContentAssetModel(script));
        var build = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
        Assert.IsTrue(build.Success, string.Join("; ", build.Issues.Select(i => i.Message)));
        var plan = build.ReadModel!.ConfiguredPlan(script.Id);
        Assert.IsTrue(plan.Success, string.Join("; ", plan.Issues.Select(i => i.Message)));
        var journal = new ExecutionJournal();
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, null!, null!, null!, null!, null!),
            NodeRegistry.CreateDefault()) { Journal = journal };
        Assert.IsTrue(runtime.Execute(plan.MainPlan!, root, plan.AssetLibrary!).Success);
        if (!array) Assert.IsTrue(journal.Snapshot().Single(row => row.NodeId == "print").Message.Contains(current));
        Assert.IsEmpty(GraphResources.Inspect([script], root));
        var manifest = ProjectArchive.Create([script], script);
        Assert.IsTrue(manifest.References().All(r => r.Path == current));
        string file = Path.Combine(root, "images.aspack");
        Assert.AreEqual(1, ProjectArchive.Write(file, manifest, root));
        var project = ProjectArchive.Read(file);
        CollectionAssert.AreEqual(Second, project.Images.Values.Single());
        var name = project.Images.Keys.Single();
        var imported = ProjectArchive.Materialize(project, [], null).RootClones.Single();
        Assert.IsTrue(GraphResources.Images(imported.Functions.Single().Graph).All(r => r.Path == name));
        Assert.AreEqual(copyBefore, JsonSerializer.Serialize(GraphLibraryMapper.ToContentAssetModel(script)));
    }

    [STATestMethod]
    [DataRow("no-definition")]
    [DataRow("local")]
    [DataRow("set")]
    [DataRow("empty")]
    public void RebindingNeverOverwritesIndependentImageDefaults(string mode)
    {
        string root = Folder(), old = Path.Combine(root, "old.png"), current = Path.Combine(root, "current.png");
        File.WriteAllBytes(old, First);
        File.WriteAllBytes(current, Second);
        var script = ScriptWithRead(old, mode == "empty" ? "" : current, false);
        var fn = script.Functions.Single().Graph;
        var read = fn.Nodes.Single(n => n.Id == "read");
        if (mode == "no-definition") script.EventGraphs.Single().Graph.Variables = null;
        if (mode == "local") read.Variable = read.Variable! with { Scope = VariableScope.Local };
        if (mode == "set") read.NodeTypeKey = "variable_write";
        var manifest = ProjectArchive.Create([script], script);
        var references = manifest.References().Select(r => r.Path).Distinct().ToArray();
        int expected = mode == "empty" ? 0 : mode == "no-definition" ? 1 : 2;
        Assert.HasCount(expected, references);
        if (expected != 0) CollectionAssert.Contains(references, old);
        Assert.AreEqual(expected, ProjectArchive.Write(Path.Combine(root, "set.aspack"), manifest, root));
        Assert.AreEqual(old, read.Variable!.Literal);
    }

    [STATestMethod]
    [DataRow("caller")]
    [DataRow("two-callers")]
    [DataRow("fallback-needed")]
    [DataRow("standalone")]
    public void LibraryGETUsesItsOwnCallersNotTheCurrentlyOpenScript(string mode)
    {
        string root = Folder(), old = Path.Combine(root, "old.png"), current = Path.Combine(root, "current.png");
        File.WriteAllBytes(current, Second);
        var script = ScriptWithRead(old, current, false);
        var fn = script.Functions.Single();
        var library = TestGraphFactory.FunctionLibrary();
        script.Functions.Clear();
        fn.IsPublicToLibrary = true;
        library.Functions.Add(fn);

        var all = new List<ContentAssetViewModel> { library };
        if (mode != "standalone") all.Add(script);
        if (mode is "two-callers" or "fallback-needed")
        {
            var other = ScriptWithRead(old, current, false);
            other.Functions.Clear();
            var graph = other.EventGraphs.Single().Graph;
            graph.Nodes.Single(n => n.FunctionId != null).FunctionId = fn.Id;
            if (mode == "fallback-needed") graph.Variables = null;
            all.Add(other);
        }
        var findings = GraphResources.Inspect(all, root);
        if (mode is "fallback-needed" or "standalone")
        {
            Assert.HasCount(1, findings);
            Assert.AreEqual(fn.Id, findings[0].GraphId);
        }
        else Assert.IsEmpty(findings);
        if (mode != "standalone")
        {
            var project = ProjectArchive.Create(all, script);
            Assert.IsTrue(project.References().All(r => r.Path == current));
            string path = Path.Combine(root, "include.aspack");
            Assert.AreEqual(1, ProjectArchive.Write(path, project, root));
            var restored = ProjectArchive.Materialize(ProjectArchive.Read(path), [], null);
            Assert.AreEqual(2, restored.RootClones.Count);
            Assert.IsEmpty(GraphResources.Inspect(restored.AllClones, root));
        }
        Assert.AreEqual(old, fn.Graph.Nodes.Single(n => n.Id == "read").Variable!.Literal);
    }

    [STATestMethod]
    [DataRow("stale")]
    [DataRow("still-used")]
    [DataRow("extra")]
    [DataRow("missing")]
    public void LegacyPackagesAreValidatedBeforeStaleGETDefaultsAreReconciled(string mode)
    {
        var old = ImageAssetStore.Identify(First, ".png");
        var current = ImageAssetStore.Identify(Second, ".png");
        var script = ScriptWithRead(old, current, false);
        if (mode == "still-used")
            script.EventGraphs.Single().Graph.Variables!.Add(new("Other", Type: PinKind.Image, Literal: old));
        var snapshot = GraphLibraryMapper.ToContentAssetModel(script);
        var legacy = new ProjectManifest("AutomationStudio.Project/1", script.Id, [snapshot]);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var header = zip.CreateEntry("project.json").Open())
                JsonSerializer.Serialize(header, legacy);
            void Store(string name, byte[] bytes)
            {
                using var destination = zip.CreateEntry("Images/" + name[ImageAssetStore.Prefix.Length..]).Open();
                destination.Write(bytes);
            }
            if (mode != "missing") Store(old, First);
            Store(current, Second);
            if (mode == "extra")
            {
                byte[] extra = [.. First, 0];
                Store(ImageAssetStore.Identify(extra, ".png"), extra);
            }
        }
        byte[] original = stream.ToArray();
        stream.Position = 0;
        if (mode is "extra" or "missing")
            Assert.ThrowsExactly<InvalidDataException>(() => ProjectArchive.Read(stream));
        else
        {
            var package = ProjectArchive.Read(stream);
            Assert.AreEqual(mode == "still-used" ? 2 : 1, package.Images.Count);
            var read = package.Manifest.Assets[0].Functions.Single().Graph.Nodes.Single(n => n.Id == "read");
            Assert.AreEqual(current, read.Variable!.Literal);
        }
        CollectionAssert.AreEqual(original, stream.ToArray());
    }
}
