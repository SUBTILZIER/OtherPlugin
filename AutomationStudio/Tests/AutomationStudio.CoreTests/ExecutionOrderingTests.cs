using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using MT = AutomationStudioWpf.Graph.MultiThreadNodeViewModel;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ExecutionOrderingTests
{
    [TestMethod]
    [DataRow("early", false)]
    [DataRow("earlyShared", false)]
    [DataRow("sibling", false)]
    [DataRow("siblingShared", false)]
    [DataRow("later", true)]
    [DataRow("after", true)]
    [DataRow("joined", true)]
    public void ExitVisibilityFollowsTheActualContinuation(string mode, bool valid)
    {
        foreach (var kind in new[] { ForLoop, ForRange, ForEachLoop, WhileLoop })
        {
            var g = new BlueprintGraph();
            var loop = g.Add(kind);
            if (loop is WhileLoopNodeViewModel w) w.ConditionValue = true;
            var print = g.Add(PrintLog);
            var convert = g.Tool(BooleanToText);
            g.Link(loop, convert, IterationCatalog.ConditionExit, "input");
            g.Link(convert, print, "value", "message");
            if (mode is "sibling" or "siblingShared" or "joined")
            {
                var fork = g.Add(MultiThread);
                g.Link(g.Start, fork);
                g.Link(fork, loop, MT.ThreadOutputPinName(1));
                if (mode != "joined") g.Link(fork, print, MT.ThreadOutputPinName(2));
                if (mode != "sibling") g.Link(fork, print, MT.CompletedPinName);
            }
            else
            {
                var seq = g.Flow(Sequence);
                g.Link(g.Start, seq);
                g.Link(seq, loop, FlowSpec.Path(valid ? 0 : 1));
                g.Link(seq, print, mode == "after" ? "exec_out" : FlowSpec.Path(valid ? 1 : 0));
                if (mode == "earlyShared")
                {
                    Assert.IsTrue(seq.AddDynamicPin());
                    g.Link(seq, print, FlowSpec.Path(2));
                }
            }
            var plan = g.Reload(false);
            var validation = new GraphValidator().Validate(plan);
            Assert.AreEqual(!valid, validation.HasErrors, $"{mode} {kind}");
            if (valid) g.Run(kind == WhileLoop ? "True" : "False", plan);
            else Assert.IsTrue(validation.Issues.Any(i => i.NodeId == print.Id && i.Message.Contains("条件退出")));
        }
    }

    [TestMethod]
    [DataRow(LoopContinue)]
    [DataRow(LoopBreak)]
    public void StaticJumpToLoopBodyPreservesMarkerScope(NodeKind kind)
    {
        var g = new BlueprintGraph();
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 2;
        var jump = (ToDoNodeViewModel)g.Add(ToDo);
        var step = (PrintLogNodeViewModel)g.Add(PrintLog);
        step.Message = "body";
        jump.TargetNodeId = step.Id;
        jump.TargetNodeNumber = step.NodeNumber;
        jump.TargetNodeTitle = step.Title;
        g.Link(g.Start, loop);
        g.Link(loop, jump, "exec_loop_body");
        g.Link(step, g.Add(kind));
        g.Print(loop, "end", "exec_completed");
        g.Run(kind == LoopBreak ? "body|end" : "body|body|end");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WorkerCannotReturnForTheCallingFunction(bool nested)
    {
        GraphRuntimeConnection Exec(string from, string port, string to) =>
            new(from, port, PinKind.Execution, to, "exec_in", PinKind.Execution);
        var nodes = new List<GraphRuntimeNode> {
            GraphRuntimeNode.ForAssetNode("entry", "入口", FunctionEntry),
            GraphRuntimeNode.ForMultiThread("fork", "线程", 2),
            GraphRuntimeNode.ForAssetNode("ret", "返回", FunctionReturn),
            GraphRuntimeNode.ForPrintLog("after", "不应执行", "unexpected")
        };
        var wires = new List<GraphRuntimeConnection> {
            Exec("entry", "exec_out", "fork"), Exec("fork", MT.CompletedPinName, "after")
        };
        if (nested)
        {
            nodes.Add(GraphRuntimeNode.ForMultiThread("inner", "子线程", 2));
            wires.Add(Exec("fork", MT.ThreadOutputPinName(1), "inner"));
            wires.Add(Exec("inner", MT.CompletedPinName, "ret"));
        }
        else wires.Add(Exec("fork", MT.ThreadOutputPinName(1), "ret"));
        var fn = new GraphExecutionPlan(nodes, wires) { GraphId = "fn" };
        var result = new GraphValidator().Validate(fn, GraphPlanEntryKind.Function);
        Assert.IsTrue(result.Issues.Any(i => i.NodeId == "ret" && i.Message.Contains("函数返回")));
        var main = new GraphExecutionPlan([
            GraphRuntimeNode.ForStart("start", "开始"),
            GraphRuntimeNode.ForFunctionCall("call", "函数", "fn")
        ], [Exec("start", "exec_out", "call")]);
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        var run = executor.Execute(main, ".", new RuntimeAssetLibrary(
            new Dictionary<string, GraphExecutionPlan> { ["fn"] = fn }, new Dictionary<string, RuntimeCustomEventTarget>()));
        Assert.IsFalse(run.Success);
        Assert.IsFalse(journal.Snapshot().Any(r => r.NodeId == "after"));
    }

    [TestMethod]
    [DataRow("max", 42)]
    [DataRow("max", 13)]
    [DataRow("seed", 42)]
    public void BranchArgumentsCannotReplaceOrAdvanceTheParentsStream(string input, int seed)
    {
        var g = new BlueprintGraph();
        var variable = new VariableBinding("范围", Type: PinKind.Integer,
            Literal: input == "seed" ? seed.ToString() : "100");
        VariableDefinitions.Save(g.Canvas, null, variable);
        var read = (VariableNodeViewModel)g.Add(GetVariable);
        var inc = (VariableNodeViewModel)g.Add(Increment);
        read.Binding = inc.Binding = variable;
        var loop = (ForLoopNodeViewModel)g.Add(ForLoop);
        loop.LoopCount = 8;
        var draw = g.Number(StreamInteger, 1, 100, seed);
        g.Link(read, draw, "value", input);
        g.Link(g.Start, loop);
        var first = g.Print(loop, "", "exec_loop_body");
        var fork = g.Add(MultiThread);
        g.Link(first, fork);
        g.Link(fork, inc, MT.ThreadOutputPinName(1));
        var inner = g.Print(inc, "");
        var last = g.Print(fork, "", MT.CompletedPinName);
        foreach (var log in new[] { first, inner, last }) g.Link(draw, log, "value", "message");
        var plan = g.Reload();
        var parent = GraphRuntimeExecutor.PreviewNumbers(plan, draw.Id, loop.LoopCount, default);
        var privateDraw = new BlueprintGraph();
        var sample = privateDraw.Number(StreamInteger, 1, input == "seed" ? 100 : 101, input == "seed" ? seed + 1 : seed);
        var child = GraphRuntimeExecutor.PreviewNumbers(privateDraw.Reload(), sample.Id, loop.LoopCount, default);
        string expected = string.Join("|", Enumerable.Range(0, loop.LoopCount)
            .SelectMany(i => new[] { parent[i], child[i], parent[i] }));
        g.Run(expected, plan);
        g.Run(expected, plan);
    }
}
