using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class LearningCenterTests
{
    [TestMethod]
    public void HandbookAndCasesHaveWorkingReferences()
    {
        Assert.HasCount(14, Handbook.Chapters);
        Assert.HasCount(26, Lessons.All);
        Assert.HasCount(24, typeof(Lessons).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("NodeMeow.Lessons.")).ToArray());
        Assert.AreEqual(Lessons.All.Length, Lessons.All.Select(l => l.AssetId).Distinct().Count());
        Assert.AreEqual(Lessons.Groups.Length, Lessons.All.Select(l => l.Group).Distinct().Count());
        foreach (var chapter in Handbook.Chapters)
        {
            Assert.IsTrue(Lessons.All.Any(l => l.Number == chapter.Example));
            Assert.IsTrue(chapter.Steps.All(s => !string.IsNullOrWhiteSpace(s)));
        }
        foreach (var lesson in Lessons.All)
        {
            Assert.HasCount(3, lesson.Steps.Split('|'));
            Assert.IsFalse(string.IsNullOrWhiteSpace(lesson.Tip));
            Assert.IsFalse(string.IsNullOrWhiteSpace(lesson.Expected));
        }
    }

    [STATestMethod]
    public void EmbeddedDiagramsAreCompleteAndMatchTheNodeCatalog()
    {
        foreach (var lesson in Lessons.All)
        {
            var graph = DemoLibrary.Preview(lesson);
            var editor = new GraphEditorService();
            editor.LoadFromModel(graph);
            Assert.AreEqual(graph.Nodes.Count, editor.Nodes.Count, lesson.Title);
            Assert.AreEqual(graph.Connections.Count, editor.Connections.Count, lesson.Title);
            foreach (var node in graph.Nodes)
            {
                Assert.IsTrue(NodeDescriptorCatalog.TryFromTypeKey(node.NodeTypeKey, out var kind));
                Assert.IsTrue(NodePresentationCatalog.TryGet(kind, out _));
                Assert.IsFalse(string.IsNullOrWhiteSpace(NodeGuide.Explain(kind)));
                Assert.IsTrue(editor.Nodes.Any(n => n.Id == node.Id));
            }
        }
    }

    [TestMethod]
    public void RepairKeepsRenamedExamplesAndNeverAdoptsSameNameByAccident()
    {
        var user = new ContentAssetViewModel { Name = "演示案例", Kind = ContentAssetKind.Folder };
        var current = Lessons.All.Select(l => new ContentAssetViewModel
        {
            Id = l.AssetId, Kind = ContentAssetKind.Script, Name = "保留我的改动"
        }).ToList();
        current.Add(user);
        var folders = DemoLibrary.Missing(current);
        Assert.HasCount(9, folders);
        Assert.AreNotEqual(user.Name, folders.Single(a => a.Id == DemoLibrary.RootId).Name);
        current.AddRange(folders);
        Assert.IsEmpty(DemoLibrary.Missing(current));
        current.RemoveAll(a => a.Id == Lessons.All[25].AssetId);
        var repaired = DemoLibrary.Missing(current).Single();
        Assert.AreEqual(Lessons.All[25].AssetId, repaired.Id);
        Assert.IsFalse(repaired.IsScriptEnabled);
        Assert.IsFalse(repaired.RunSettings.StartHotkey.IsConfigured);
        Assert.HasCount(1, repaired.Functions);
        Assert.AreEqual(repaired.Functions[0].Id, repaired.EventGraphs[0].Graph.Nodes.Single(n => n.NodeTypeKey == "function_call").FunctionId);
    }

    [TestMethod]
    public void MatchingFileNameAloneNeverMovesAUserAsset()
    {
        var script = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "屏幕找图1" };
        script.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主事件图"));
        string file = Path.GetTempFileName();
        try
        {
            Assert.AreEqual(0, DemoLibrary.ArchiveLegacy(new List<ContentAssetViewModel> { script }, file));
            Assert.IsNull(script.ParentFolderId);
            Assert.IsFalse(File.Exists(file + ".pre-1.6.0.bak"));
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void ReadingProgressAndFolderPreferenceSurviveSettingsRoundTrip()
    {
        var settings = new AppSettings { HideDemoFolder = true, CompletedLessons = ["chapter01", "chapter01", "lesson03"] };
        var clone = settings.Clone();
        clone.CompletedLessons.Clear();
        var loaded = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        loaded.Normalize();
        Assert.IsTrue(loaded.HideDemoFolder);
        Assert.HasCount(2, loaded.CompletedLessons);
    }
}
