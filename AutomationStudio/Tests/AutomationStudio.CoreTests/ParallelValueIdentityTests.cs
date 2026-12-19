using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ParallelValueIdentityTests
{
    [TestMethod]
    [DataRow(PinKind.DateTime, "2026-01-01T00:00:00Z", "2026-01-01T08:00:00+08:00", false)]
    [DataRow(PinKind.DateTime, "2026-01-01T00:00:00Z", "2026-01-01T00:00:00+00:00", true)]
    [DataRow(PinKind.DateTimeArray, "[\"2026-01-01T00:00:00Z\"]", "[\"2026-01-01T08:00:00+08:00\"]", false)]
    [DataRow(PinKind.Float, "0", "-0", false)]
    [DataRow(PinKind.FloatArray, "[0]", "[-0.0]", false)]
    [DataRow(PinKind.FloatArray, "[1,2]", "[1.0, 2.0]", true)]
    [DataRow(PinKind.Array, "[1,2]", "[1, 2]", false)]
    [DataRow(PinKind.Array, "[1,2]", "[1,2]", true)]
    public void SharedWritesMustAgreeOnObservableRepresentation(PinKind kind, string a, string b, bool same)
    {
        foreach (var (old, next) in new[] { (a, b), (b, a) })
        {
            var g = new BlueprintGraph();
            var source = new VariableBinding("源", Type: kind, Literal: old);
            var target = new VariableBinding("目标", Type: kind, Literal: old);
            VariableDefinitions.Save(g.Canvas, null, source);
            VariableDefinitions.Save(g.Canvas, null, target);
            var change = (VariableNodeViewModel)g.Add(SetVariable);
            change.Binding = source with { Literal = next };
            var read = (VariableNodeViewModel)g.Add(GetVariable);
            read.Binding = source;
            var shared = (VariableNodeViewModel)g.Add(SetVariable);
            shared.Binding = target;
            var fork = g.Add(MultiThread);
            g.Link(g.Start, fork);
            g.Link(fork, change, MT.ThreadOutputPinName(1));
            g.Link(change, shared);
            g.Link(fork, shared, MT.ThreadOutputPinName(2));
            g.Link(read, shared, "value", "input");
            g.Print(fork, "conflict", MT.FailedPinName);
            var print = g.Print(fork, "done", MT.CompletedPinName);
            g.Link(shared, print, "value", "message");

            var journal = new ExecutionJournal();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = new GraphRuntimeExecutor { Journal = journal }.Execute(g.Reload(), ".", stop.Token);
            Assert.IsTrue(result.Success, result.Message);
            var rows = journal.Snapshot();
            string expected = same ? RuntimeContext.FormatValue(RuntimeVariables.Parse(source)) : "conflict";
            Assert.AreEqual($"已输出：{expected}", rows.Last().Message);
            if (!same) StringAssert.Contains(rows.Single(r => r.NodeId == fork.Id).Message, "输出冲突");

            // Only a matching writer can represent the same upstream source.
            var state = new RuntimeVariables();
            state.Write(source, null, "source");
            var peer = state.Fork();
            peer.Write(change.Binding, null, "source");
            Assert.AreEqual(same, peer.SameValue(state, source));
            peer.Write(source, null, "different");
            Assert.IsFalse(peer.SameValue(state, source));
        }
    }

    [TestMethod]
    public void ParallelIdentityDoesNotChangeNumericOrArrayEquality()
    {
        var g = new BlueprintGraph();
        var compare = g.Number(FloatEqual, 0.0, -0.0);
        Assert.AreEqual(true, g.Sample(compare));
        var a = ArrayValue.Parse(PinKind.FloatArray, "[0]");
        var b = ArrayValue.Parse(PinKind.FloatArray, "[-0.0]");
        Assert.IsTrue(a.SameItems(b));
    }
}
