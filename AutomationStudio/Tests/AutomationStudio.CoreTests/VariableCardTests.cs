using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class VariableCardTests
{
    [TestMethod]
    public void UnmeasuredCardsShareTheCenterAndKeepTypedPins()
    {
        var center = new Point(-13.875, 817.25);
        foreach (var type in Enum.GetValues<PinKind>().Where(k => k != PinKind.Execution))
        {
            var binding = new VariableBinding("坐标", VariableScope.Script, type, VariableBinding.Default(type));
            var get = new VariableNodeViewModel("read", NodeKind.GetVariable, binding);
            var set = new VariableNodeViewModel("write", NodeKind.SetVariable, binding);
            foreach (var node in new[] { get, set })
            {
                node.CenterAt(center);
                Assert.AreEqual(center.X, node.X + node.Width / 2);
                Assert.AreEqual(center.Y, node.Y + node.Height / 2);
                Assert.AreEqual(type, node.FindPin("value")!.Kind);
                Assert.AreEqual(node.Width - NodeBaseViewModel.PinAnchorInset, node.GetPinAnchor(node.FindPin("value")!).X);
            }
            Assert.AreEqual(0, get.InputPins.Count);
            Assert.AreEqual(1, get.OutputPins.Count);
            Assert.AreEqual(get.Height / 2, get.GetPinAnchor(get.OutputPins.Single()).Y);
            Assert.AreEqual(type, set.FindPin("input")!.Kind);
            Assert.AreEqual(2, set.InputPins.Count);
            Assert.AreEqual(2, set.OutputPins.Count);
            Assert.AreEqual(set.GetPinAnchor(set.FindPin("exec_in")!).Y, set.GetPinAnchor(set.FindPin("exec_out")!).Y);
            Assert.AreEqual(set.GetPinAnchor(set.FindPin("input")!).Y, set.GetPinAnchor(set.FindPin("value")!).Y);
            Assert.AreEqual(PinViewModel.PinRowHeight,
                set.GetPinAnchor(set.FindPin("input")!).Y - set.GetPinAnchor(set.FindPin("exec_in")!).Y);
        }
    }

    [TestMethod]
    public void CompactLabelsKeepTheFullNameAndScopeInTheGuide()
    {
        string name = new string('名', 64);
        var get = new VariableNodeViewModel("read", NodeKind.GetVariable);
        var changes = new List<string?>();
        get.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        get.Binding = new VariableBinding(name, VariableScope.Script, PinKind.PointArray, "[]");
        Assert.IsTrue(changes.Contains(nameof(get.VariableLabel)));
        Assert.AreEqual(name, get.VariableLabel);
        var guide = NodeGuide.Describe(get);
        StringAssert.Contains(guide.Title, name);
        StringAssert.Contains(guide.Title, "脚本");
        StringAssert.Contains(guide.Title, "坐标数组");
        get.Binding = get.Binding with { Name = "" };
        Assert.AreEqual("未命名变量", get.VariableLabel);
        Assert.AreEqual("", get.Binding.Name);
    }

    [TestMethod]
    public void ReadTextAndDragContoursAreLegibleOnBothPalettes()
    {
        foreach (var theme in Enum.GetValues<AppThemeMode>())
        {
            var colors = AppThemeService.PaletteFor(theme, null, .62);
            foreach (var role in new[] { "StudioNodeTextBrush", "VariableReadTextBrush" })
                Assert.IsTrue(AppThemeService.Ratio(colors[role], colors["VariableReadFillBrush"]) >= 4.5, role);
            foreach (var role in new[] { "VariableReadTextBrush", "VariableWriteStrokeBrush" })
                Assert.IsTrue(AppThemeService.Ratio(colors[role], colors["EditorCanvasBackgroundBrush"]) >= 3, role);
        }
    }
}
