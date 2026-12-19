using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ParallelOutputOwnerTests
{
    // Merge in a prescribed order instead of assuming which thread wins.
    // The two workers agree on the output but have different lifetimes.
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public void AnEqualWriteRetainsEveryContributingScope(bool reversed, bool reenterLoop, bool nested)
    {
        using var root = new RuntimeContext();
        root.Set("unrelated", "value", 19);
        var baseline = root.SnapshotValues();
        using var parent = root.Fork(baseline);
        var group = nested ? parent : root;
        var source = group.SnapshotValues();
        using var left = group.Fork(source);
        using var right = group.Fork(source);
        using (var path = new RuntimeContext.ExecutionPath(left))
        {
            path.Enter("shared");
            left.Set("action", "value", 7);
        }
        right.EnterLoop("loop");
        right.Set("action", "value", 7);
        right.LeaveLoop();

        var (first, second) = reversed ? (right, left) : (left, right);
        Assert.IsTrue(group.TryMergeChanges(first.GetChangesSince(source), source, out _));
        Assert.IsTrue(group.TryMergeChanges(second.GetChangesSince(source), source, out _));
        if (nested) Assert.IsTrue(root.TryMergeChanges(parent.GetChangesSince(baseline), baseline, out _));
        Assert.IsTrue(root.TryGetRaw("action", "value", out _));

        if (reenterLoop)
        {
            root.EnterLoop("loop");
            root.LeaveLoop();
        }
        else
        {
            using var path = new RuntimeContext.ExecutionPath(root);
            path.Enter("shared");
        }
        Assert.IsFalse(root.TryGetRaw("action", "value", out _));
        Assert.IsTrue(root.TryGet<int>("unrelated", "value", out var keep) && keep == 19);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BaselineIsNotAnAdditionalWriterAndUntouchedPeersDoNotRestoreIt(bool reverse)
    {
        using var root = new RuntimeContext();
        root.EnterLoop("former");
        root.Set("action", "value", 1);
        root.LeaveLoop();
        var snapshot = root.SnapshotValues();
        using var left = root.Fork(snapshot);
        using var right = root.Fork(snapshot);
        left.EnterLoop("current");
        left.Set("action", "value", 1);
        left.LeaveLoop();
        foreach (var worker in reverse ? new[] { right, left } : [left, right])
            Assert.IsTrue(root.TryMergeChanges(worker.GetChangesSince(snapshot), snapshot, out _));
        root.EnterLoop("former");
        root.LeaveLoop();
        Assert.IsTrue(root.TryGet<int>("action", "value", out var current) && current == 1);
        root.EnterLoop("current");
        root.LeaveLoop();
        Assert.IsFalse(root.TryGetRaw("action", "value", out _));
    }

    private sealed class FakeKeys : IKeyboardAdapter
    {
        internal int Sends { get; private set; }
        public void ExecuteKey(string key, PressReleaseMode mode) => Sends++;
        public void ReleaseAllKeys() => throw new InvalidOperationException("Unexpected global release");
    }

    [TestMethod]
    [DataRow(1, true)]
    [DataRow(2, true)]
    [DataRow(1, false)]
    [DataRow(2, false)]
    public void ASharedActionCannotSupplyAStaleConditionAfterARevisit(int gatedThread, bool revisit)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var fork = g.Add(MultiThread);
        var gate = g.Flow(Gate, ("closed", "False"));
        var value = BooleanWriter(g);
        g.Link(g.Start, seq);
        g.Link(seq, fork, FlowSpec.Path(0));
        g.Link(fork, gate, MT.ThreadOutputPinName(gatedThread));
        g.Link(gate, value);
        g.Link(fork, value, MT.ThreadOutputPinName(3 - gatedThread));
        if (revisit) g.Link(seq, gate, FlowSpec.Path(1), "exec_close");
        CheckCondition(g, value, seq, "exec_out", revisit);
    }

    private static VariableNodeViewModel BooleanWriter(BlueprintGraph g)
    {
        var value = (VariableNodeViewModel)g.Add(SetVariable);
        value.Binding = new("ok", Type: PinKind.Boolean, Literal: "True");
        VariableDefinitions.Save(g.Canvas, null, value.Binding);
        return value;
    }

    // A failure discards staged values but must not resurrect earlier outputs
    // invalidated by the worker. An untouched upstream result remains usable.
    [TestMethod]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    [DataRow(true, false, true)]
    [DataRow(false, false, false)]
    [DataRow(false, false, true)]
    public void ReenteringTheGateRetiresItsValueOnBothContinuations(bool fail, bool reenter, bool nested)
    {
        var g = new BlueprintGraph();
        var seq = g.Flow(Sequence);
        var fork = g.Add(MultiThread);
        var gate = g.Flow(Gate, ("closed", "False"));
        var value = BooleanWriter(g);
        g.Link(g.Start, seq);
        g.Link(seq, gate, FlowSpec.Path(0));
        g.Link(gate, value);
        g.Link(seq, fork, FlowSpec.Path(1));
        var worker = fork;
        if (nested)
        {
            worker = g.Add(MultiThread);
            g.Link(fork, worker, MT.ThreadOutputPinName(1));
        }
        var sub = g.Flow(Sequence);
        g.Link(worker, sub, MT.ThreadOutputPinName(1));
        if (reenter) g.Link(sub, gate, FlowSpec.Path(0), "exec_close");
        else g.Print(sub, "noop", FlowSpec.Path(0));
        var inc = (VariableNodeViewModel)g.Add(Increment);
        inc.Binding = new("counter", Type: PinKind.Integer, Literal: fail ? "2147483647" : "0");
        VariableDefinitions.Save(g.Canvas, null, inc.Binding);
        g.Link(sub, inc, FlowSpec.Path(1));

        CheckCondition(g, value, fork, fail ? MT.FailedPinName : MT.CompletedPinName, reenter);
    }

    private static void CheckCondition(BlueprintGraph g, VariableNodeViewModel value, NodeBaseViewModel parent,
        string port, bool retired)
    {
        var branch = g.Add(If);
        g.Link(parent, branch, port);
        g.Link(value, branch, "value", "condition");
        var key = (KeyboardNodeViewModel)g.Add(Keyboard);
        key.Key = "Q";
        key.OperationMode = PressReleaseMode.Click;
        g.Link(branch, key, "exec_true");
        var input = new FakeKeys();
        var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(null!, input, null!, null!, null!, null!),
            NodeRegistry.CreateDefault());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = runtime.Execute(g.Reload(), ".", timeout.Token);
        Assert.AreEqual(!retired, result.Success, result.Message);
        if (retired) StringAssert.Contains(result.Message, "未提供布尔值");
        Assert.AreEqual(retired ? 0 : 1, input.Sends);
    }
}
