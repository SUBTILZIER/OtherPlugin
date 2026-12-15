using System.Windows;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class WorkbenchInputTests
{
    [TestMethod]
    public void DefaultBindingsAreValidAndDigitsRoundTrip()
    {
        var bindings = ShortcutBindingService.CreateDefaults();
        Assert.IsEmpty(ShortcutBindingService.FindConflicts(bindings));
        foreach (var pair in bindings)
        {
            Assert.IsTrue(ShortcutBindingService.TryParse(pair.Value, out var gesture));
            Assert.IsNotNull(gesture);
            Assert.AreEqual(pair.Value, ShortcutBindingService.Format(gesture));
        }

        for (int digit = 0; digit <= 9; digit++)
        {
            Assert.IsTrue(ShortcutBindingService.TryParse("Ctrl+" + digit, out var gesture));
            Assert.AreEqual((Key)((int)Key.D0 + digit), gesture?.Key);
        }
        foreach (string bad in new[] { "1,2", "0009", "Alt++1", "Ctrl+LeftCtrl", "NoSuchModifier+Z" })
            Assert.IsFalse(ShortcutBindingService.TryParse(bad, out _), bad);
    }

    [TestMethod]
    public void RebindingAndUnbindingReplaceTheOriginalKey()
    {
        var settings = new AppSettings();
        var shortcuts = settings.EditorShortcuts;
        shortcuts["FitGraph"] = "G";
        shortcuts["ResetZoom"] = "";
        settings.Normalize();
        var router = new EditorCommandRouter();
        router.Configure(shortcuts);
        Assert.AreEqual(EditorShortcutAction.FitGraph, router.Resolve(Key.G, ModifierKeys.None, false));
        Assert.IsNull(router.Resolve(Key.F, ModifierKeys.None, false));
        Assert.IsNull(router.Resolve(Key.D0, ModifierKeys.None, false));
        Assert.IsNull(router.Resolve(Key.G, ModifierKeys.Control, false));
        Assert.AreEqual("", settings.Clone().EditorShortcuts["ResetZoom"]);
        Assert.AreEqual(EditorShortcutAction.DeleteNodes, router.Resolve(Key.Delete, ModifierKeys.None, false));
        Assert.AreEqual(EditorShortcutAction.DeleteContent, router.Resolve(Key.Delete, ModifierKeys.None, true));
    }

    [TestMethod]
    public void PaletteAlwaysFitsAtViewportEdges()
    {
        foreach (var size in new[] { new Size(697,325), new Size(300,220), new Size(1280,790) })
        {
            var bounds = NodePaletteController.PaletteBounds(size, new Point(size.Width - 1, size.Height - 1), 500);
            Assert.IsTrue(bounds.Right <= size.Width - 8 && bounds.Bottom <= size.Height - 8);
            Assert.IsTrue(bounds.Top >= 8 && bounds.Left >= 8);
        }
    }

    [TestMethod]
    public void WheelZoomIsSymmetricAndRespectsLimits()
    {
        double zoom = 1;
        for (int i = 0; i < 100; i++)
        {
            zoom = CanvasPanZoomController.WheelZoom(zoom, 120);
            zoom = CanvasPanZoomController.WheelZoom(zoom, -120);
        }
        Assert.AreEqual(1d, zoom, 1e-9);
        Assert.AreEqual(2.5d, CanvasPanZoomController.WheelZoom(2.5, 120));
        Assert.AreEqual(.1d, CanvasPanZoomController.WheelZoom(.1, -120));
    }

    [TestMethod]
    public void PinSuggestionsPreferExactKindsAndKeepExecutionOutOfStrings()
    {
        var registry = NodeRegistry.CreateDefault();
        var output = new FindImageNodeViewModel("p").FindPin("result")!;
        Assert.IsTrue(registry.TryGetDefinition(NodeKind.If, out var branch));
        Assert.IsTrue(registry.TryGetDefinition(NodeKind.PrintLog, out var log));
        Assert.AreEqual(0, NodePaletteController.ConnectionRank(branch, output));
        Assert.AreEqual(1, NodePaletteController.ConnectionRank(log, output));
        Assert.IsFalse(GraphEditorService.CompatibleKinds(PinKind.Execution, PinKind.String));
        Assert.IsFalse(GraphEditorService.CompatibleKinds(PinKind.Boolean, PinKind.Execution));
    }
}
