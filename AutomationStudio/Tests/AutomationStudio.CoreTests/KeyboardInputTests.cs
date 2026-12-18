using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes.Input.Keyboard;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class KeyboardInputTests
{
    [TestMethod]
    public void OptionsAreSupportedAndInvalidLegacyValuesAreNotSilentlyLost()
    {
        var keyboard = new KeyboardNodeViewModel("kbd") { Key = "Easda" };
        Assert.AreEqual(PressReleaseMode.Click, keyboard.OperationMode);
        var panel = new InspectorViewModel();
        var provider = new InputNodeInspectorProvider();
        provider.Load(keyboard, panel);
        var key = panel.Find("key")!;
        Assert.IsTrue(key.IsEnum);
        Assert.IsFalse(key.IsValid);
        StringAssert.Contains(key.HelpText!, "Easda");
        CollectionAssert.AreEqual(KeyboardKeys.Names.ToArray(), key.Options.Skip(1).Select(o => o.Value).ToArray());
        Assert.IsTrue(key.Options.Skip(1).All(o => KeyboardKeys.VirtualKey(o.Value) != 0));
        key.SelectedOption = "NotAKey";
        provider.Apply(keyboard, panel);
        Assert.AreEqual("Easda", keyboard.Key);
        key.SelectedOption = "E";
        provider.Apply(keyboard, panel);
        Assert.AreEqual("E", keyboard.Key);
        Assert.IsTrue(key.IsValid);
        key.SelectedOption = "";
        provider.Apply(keyboard, panel);
        Assert.AreEqual("", keyboard.Key);
    }

    [TestMethod]
    public void SavedPressStillMeansPress()
    {
        var old = new KeyboardNodeViewModel("kbd") { Key = "E", OperationMode = PressReleaseMode.Press, TriggerCount = 3 };
        var saved = NodeSerializer.ToFileModel(old);
        var loaded = (KeyboardNodeViewModel)NodeSerializer.FromFileModel(saved)!;
        Assert.AreEqual(PressReleaseMode.Press, loaded.OperationMode);
        Assert.AreEqual(3, loaded.TriggerCount);
    }

    [TestMethod]
    [DataRow("keyboard", "Easda")]
    [DataRow("key_chord", "Ctrl+Easda")]
    [DataRow("key_chord", "Ctrl++V")]
    [DataRow("key_chord", "Ctrl+Control+C")]
    [DataRow("key_chord", "Ctrl+LeftCtrl+C")]
    public void InvalidInputStopsCompileAndExecutionBeforeAnyKeyIsSent(string kind, string bad)
    {
        var script = TestGraphFactory.Script();
        var keyNode = TestGraphFactory.Node("n2", kind);
        if (kind == "keyboard") keyNode.Key = bad;
        else keyNode.Text = bad;
        var graph = TestGraphFactory.Graph("Main", GraphAssetKind.EventGraph, GraphEntryRole.MainEvent,
            TestGraphFactory.Node("n1","start"), keyNode);
        script.EventGraphs.Add(graph);
        var result = new GraphCompileService().Compile([script]);
        Assert.IsTrue(result.Issues.Any(x => x.Severity == GraphValidationSeverity.Error &&
            x.NodeId == "n2" && x.GraphId == graph.Id && x.AssetId == script.Id && x.Message.Contains("按键")));
        var runtime = NodeSerializer.ToRuntimeNode(NodeSerializer.FromFileModel(keyNode)!);
        var device = new Recorder();
        using var context = new RuntimeContext();
        var request = device.Request(runtime, context);
        Assert.IsTrue(new GraphValidator().Validate(request.Plan).Issues.Any(x =>
            x.Severity == GraphValidationSeverity.Error && x.NodeId == "n2" && x.Message.Contains("按键")));
        var step = kind == "keyboard" ? new KeyboardNodeExecutor().Execute(request) : new KeyChordNodeExecutor().Execute(request);
        Assert.IsFalse(step.ContinueExecution);
        Assert.IsEmpty(device.Events);
    }

    [TestMethod]
    public void ClickRepeatsAndChordAliasesUseTheSameCatalog()
    {
        using var context = new RuntimeContext();
        var device = new Recorder();
        var key = GraphRuntimeNode.ForKeyboard("n2","键盘",PressReleaseMode.Click,"e",3,1);
        Assert.IsTrue(new KeyboardNodeExecutor().Execute(device.Request(key, context)).Success);
        CollectionAssert.AreEqual(new[] { "Click:E", "Click:E", "Click:E" }, device.Events);
        device.Events.Clear();
        var chord = GraphRuntimeNode.ForKeyChord("n3","组合键","Ctrl + Shift + Esc",PressReleaseMode.Click,1,1);
        Assert.IsTrue(new KeyChordNodeExecutor().Execute(device.Request(chord, context)).Success);
        CollectionAssert.AreEqual(new[] { "Press:Control","Press:Shift","Press:Escape",
            "Release:Escape","Release:Shift","Release:Control" }, device.Events);
        Assert.AreEqual(KeyboardKeys.VirtualKey("D1"), KeyboardKeys.VirtualKey("1"));
        Assert.AreEqual(KeyboardKeys.VirtualKey("DeleteKey"), KeyboardKeys.VirtualKey("Delete"));
    }

    [TestMethod]
    public void KeypadAndNavigationDifferAndGenericModifiersUseLeftHoldCounters()
    {
        static bool Extended(string key) => Win32KeyboardAdapter.IsExtendedKey(KeyboardKeys.PhysicalKey(key));
        foreach (string key in new[] { "Up", "Down", "Left", "Right", "Insert", "Delete", "Home", "End",
            "PageUp", "PageDown", "Divide", "RControl", "RAlt", "Apps", "LWin", "RWin" })
            Assert.IsTrue(Extended(key), key);
        foreach (string key in new[] { "Add", "Subtract", "Multiply", "Decimal", "LControl", "Shift", "RShift", "Alt" }
            .Concat(Enumerable.Range(0,10).Select(i => "NumPad" + i)))
            Assert.IsFalse(Extended(key), key);
        foreach (string key in new[] { "Shift", "Control", "Alt" })
        {
            Assert.AreEqual(KeyboardKeys.PhysicalKey(key), KeyboardKeys.PhysicalKey("L" + key));
            Assert.AreNotEqual(KeyboardKeys.PhysicalKey(key), KeyboardKeys.PhysicalKey("R" + key));
        }
    }

    private sealed class Recorder : IKeyboardAdapter
    {
        public readonly List<string> Events = [];
        public void ExecuteKey(string key, PressReleaseMode mode) => Events.Add($"{mode}:{key}");
        public void ReleaseAllKeys() { }
        public NodeExecutionRequest Request(GraphRuntimeNode key, RuntimeContext context) =>
            new(new GraphExecutionPlan([GraphRuntimeNode.ForStart("n1","开始"), key], []), key, context, "",
                new RuntimeAdapters(null!, this, null!, null!, null!, null!), default);
    }
}
