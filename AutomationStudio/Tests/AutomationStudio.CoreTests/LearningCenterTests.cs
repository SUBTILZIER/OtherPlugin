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
        Assert.HasCount(24, Handbook.Chapters);
        Assert.HasCount(75, Lessons.All);
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 75).ToArray(), Lessons.All.Select(l => l.Number).ToArray());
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
    public void OpeningIndependentPracticeDoesNotRepopulatePersonalFolders()
    {
        var user = new ContentAssetViewModel { Name = "演示案例", Kind = ContentAssetKind.Folder };
        var personal = new List<ContentAssetViewModel> { user };
        var lesson = Lessons.All.Single(l => l.Number == 25);
        var first = DemoLibrary.Practice(lesson);
        first.Name = "保留我的改动";
        var second = DemoLibrary.Practice(lesson);
        LessonUpgrade.Separate(personal, null);
        Assert.AreSame(user, personal.Single());
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual("保留我的改动", first.Name);
        Assert.IsTrue(second.IsPractice);
        Assert.IsFalse(second.IsScriptEnabled);
        Assert.IsFalse(second.RunSettings.StartHotkey.IsConfigured);
        Assert.HasCount(1, second.Functions);
        Assert.AreEqual(second.Functions[0].Id, second.EventGraphs[0].Graph.Nodes.Single(n => n.NodeTypeKey == "function_call").FunctionId);
    }

    [TestMethod]
    public void MatchingFileNameAloneNeverMovesAUserAsset()
    {
        var script = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "屏幕找图1" };
        script.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主事件图"));
        var assets = new List<ContentAssetViewModel> { script };
        Assert.AreEqual(0, LessonUpgrade.Separate(assets, null));
        Assert.AreSame(script, assets.Single());
        Assert.IsNull(script.ParentFolderId);
    }

    [TestMethod]
    public void LegacyFolderIsRemovedOnlyIfItIsTheEmptyGeneratedOne()
    {
        var system = new ContentAssetViewModel { Kind = ContentAssetKind.Folder,
            Id = DemoLibrary.RootId + ".legacy", Name = "旧版保留" };
        var personal = new ContentAssetViewModel { Kind = ContentAssetKind.Folder, Name = system.Name };
        var script = new ContentAssetViewModel { Kind = ContentAssetKind.Script, Name = "演示脚本",
            ParentFolderId = system.Id };
        var assets = new List<ContentAssetViewModel> { system, personal, script };
        LessonUpgrade.Separate(assets, null);
        Assert.HasCount(3, assets);
        assets.Remove(script);
        LessonUpgrade.Separate(assets, null);
        Assert.AreSame(personal, assets.Single());
        LessonUpgrade.Separate(assets, null);
        Assert.AreSame(personal, assets.Single());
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
