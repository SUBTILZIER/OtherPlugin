using System.Diagnostics;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class BlueprintFlowTests
{
    private static (BlueprintGraph graph, ForLoopNodeViewModel loop) Loop(int times)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = times;
        g.Link(g.Start, loop);
        return (g, loop);
    }

    [TestMethod]
    public void SequenceUsesStablePortsAndSwitchDoesNotCoerceStrings()
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var sw = g.Flow(SwitchString, ("selection", "001"), ("case_0", "1"), ("case_1", "001"));
        g.Link(g.Start, seq);
        g.Print(seq, "first", FlowSpec.Path(0));
        g.Link(seq, sw, FlowSpec.Path(1));
        g.Print(sw, "wrong", FlowSpec.Path(0));
        g.Print(sw, "second", FlowSpec.Path(1));
        var port = sw.FindPin(FlowSpec.Path(1));
        g.Print(sw, "fallback", "exec_default");
        Assert.IsTrue(seq.AddDynamicPin());
        g.Print(seq, "last", FlowSpec.Path(2));
        g.Print(seq, "done");
        g.Run("first|second|last|done");
        sw.SetDefault("case_1", "abc");
        Assert.AreSame(port, sw.FindPin(FlowSpec.Path(1)));
        g.Run("first|fallback|last|done");
        sw.SetDefault("selection", "ABC");
        sw.SetDefault("ignore_case", "True");
        g.Run("first|second|last|done");
        var preview = new FinalCodePreviewGenerator().Generate(g.Reload(), "例", GraphAssetKind.EventGraph);
        Assert.IsNull(preview.ErrorMessage);
        Assert.IsTrue(preview.Text.IndexOf("first", StringComparison.Ordinal) < preview.Text.IndexOf("second", StringComparison.Ordinal));
        StringAssert.Contains(preview.Text, "switch_string");
        StringAssert.Contains(preview.Text, "default");
        sw.SetDefault("case_0", "ABC");
        var check = new GraphValidator().Validate(g.Reload(false));
        Assert.IsTrue(check.HasErrors && check.Issues.Any(i => i.NodeId == sw.Id && i.Message.Contains("重复")));
    }

    [TestMethod]
    public void SwitchIntMatchesZeroNegativeAndDefaultAndDetectsNumericDuplicates()
    {
        var (g, loop) = Loop(4);
        var sw = g.Flow(SwitchInteger, ("case_0", "2"), ("case_1", "-1"));
        var sub = g.Number(IntegerSubtract, 0, 1);
        g.Link(loop, sw, "exec_loop_body");
        g.Link(loop, sub, "index", "a");
        g.Link(sub, sw, "value", "selection");
        g.Print(sw, "two", FlowSpec.Path(0));
        g.Print(sw, "negative", FlowSpec.Path(1));
        g.Print(sw, "other", "exec_default");
        g.Run("negative|other|other|two");
        sw.SetDefault("case_1", "02");
        Assert.IsTrue(new GraphValidator().Validate(g.Reload(false)).HasErrors);
    }

    [TestMethod]
    public void SequenceStopsOnBreakOrContinueAndDoesNotRecurse()
    {
        foreach (var kind in new[] { LoopBreak, LoopContinue })
        {
            var (g, loop) = Loop(3);
            var seq = g.Flow(Sequence);
            g.Link(loop, seq, "exec_loop_body");
            g.Link(g.Print(seq, "yes", FlowSpec.Path(0)), g.Add(kind));
            g.Print(seq, "no", FlowSpec.Path(1));
            g.Print(seq, "also no");
            g.Print(loop, "end", "exec_completed");
            g.Run(kind == LoopBreak ? "yes|end" : "yes|yes|yes|end");
        }
        var recursive = new BlueprintGraph();
        var node = recursive.Flow(Sequence);
        recursive.Link(recursive.Start, node);
        recursive.Link(recursive.Print(node, "run once", FlowSpec.Path(0)), node);
        Assert.IsFalse(new GraphRuntimeExecutor().Execute(recursive.Reload(false), ".").Success);
    }

    [TestMethod]
    public void StatefulNodesKeepStateAcrossIterationsNotAcrossRuns()
    {
        var (g, loop) = Loop(5);
        var seq = g.Flow(Sequence);
        seq.AddDynamicPin();
        var once = g.Flow(DoOnce);
        var twice = g.Flow(DoN, ("limit", "2"));
        var alternate = g.Flow(FlipFlop);
        g.Link(loop, seq, "exec_loop_body");
        g.Link(seq, once, FlowSpec.Path(0)); g.Print(once, "once");
        g.Link(seq, twice, FlowSpec.Path(1)); g.Link(twice, g.Print(twice, ""), "count", "message");
        g.Link(seq, alternate, FlowSpec.Path(2));
        g.Print(alternate, "A", "exec_a"); g.Print(alternate, "B", "exec_b");
        var plan = g.Reload();
        for (int i = 0; i < 2; i++) g.Run("once|1|A|2|B|A|B|A", plan);
    }

    [TestMethod]
    public void ResetAndGateChangesOnlyAffectLaterEntriesEvenViaReroute()
    {
        var (g, loop) = Loop(3);
        var seq = g.Flow(Sequence);
        seq.AddDynamicPin(); seq.AddDynamicPin();
        var gate = g.Flow(Gate);
        var once = g.Flow(DoOnce, ("closed", "True"));
        var reroute = new RerouteNodeViewModel("turn", PinKind.Execution);
        g.Canvas.AddNode(reroute);
        g.Link(loop, seq, "exec_loop_body");
        g.Link(seq, once, FlowSpec.Path(0));
        g.Print(once, "once");
        g.Link(seq, once, FlowSpec.Path(1), "exec_reset");
        g.Link(seq, reroute, FlowSpec.Path(2), "in");
        g.Link(reroute, gate, "out", "exec_toggle");
        g.Link(seq, gate, FlowSpec.Path(3));
        g.Print(gate, "gate");
        var steps = g.Run("gate|once|once|gate");
        Assert.AreEqual(3, steps.Count(s => s.ArrivedBy?.TargetPinName == "exec_reset"));
        Assert.AreEqual(3, steps.Count(s => s.ArrivedBy?.TargetPinName == "exec_toggle"));
        Assert.AreEqual(12, steps.Count(s => s.ArrivedBy?.SourceNodeId == seq.Id));
    }

    [TestMethod]
    public void MultiGateDoesNotRepeatUntilExhausted()
    {
        var (g, loop) = Loop(7);
        var gate = g.Flow(MultiGate, ("start", "1"), ("loop", "True"));
        gate.AddDynamicPin();
        g.Link(loop, gate, "exec_loop_body");
        for (int i = 0; i < 3; i++)
            g.Link(gate, g.Print(gate, "", FlowSpec.Path(i)), "index", "message");
        g.Run("1|2|0|1|2|0|1");
        gate.SetDefault("loop", "False");
        g.Run("1|2|0");
        gate.SetDefault("random", "True");
        var journal = new ExecutionJournal();
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(g.Reload(), ".");
        Assert.IsTrue(result.Success);
        var choices = journal.Snapshot().Where(r => r.NodeId == gate.Id && r.NextPin != null).Select(r => r.NextPin!).ToArray();
        CollectionAssert.AreEquivalent(new[] { FlowSpec.Path(0), FlowSpec.Path(1), FlowSpec.Path(2) }, choices);
    }

    [TestMethod]
    public void DynamicInspectorChangesTheMatchingCaseWithoutReplacingItsPinOrDroppingConnections()
    {
        foreach (var spec in FlowCatalog.All)
        {
            var g = new BlueprintGraph();
            var n = g.Flow(spec.Kind);
            g.Link(g.Start, n);
            if (spec.Dynamic)
            {
                var pin = n.FindPin(FlowSpec.Path(0));
                g.Print(n, "case", FlowSpec.Path(0));
                while (n.CanAddDynamicPin) Assert.IsTrue(n.AddDynamicPin());
                Assert.AreEqual(FlowSpec.MaxPaths, n.Paths);
                Assert.IsFalse(n.AddDynamicPin());
                while (n.CanRemoveDynamicPin) Assert.IsTrue(n.RemoveLastDynamicPin());
                Assert.AreEqual(spec.Minimum, n.Paths);
                Assert.AreSame(pin, n.FindPin(FlowSpec.Path(0)));
            }
            var provider = new FlowInspectorProvider();
            var inspector = new InspectorViewModel();
            provider.Load(n, inspector);
            if (spec.IsSwitch) inspector.Find(FlowSpec.Case(0))!.Value = "13";
            provider.Apply(n, inspector);
            if (spec.IsSwitch) StringAssert.Contains(n.FindPin(FlowSpec.Path(0))!.Label, "13");
            var restored = g.Reload().Index.GetNode(n.Id)!;
            Assert.AreEqual(n.Paths, spec.Count(restored.ValueInputs));
            foreach (var (key, value) in n.Snapshot()) Assert.AreEqual(value, restored.ValueInputs![key]);
        }
    }

    [TestMethod]
    public void IntegerAndFloatCountersWriteOnceAndReportOverflow()
    {
        foreach (var type in new[] { PinKind.Integer, PinKind.Float })
        {
            var (g, loop) = Loop(3);
            var binding = new VariableBinding("计数", Type: type, Literal: type == PinKind.Integer ? "1" : "0.5");
            VariableDefinitions.Save(g.Canvas, null, binding);
            var inc = (VariableNodeViewModel)g.Add(Increment);
            var dec = (VariableNodeViewModel)g.Add(Decrement);
            inc.Binding = dec.Binding = binding;
            g.Link(loop, inc, "exec_loop_body");
            g.Link(inc, g.Print(inc, ""), "value", "message");
            g.Link(loop, dec, "exec_completed");
            g.Link(dec, g.Print(dec, ""), "value", "message");
            VariableDefinitions.Save(g.Canvas, binding, binding with { Name = "已重命名" });
            Assert.AreEqual("已重命名", inc.Binding.Name);
            g.Run(type == PinKind.Integer ? "2|3|4|3" : "1.5|2.5|3.5|2.5");
        }
        var over = new BlueprintGraph();
        var step = (VariableNodeViewModel)over.Add(Increment);
        step.Binding = new("溢出", Type: PinKind.Integer, Literal: "2147483647");
        over.Link(over.Start, step);
        var result = new GraphRuntimeExecutor().Execute(over.Reload(), ".");
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "32");
    }

    [TestMethod]
    public void NestedReturnStopsSequenceAndTypedFunctionOutputSurvivesCustomEvent()
    {
        GraphParameterDefinition arg = new() { Id = "arg", Name = "毫秒", Type = GraphParameterType.Real, DefaultValue = "0.0" };
        GraphRuntimeConnection Edge(string a, string b, string port = "exec_out") =>
            new(a, port, PinKind.Execution, b, "exec_in", PinKind.Execution);
        var seq = NodeSerializer.ToRuntimeNode(new FlowNodeViewModel("seq", FlowCatalog.Find(Sequence)!));
        var once = NodeSerializer.ToRuntimeNode(new FlowNodeViewModel("once", FlowCatalog.Find(DoOnce)!));
        var fn = new GraphExecutionPlan([
            GraphRuntimeNode.ForAssetNode("in","入口",FunctionEntry,[arg]),
            seq,once,GraphRuntimeNode.ForAssetNode("out","返回",FunctionReturn,[arg]),
            GraphRuntimeNode.ForPrintLog("skip","错误","不应执行")
        ], [
            Edge("in","seq"),Edge("seq","once",FlowSpec.Path(0)),Edge("once","out"),
            Edge("seq","skip",FlowSpec.Path(1)),
            new("in","arg",PinKind.Float,"out","arg",PinKind.Float)
        ])
        { GraphId = "fn" };
        var ev = new GraphExecutionPlan([
            GraphRuntimeNode.ForCustomEvent("entry","接收","event",[arg]),
            GraphRuntimeNode.ForPrintLog("log","打印","")
        ], [Edge("entry", "log"), new("entry", "arg", PinKind.Float, "log", "message", PinKind.String)])
        { GraphId = "ev" };
        var literal = new NumberNodeViewModel("n", NumericCatalog.Find(IntegerConstant)!);
        literal.TrySetDefault("literal", 497);
        var main = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("s","开始"), GraphRuntimeNode.ForForLoop("f","循环",2,false),
            NodeSerializer.ToRuntimeNode(literal),
            GraphRuntimeNode.ForFunctionCall("call","调用","fn",[arg],[arg]),
            GraphRuntimeNode.ForCustomEventCall("emit","触发","event",[arg])
        ], [
            Edge("s","f"),Edge("f","call","exec_loop_body"),Edge("call","emit"),
            new("n","value",PinKind.Integer,"call","arg",PinKind.Float),
            new("call","arg",PinKind.Float,"emit","arg",PinKind.Float)
        ])
        { GraphId = "main" };
        var journal = new ExecutionJournal();
        var library = new RuntimeAssetLibrary(new Dictionary<string, GraphExecutionPlan> { { "fn", fn } },
            new Dictionary<string, RuntimeCustomEventTarget> { { "event", new("event", "接收", "ev", ev, "entry") } });
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(main, ".", library, default, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        var steps = journal.Snapshot();
        Assert.IsFalse(steps.Any(s => s.NodeId == "skip"));
        Assert.AreEqual(2, steps.Count(s => s.NodeId == "out"));
        Assert.AreEqual(2, steps.Count(s => s.NodeId == "log" && s.Message == "已输出：497.0"));
    }

    [TestMethod]
    public void WaitRereadsConditionHasTimeoutAndHonorsCancellation()
    {
        var g = new BlueprintGraph();
        var wait = g.Flow(WaitUntil, ("timeout_ms", "30"), ("interval_ms", "10"));
        g.Link(g.Start, wait);
        var file = g.Tool(FileExists);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tmp");
        file.SetDefault("path", path);
        g.Link(file, wait, "value", "condition");
        g.Print(wait, "yes"); g.Print(wait, "timeout", "exec_timeout");
        g.Run("timeout");
        wait.SetDefault("timeout_ms", "2000");
        var plan = g.Reload();
        var worker = Task.Run(async () => { await Task.Delay(80); await File.WriteAllTextAsync(path, "ok"); });
        try
        {
            g.Run("yes", plan);
            worker.GetAwaiter().GetResult();
            var dir = g.Tool(DirectoryExists, Path.GetDirectoryName(path)!);
            Assert.AreEqual(true, g.Sample(dir)["value"]);
        }
        finally
        {
            worker.GetAwaiter().GetResult();
            File.Delete(path);
        }
        wait.SetDefault("timeout_ms", "0");
        wait.SetDefault("interval_ms", "10000");
        var forever = g.Reload();
        using var cts = new CancellationTokenSource(50);
        var duration = Stopwatch.StartNew();
        Assert.ThrowsExactly<OperationCanceledException>(() => new GraphRuntimeExecutor().Execute(forever, ".", cts.Token));
        Assert.IsTrue(duration.Elapsed < TimeSpan.FromSeconds(2));
    }
}
