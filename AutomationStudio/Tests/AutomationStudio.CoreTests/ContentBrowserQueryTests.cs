using AutomationStudioWpf;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ContentBrowserQueryTests
{
    private static ContentBrowserIndex Index() => new([
        new() { Id = "direct", Kind = ContentAssetKind.Script, Name = "随机延迟" },
        new() { Id = "f", Kind = ContentAssetKind.Folder, Name = "测试库" },
        new() { Id = "s", Kind = ContentAssetKind.Folder, Name = "脚本", ParentFolderId = "f" },
        new() { Id = "deep", Kind = ContentAssetKind.Script, Name = "随机", ParentFolderId = "s" },
        new() { Id = "lib", Kind = ContentAssetKind.FunctionLibrary, Name = "随机数学", ParentFolderId = "f" },
    ]);

    [TestMethod]
    public void UnfilteredShowsDirectChildrenButSelectorsIncludeDescendants()
    {
        var index = Index();
        static string Names(IEnumerable<ContentAssetViewModel> assets) => string.Join(",", assets.Select(a => a.Id));
        Assert.AreEqual("f,direct", Names(ContentBrowserQuery.Parse(null, null).Find(index, null)));
        Assert.AreEqual("s,lib", Names(ContentBrowserQuery.Parse(" ", null).Find(index, "f")));
        Assert.AreEqual("deep", Names(ContentBrowserQuery.Parse("", "script").Find(index, "f")));
        Assert.AreEqual("deep,direct", Names(ContentBrowserQuery.Parse("随机", "script").Find(index, null)));
        Assert.AreEqual("lib", Names(ContentBrowserQuery.Parse("测试库/随数", null).Find(index, "f")));
    }

    [TestMethod]
    [DataRow("Type:FunctionLibrary 随机", "script", "lib")]
    [DataRow("type:脚本 随机 type:函数库", "script", "lib")]
    [DataRow(@"type:folder 测试库\脚本", null, "s")]
    [DataRow("type:SCRIPT 随机延", null, "direct")]
    public void InlineTokenOverridesFilterAndIsRemovedFromKeywords(string text, string? type, string expected)
    {
        var search = ContentBrowserQuery.Parse(text, type);
        Assert.IsTrue(search.HasInlineType);
        Assert.IsFalse(search.Terms.Any(s => s.Contains(':')));
        Assert.AreEqual(expected, search.Find(Index(), null).Single().Id);
    }

    [TestMethod]
    public void UnknownTypeDoesNotBroadenResultsAndNamesKeepOrder()
    {
        var query = ContentBrowserQuery.Parse("type:other", null);
        Assert.IsFalse(query.HasInlineType);
        Assert.IsTrue(query.IsFiltered);
        Assert.IsFalse(query.Find(Index(), null).Any());
    }

    [TestMethod]
    public void CaptionAndRunSummaryFollowHotkeyAndLoopSettings()
    {
        var item = new ContentAssetViewModel { Name = "test" };
        var changed = new HashSet<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        item.RunSettings = new() { LoopCount = 7 };
        StringAssert.Contains(item.AssetCaption, "7");
        Assert.IsTrue(changed.Contains(nameof(item.AssetCaption)) && changed.Contains(nameof(item.RunSummary)));
        changed.Clear();
        item.IsScriptEnabled = false;
        StringAssert.Contains(item.AssetCaption, "禁止响应");
        Assert.IsTrue(changed.Contains(nameof(item.AssetCaption)));
    }
}
