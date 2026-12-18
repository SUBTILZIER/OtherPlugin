using System.Text.Json;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class IndependentDockSaveTests
{
    private static ContentAssetViewModel Script(string name)
    {
        var s = TestGraphFactory.Script(name);
        s.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主事件图"));
        return s;
    }

    [TestMethod]
    public void SelectedWriteDoesNotPromotePeerGraphHotkeyOrDeletion()
    {
        var saved = new SavedAssetSet();
        var a = Script("A");
        var b = Script("B");
        var c = Script("C");
        b.RunSettings.StartHotkey.Key = "F7";
        saved.Capture([a,b,c]);
        b.Name = "草稿";
        b.RunSettings.StartHotkey.Key = "F9";
        b.IsScriptEnabled = false;
        b.EventGraphs.Single().Graph.Nodes.Clear();
        var pending = ScriptRunEdit.From(a.RunSettings);
        a.SetRunEdit(pending with { Count = "7" });
        var merged = saved.Merge([a,b], new HashSet<string> { a.Id });
        Assert.AreEqual(3, merged.Length);
        Assert.IsTrue(merged.Any(x => x.Id == c.Id));
        var oldB = merged.Single(x => x.Id == b.Id);
        Assert.AreEqual("B", oldB.Name);
        Assert.AreEqual("F7", oldB.RunSettings.StartHotkey.Key);
        Assert.IsTrue(oldB.IsScriptEnabled && oldB.EventGraphs.Single().Graph.Nodes.Count > 0);
        Assert.AreEqual(7, merged.Single(x => x.Id == a.Id).RunSettings.LoopCount);
        Assert.AreEqual(1, a.RunSettings.LoopCount);
        Assert.IsNotNull(a.PendingRunEdit);
        oldB.Name = "隔离";
        Assert.AreEqual("B", saved.Merge([a,b], new HashSet<string> { a.Id }).Single(x => x.Id == b.Id).Name);
    }

    [TestMethod]
    public void SelectionIncludesMissingParentsNotSiblingsAndRejectsCycles()
    {
        var baseline = new SavedAssetSet();
        var p = new ContentAssetViewModel { Kind = ContentAssetKind.Folder, Name = "上层" };
        var folder = new ContentAssetViewModel { Kind = ContentAssetKind.Folder, Name = "下层", ParentFolderId = p.Id };
        var a = Script("A");
        var b = Script("B");
        a.ParentFolderId = b.ParentFolderId = folder.Id;
        var ids = new HashSet<string> { a.Id };
        var merged = baseline.Merge([a,b,folder,p], ids);
        Assert.IsTrue(ids.SetEquals([a.Id,folder.Id,p.Id]));
        Assert.IsFalse(merged.Any(item => item.Id == b.Id));
        p.ParentFolderId = folder.Id;
        Assert.ThrowsExactly<InvalidOperationException>(() => baseline.Merge([a,b,folder,p], ids));
    }

    [TestMethod]
    public void SelectionIsAtomicWhenOneEditIsInvalidOrNamesCollide()
    {
        var baseline = new SavedAssetSet();
        var a = Script("A");
        var b = Script("B");
        baseline.Capture([a,b]);
        b.SetRunEdit(ScriptRunEdit.From(b.RunSettings) with { Count = "错误" });
        a.Name = "A2";
        Assert.ThrowsExactly<InvalidOperationException>(() => baseline.Merge([a,b], new HashSet<string> { a.Id,b.Id }));
        Assert.IsFalse(baseline.Matches(a));
        Assert.AreEqual("A2",baseline.Merge([a,b], new HashSet<string> { a.Id }).Single(x => x.Id == a.Id).Name);
        a.Name = "B";
        Assert.ThrowsExactly<InvalidOperationException>(() => baseline.Merge([a,b], new HashSet<string> { a.Id }));
        a.Name = "A";
        Assert.IsTrue(baseline.Matches(a));
    }

    [TestMethod]
    public void ANewSharedFunctionMustBeSavedWithItsCaller()
    {
        var caller = Script("调用者");
        var lib = TestGraphFactory.FunctionLibrary();
        var function = TestGraphFactory.ValidFunction("共享");
        function.IsPublicToLibrary = true;
        lib.Functions.Add(function);
        caller.EventGraphs.Single().Graph.Nodes.Add(new NodeFileModel
        {
            Id="call", NodeTypeKey="function_call", FunctionId=function.Id, Title=function.Name
        });
        var baseline = new SavedAssetSet();
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            baseline.Merge([caller,lib], new HashSet<string> { caller.Id }));
        Assert.AreEqual(2,baseline.Merge([caller,lib], new HashSet<string> { caller.Id,lib.Id }).Length);
        baseline.Capture([caller,lib]);
        function.IsPublicToLibrary = false;
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            baseline.Merge([caller,lib], new HashSet<string> { lib.Id }));
    }

    [TestMethod]
    public void LegacyShortcutMigrationKeepsOtherExplicitBindings()
    {
        var legacy = ShortcutBindingService.CreateDefaults();
        legacy.Remove("SaveCurrent");
        legacy["SaveAll"] = "Ctrl+S";
        ShortcutBindingService.Normalize(legacy);
        var router = new EditorCommandRouter();
        router.Configure(legacy);
        foreach (bool browser in new[] { false,true })
        {
            Assert.AreEqual(EditorShortcutAction.SaveCurrent,router.Resolve(Key.S,ModifierKeys.Control,browser));
            Assert.AreEqual(EditorShortcutAction.SaveAll,router.Resolve(Key.S,ModifierKeys.Control | ModifierKeys.Shift,browser));
        }
        legacy.Remove("SaveCurrent");
        legacy["SaveAll"] = "Ctrl+Alt+S";
        ShortcutBindingService.Normalize(legacy);
        Assert.AreEqual("Ctrl+Alt+S",legacy["SaveAll"]);
    }

    [TestMethod]
    public void SameKindPairKeepsIndependentLayoutState()
    {
        var settings = new AppSettings { SplitPanels = new(Drawer.Assets,Drawer.Assets),
            LeftDock = new("a","日志",List:true,DirtyOnly:true),
            RightDock = new("b","函数",LogFilter:3,Checks:true),ActiveRight=true };
        var loaded = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Clone()))!;
        loaded.Normalize();
        Assert.AreEqual(settings.SplitPanels,loaded.SplitPanels);
        Assert.AreEqual(settings.LeftDock,loaded.LeftDock);
        Assert.AreEqual(settings.RightDock,loaded.RightDock);
        Assert.IsTrue(loaded.ActiveRight);
    }
}
