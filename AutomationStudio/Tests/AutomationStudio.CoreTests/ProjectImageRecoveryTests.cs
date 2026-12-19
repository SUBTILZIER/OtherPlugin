using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ProjectImageRecoveryTests
{
    private static (string Folder, string Image) Fixture()
    {
        Assert.IsTrue(ApplicationPaths.IsReleaseTestMode);
        string folder = Directory.CreateDirectory(Path.Combine(ApplicationPaths.ReleaseTestRoot!,
            "portable-images", Guid.NewGuid().ToString("N"))).FullName;
        string image = Path.Combine(folder, "fallback.png");
        File.WriteAllBytes(image, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="));
        return (folder, image);
    }

    private static ContentAssetViewModel Script(string key, string target, string source, string mode, bool wired)
    {
        var script = TestGraphFactory.Script();
        var main = GraphStructureNormalizer.CreateMainEventGraph("main");
        script.EventGraphs.Add(main);
        var graph = main.Graph;
        var node = TestGraphFactory.Node("find", key);
        if (key == "find_image")
            (node.ImagePath, node.SourceImagePath, node.ImageSearchSourceMode) = (target, source, mode);
        else
            (node.Text, node.Text3, node.Text2) = (target, source, mode);
        graph.Nodes.Add(node);
        if (wired)
        {
            graph.Nodes.Add(TestGraphFactory.Node("text", "string_concat"));
            foreach (var pin in new[] { "image_path", "source_image_path" })
                graph.Connections.Add(new ConnectionFileModel
                {
                    SourceNodeId = "text", SourcePinName = "value", TargetNodeId = "find", TargetPinName = pin
                });
        }
        return script;
    }

    private static string? Source(GraphFileModel graph)
    {
        var node = graph.Nodes.Single(n => n.Id == "find");
        return node.NodeTypeKey == "find_image" ? node.SourceImagePath : node.Text3;
    }

    [STATestMethod]
    [DataRow("find_image")]
    [DataRow("wait_image")]
    [DataRow("wait_image_disappear")]
    public void RealtimeSourceNeverCarriesLocalPathIntoProject(string key)
    {
        var (folder, image) = Fixture();
        string dormant = Path.Combine(folder, "unused-local-source.png");
        string file = Path.Combine(folder, "realtime.aspack");
        var script = Script(key, image, dormant, "RealtimeScreenshot", false);
        var project = ProjectArchive.Create([script], script);
        Assert.AreEqual(image, project.References().Single().Path);
        Assert.AreEqual(1, ProjectArchive.Write(file, project, folder));
        using (var zip = ZipFile.OpenRead(file))
        using (var reader = new StreamReader(zip.GetEntry("project.json")!.Open()))
            Assert.IsFalse(reader.ReadToEnd().Contains("unused-local-source.png", StringComparison.Ordinal));
        var imported = ProjectArchive.Read(file);
        Assert.IsTrue(string.IsNullOrEmpty(Source(imported.Manifest.Graphs.Single().Graph)));
        Assert.AreEqual(dormant, Source(script.EventGraphs.Single().Graph), "Export changed the user's graph.");
    }

    [STATestMethod]
    [DataRow("find_image")]
    [DataRow("wait_image")]
    [DataRow("wait_image_disappear")]
    public void WiredManualDefaultsAreReviewedAndCanBeRestoredAfterDisconnect(string key)
    {
        var (folder, image) = Fixture();
        string file = Path.Combine(folder, "wired.aspack");
        var script = Script(key, image, image, "ManualImage", true);
        Assert.IsEmpty(GraphResources.Images(script.EventGraphs.Single().Graph).ToArray());
        var project = ProjectArchive.Create([script], script);
        Assert.HasCount(2, project.References().ToArray());
        Assert.AreEqual(1, ProjectArchive.Write(file, project, folder));
        var imported = ProjectArchive.Read(file);
        var uri = imported.Images.Keys.Single();
        var copy = ProjectArchive.Materialize(imported, [], null).RootClones.Single();
        var graph = copy.EventGraphs.Single().Graph;
        Assert.HasCount(2, graph.Connections);
        graph.Connections.Clear();
        CollectionAssert.AreEqual(new[] { uri, uri }, GraphResources.Images(graph).Select(i => i.Path).ToArray());
        CollectionAssert.AreEqual(File.ReadAllBytes(image), File.ReadAllBytes(ImageAssetStore.Resolve(uri, folder)));
        Assert.AreEqual(image, Source(script.EventGraphs.Single().Graph));
    }

    [STATestMethod]
    public void OlderPackageCannotReviveExternalPathsOrLoseActiveValidation()
    {
        var (_, local) = Fixture();
        var script = Script("find_image", local, local, "ManualImage", true);
        var project = ProjectArchive.Create([script], script);
        byte[] Legacy()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var entry = zip.CreateEntry("project.json").Open())
                JsonSerializer.Serialize(entry, project);
            return stream.ToArray();
        }

        byte[] original = Legacy();
        using var input = new MemoryStream(original.ToArray());
        var imported = ProjectArchive.Read(input);
        var graph = imported.Manifest.Graphs.Single().Graph;
        graph.Connections.Clear();
        Assert.IsTrue(GraphResources.Images(graph).All(image => string.IsNullOrWhiteSpace(image.Path)));
        CollectionAssert.AreEqual(original, input.ToArray(), "Importer changed the original package.");

        project.Graphs.Single().Graph.Connections.Clear();
        using var active = new MemoryStream(Legacy());
        Assert.ThrowsExactly<InvalidDataException>(() => ProjectArchive.Read(active));
    }
}
