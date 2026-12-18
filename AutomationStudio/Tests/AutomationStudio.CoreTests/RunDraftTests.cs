using System.Text.Json;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class RunDraftTests
{
    private static ContentAssetViewModel Sample()
    {
        var script = TestGraphFactory.Script("配置样例");
        script.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主图"));
        script.RunSettings.StartHotkey.Key = "F8";
        script.RunSettings.StopHotkey.Key = "F10";
        return script;
    }

    private static ScriptRunEdit Change(ContentAssetViewModel script)
    {
        var current = ScriptRunEdit.From(script.RunSettings);
        return current with { Count = "4", Start = current.Start with { Key = "F11" } };
    }

    [STATestMethod]
    public void EditingIsNotArmingAndResetDropsOnlyDraft()
    {
        var script = Sample();
        script.UpdateResponse(script.RunSettings);
        var stored = JsonSerializer.Serialize(GraphLibraryMapper.ToContentAssetModel(script));
        script.SetRunEdit(Change(script));
        Assert.IsTrue(script.HasUnsavedChanges);
        Assert.AreEqual("F8", script.ResponseKey);
        StringAssert.Contains(script.TriggerSummary, "F8");
        Assert.IsFalse(script.TriggerSummary.Contains("F11"));
        StringAssert.Contains(script.PendingShortcuts!, "F11");
        StringAssert.Contains(script.ScriptEnabledToolTip, "待保存");
        Assert.AreEqual(4, script.EditingSettings.LoopCount);
        Assert.AreEqual("运行 1 次", script.SavedRunSummary);
        StringAssert.Contains(script.PendingLine!, "运行 4 次");
        StringAssert.Contains(script.PendingLine!, "F11");
        StringAssert.Contains(script.LiveLine, "运行 1 次");
        StringAssert.Contains(script.LiveLine, "F8");
        Assert.AreEqual(1, script.RunSettings.LoopCount);
        Assert.AreEqual(stored, JsonSerializer.Serialize(GraphLibraryMapper.ToContentAssetModel(script)));
        script.SetRunEdit(null);
        Assert.IsFalse(script.HasUnsavedChanges);
        Assert.IsNull(script.PendingShortcuts);
        Assert.AreEqual(1, script.EditingSettings.LoopCount);
        Assert.AreEqual("F8", script.ResponseKey);
    }

    [STATestMethod]
    public void ExportAndNestedCopyTakeValidatedEditsButNoLiveResponse()
    {
        var script = Sample();
        var folder = new ContentAssetViewModel { Kind = ContentAssetKind.Folder, Name = "目录" };
        script.ParentFolderId = folder.Id;
        script.SetRunEdit(Change(script));
        var clones = new AssetCloneService().CloneTree([folder],[folder,script],null);
        var copy = clones.AllClones.Single(a => a.Kind == ContentAssetKind.Script);
        Assert.IsFalse(copy.IsScriptEnabled);
        Assert.AreEqual(4, copy.RunSettings.LoopCount);
        Assert.AreEqual("F11", copy.RunSettings.StartHotkey.Key);
        var package = ProjectArchive.Create([folder,script],script);
        var model = package.Assets.Single();
        Assert.AreEqual(false, model.IsScriptEnabled);
        Assert.AreEqual("F11", model.RunSettings!.StartHotkey.Key);
        Assert.AreEqual(4, model.RunSettings.LoopCount);
        copy.RunSettings.StartHotkey.Key = "F2";
        model.RunSettings.StartHotkey.Key = "F3";
        Assert.AreEqual("F11", script.EditingSettings.StartHotkey.Key);
        Assert.AreEqual("F8", script.RunSettings.StartHotkey.Key);
    }

    [STATestMethod]
    public void InvalidEditsAreRecoverableAndNeverSilentlyReplacedOnTransfer()
    {
        var script = Sample();
        var edit = Change(script) with { Count = "xx" };
        script.SetRunEdit(edit);
        Assert.IsNotNull(script.RunEditError);
        Assert.ThrowsExactly<InvalidOperationException>(() => ProjectArchive.Create([script], script));
        Assert.ThrowsExactly<InvalidOperationException>(() => new AssetCloneService().CloneTree([script],[script],null));
        Assert.AreEqual(edit, script.PendingRunEdit);
        Assert.AreEqual(1, script.RunSettings.LoopCount);
        var other = Sample();
        Assert.AreEqual(1, ProjectArchive.Create([script,other],other).Assets.Count);
    }

    [TestMethod]
    public void DisabledHotkeysDoNotBlockManualModeButTurningThemOnRevalidates()
    {
        var script = TestGraphFactory.Script();
        script.IsScriptEnabled = false;
        script.SetRunEdit(Change(script) with { Mode = ScriptLoopMode.UntilStopped });
        Assert.IsNull(script.RunEditError);
        Assert.AreEqual(ScriptLoopMode.UntilStopped, script.EditingSettings.LoopMode);
        script.IsScriptEnabled = true;
        StringAssert.Contains(script.RunEditError!, "终止");
        script.IsScriptEnabled = false;
        Assert.IsNull(script.RunEditError);
    }
}
