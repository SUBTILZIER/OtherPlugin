using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class EditorNavigationTests
{
    [TestMethod]
    public void CanvasPreferencesCloneAndInvalidValuesRestoreDefaults()
    {
        var settings = new AppSettings { CanvasPattern = CanvasPattern.Grid, NodeTint = NodeTint.Vivid };
        var copy = settings.Clone();
        copy.Normalize();
        Assert.AreEqual(CanvasPattern.Grid, copy.CanvasPattern);
        Assert.AreEqual(NodeTint.Vivid, copy.NodeTint);
        copy.NodeTint = (NodeTint)100;
        copy.CanvasPattern = (CanvasPattern)(-1);
        copy.Normalize();
        Assert.AreEqual(CanvasPattern.Dots, copy.CanvasPattern);
        Assert.AreEqual(NodeTint.Balanced, copy.NodeTint);
        Assert.AreEqual(CanvasPattern.Grid, settings.CanvasPattern);
        foreach (var mode in Enum.GetValues<AppThemeMode>())
        {
            double Strength(NodeTint tint) => AppThemeService.HeaderStrength(mode, tint);
            Assert.IsTrue(Strength(NodeTint.Subtle) < Strength(NodeTint.Balanced));
            Assert.IsTrue(Strength(NodeTint.Vivid) > Strength(NodeTint.Balanced));
        }
    }

    [TestMethod]
    public void SearchCombinesAnnotationsAliasesRuntimeValuesAndStateWithoutMutation()
    {
        var rng = new NumberNodeViewModel("numbers", NumericCatalog.Find(NodeKind.RandomFloat)!);
        rng.TrySetDefault("min", .125);
        rng.FindPin("value")!.RuntimeValue = "0.54418";
        var delayed = new DelayNodeViewModel("delay") { Breakpoint = true, NodeNumber = "N008", Annotation = new("a", "等待接口") };
        var hidden = new DelayNodeViewModel("delay-2") { Disabled = true, Title = "暂时跳过", NodeNumber = "N004" };
        var registry = NodeRegistry.CreateDefault();
        NodeBaseViewModel Find(string query) => GraphNodeSearch.Find([hidden, rng, delayed], registry, query).Single();
        Assert.AreSame(delayed, Find("等待 断点"));
        Assert.AreSame(delayed, Find("有注释 N008"));
        Assert.AreSame(hidden, Find("已禁用 delay"));
        Assert.AreSame(rng, Find("纯运算 random float"));
        Assert.AreSame(rng, Find("54418"));
        Assert.AreSame(rng, Find("125"));
        Assert.AreEqual("0.54418", rng.FindPin("value")!.RuntimeValue);
        Assert.IsFalse(rng.IsSelected);
        Assert.IsEmpty(GraphNodeSearch.Find([hidden, rng, delayed], registry, "不存在的节点"));
    }

    [TestMethod]
    public void SearchRanksExactTitlesThenVisualOrderNotCreationOrder()
    {
        var first = new PrintLogNodeViewModel("first") { Title = "输出日志·B", Y = 80, X = 50 };
        var second = new PrintLogNodeViewModel("second") { Title = "输出日志·A", Y = 80, X = 200 };
        var last = new PrintLogNodeViewModel("last") { Title = "输出日志", Y = 200 };
        var items = GraphNodeSearch.Find([second, first, last], NodeRegistry.CreateDefault(), "输出日志");
        CollectionAssert.AreEqual(new[] { last, first, second }, items);
    }

    [TestMethod]
    public void ExactPhraseWinsOverPartialNumberOrDescriptionWithoutHidingAlternatives()
    {
        var exact = new DelayNodeViewModel("target") { Title = "等待 002", NodeNumber = "N003", Y = 200 };
        var partial = new DelayNodeViewModel("earlier") { Title = "等待 001", NodeNumber = "N002", Y = 0 };
        var registry = NodeRegistry.CreateDefault();
        var matches = GraphNodeSearch.Find([partial, exact], registry, "  等待 002  ");
        CollectionAssert.AreEqual(new[] { exact, partial }, matches);
        Assert.AreSame(partial, GraphNodeSearch.Find([exact, partial], registry, "n002").First());
        Assert.IsFalse(exact.IsSelected);
    }

    [TestMethod]
    public void MatchingNumberPrecedesTitleAndStateWordsStillFilter()
    {
        var sameName = new DelayNodeViewModel("named") { Title = "N012", NodeNumber = "N013", Y = 0 };
        var number = new DelayNodeViewModel("number") { Title = "采样", NodeNumber = "N012", Y = 100 };
        var registry = NodeRegistry.CreateDefault();
        CollectionAssert.AreEqual(new[] { number, sameName },
            GraphNodeSearch.Find([sameName, number], registry, "N012"));
        sameName.Title = "采样 断点";
        Assert.IsEmpty(GraphNodeSearch.Find([sameName, number], registry, "采样 断点"));
    }
}
