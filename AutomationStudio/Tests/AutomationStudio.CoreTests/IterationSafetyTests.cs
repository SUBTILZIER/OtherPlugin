using System.Drawing;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class IterationSafetyTests
{
    // Never capture or click the desktop. The first lookup hits; later lookups miss.
    private sealed class Device : IMouseAdapter, IPythonScriptAdapter
    {
        internal int Searches, Clicks;
        internal List<Point> Moves { get; } = [];
        public void MoveTo(Point point) => Moves.Add(point);
        public void ExecuteButton(MouseButton button, PressReleaseMode mode) => Clicks++;
        public Point GetPosition() => new(12, 34);
        public void ExecuteScroll(ScrollWheelAction action, int speed, int intervalMs, int durationMs,
            CancellationToken ct) => throw new NotSupportedException();
        public PythonScriptResult RunJsonScript(string path, object payload, TimeSpan timeout, CancellationToken ct) =>
            new(true, 0, ++Searches == 1
                ? """{"found":true,"score":1,"matches":[{"centerX":350,"centerY":217}]}"""
                : """{"found":false,"score":0,"matches":[]}""", "", "");
    }

    [TestMethod]
    [DataRow("switch")]
    [DataRow("gate")]
    [DataRow("failed")]
    [DataRow("external")]
    public void SkippedAndFailedPathsNeverReplayPriorClicks(string path)
    {
        foreach (bool debug in new[] { false, true })
        {
            var f = new Flow();
            var seq = f.Add(NodeKind.Sequence);
            var find = f.Add(NodeKind.FindImage);
            var check = f.Add(NodeKind.If);
            var click = f.Add(NodeKind.MouseClick);
            f.Wire(f.Start, seq);
            f.Wire(find, check, "result", "condition");
            f.Wire(check, click, "exec_true");
            f.Wire(find, click, "center", "position");
            if (path == "switch")
            {
                var flip = f.Add(NodeKind.FlipFlop);
                f.Wire(seq, flip, FlowSpec.Path(0));
                f.Wire(seq, flip, FlowSpec.Path(1));
                f.Wire(flip, find, "exec_a");
                f.Wire(flip, check, "exec_b");
                f.Wire(find, check);
            }
            else
            {
                var fork = f.Add(NodeKind.MultiThread);
                f.Wire(seq, path == "external" ? find : fork, FlowSpec.Path(0));
                f.Wire(seq, fork, FlowSpec.Path(1));
                if (path == "gate")
                {
                    var once = f.Add(NodeKind.DoOnce);
                    f.Wire(fork, once, MultiThreadNodeViewModel.ThreadOutputPinName(1));
                    f.Wire(once, find);
                }
                else
                {
                    var count = new VariableBinding("计数", Type: PinKind.Integer,
                        Literal: path == "external" ? "2147483646" : "2147483647");
                    f.Declare(count);
                    var inc = (VariableNodeViewModel)f.Add(NodeKind.Increment);
                    inc.Binding = count;
                    f.Wire(fork, find, MultiThreadNodeViewModel.ThreadOutputPinName(1));
                    if (path == "external") f.Wire(find, inc);
                    else
                    {
                        var flip = f.Add(NodeKind.FlipFlop);
                        f.Wire(find, flip);
                        f.Wire(flip, inc, "exec_b");
                    }
                    f.Wire(fork, check, MultiThreadNodeViewModel.FailedPinName);
                }
                if (path != "external") f.Wire(fork, check, MultiThreadNodeViewModel.CompletedPinName);
            }
            var result = f.Run(debug);
            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.Message, "未提供布尔值");
            Assert.AreEqual(path is "switch" or "gate" ? 1 : 2, f.Mouse.Searches);
            Assert.AreEqual(path == "external" ? 0 : 1, f.Mouse.Clicks);
            Assert.AreEqual(f.Mouse.Clicks, f.Mouse.Moves.Count);
        }
    }

    [TestMethod]
    [DataRow("static", "static")]
    [DataRow("wire", "static")]
    [DataRow("static", "wire")]
    [DataRow("dynamic", "dynamic")]
    [DataRow("wire", "dynamic")]
    [DataRow("dynamic", "wire")]
    [DataRow("return", "static")]
    public void JumpAndOrdinaryEntriesShareOutputLifetime(string first, string second)
    {
        foreach (bool debug in new[] { true, false })
        {
            var f = new Flow();
            var sequence = f.Add(NodeKind.Sequence);
            var flip = f.Add(NodeKind.FlipFlop);
            var find = f.Add(NodeKind.FindImage);
            var test = f.Add(NodeKind.If);
            var click = f.Add(NodeKind.MouseClick);
            f.Wire(f.Start, sequence);
            f.Wire(flip, find, "exec_a");
            f.Wire(flip, test, "exec_b");
            f.Wire(find, test);
            f.Wire(find, test, "result", "condition");
            f.Wire(test, click, "exec_true");
            f.Wire(find, click, "center", "position");
            void Enter(int port, string mode)
            {
                if (mode == "wire") { f.Wire(sequence, flip, FlowSpec.Path(port)); return; }
                var jump = (ToDoNodeViewModel)f.Add(NodeKind.ToDo);
                if (mode == "dynamic")
                {
                    var title = (ValueToolNodeViewModel)f.Add(NodeKind.TextLiteral);
                    var number = (ValueToolNodeViewModel)f.Add(NodeKind.TextLiteral);
                    title.SetDefault("text", flip.Title);
                    number.SetDefault("text", flip.NodeNumber);
                    f.Wire(title, jump, "value", "target_title");
                    f.Wire(number, jump, "value", "target_number");
                }
                else
                {
                    jump.TargetNodeId = flip.Id;
                    jump.TargetNodeTitle = flip.Title;
                    jump.TargetNodeNumber = flip.NodeNumber;
                    jump.ReturnAfterTarget = mode == "return";
                }
                f.Wire(sequence, jump, FlowSpec.Path(port));
            }
            Enter(0, first);
            Enter(1, second);
            var result = f.Run(debug);
            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.Message, "未提供布尔值");
            Assert.AreEqual(1, f.Mouse.Searches);
            Assert.AreEqual(1, f.Mouse.Clicks);
            Assert.AreEqual(new Point(350, 217), f.Mouse.Moves.Single());
        }
    }

    private sealed class Flow
    {
        private readonly GraphEditorService _editor = new();
        private readonly NodeFactory _factory = new();
        public readonly Device Mouse = new();
        public readonly ExecutionJournal Journal = new();
        public NodeBaseViewModel Start { get; }

        public Flow()
        {
            Start = _factory.CreateStartNode();
            _editor.AddNode(Start);
        }

        public NodeBaseViewModel Add(NodeKind kind)
        {
            var n = _factory.CreateNode(kind, 0, 0);
            switch (n)
            {
                case FindImageNodeViewModel find: find.ImagePath = typeof(Flow).Assembly.Location; break;
                case ForLoopNodeViewModel loop: loop.LoopCount = 2; break;
                case WhileLoopNodeViewModel loop: loop.MaxIterations = 2; break;
                case IterationNodeViewModel { IsEach: true } loop: loop.Items = """["A","B"]"""; break;
                case IterationNodeViewModel { NodeKind: NodeKind.ForRange } loop: loop.SetBound("last_index", 1); break;
                case MouseClickNodeViewModel click: click.OperationMode = PressReleaseMode.Click; break;
            }
            _editor.AddNode(n);
            return n;
        }

        public void Wire(NodeBaseViewModel a, NodeBaseViewModel b, string output = "exec_out", string input = "exec_in")
        {
            var source = a.OutputPins.Single(p => p.Name == output);
            var target = b.InputPins.Single(p => p.Name == input);
            Assert.IsTrue(_editor.CanConnect(source, target, out var why), why);
            _editor.CreateConnection(source, target);
        }

        public void TestIndex(NodeBaseViewModel loop, NodeBaseViewModel target, string field, int index)
        {
            var range = (NumberNodeViewModel)Add(NodeKind.InRange);
            range.TrySetDefault("min", index);
            range.TrySetDefault("max", index);
            Wire(loop, range, "index", "input");
            Wire(range, target, "value", field);
        }

        internal GraphExecutionPlan Plan => _editor.BuildExecutionPlan();

        public void Declare(VariableBinding binding) => VariableDefinitions.Save(_editor, null, binding);

        public GraphExecutionResult Run(bool debug = false)
        {
            var script = TestGraphFactory.Script();
            var main = GraphStructureNormalizer.CreateMainEventGraph("main");
            main.Graph = _editor.ExportGraphModel(main.Name);
            script.EventGraphs.Add(main);
            var build = ScriptBuild.Prepare(GraphWorkspaceReadModel.Create([script]), script.Id);
            Assert.IsTrue(build.Success, string.Join("; ", build.Issues.Select(x => x.Message)));
            var prepared = new GraphExecutionPreflightService().Prepare(build.ReadModel!, script.Id);
            Assert.IsTrue(prepared.Success, string.Join("; ", prepared.Issues.Select(x => x.Message)));
            var runtime = new GraphRuntimeExecutor(new RuntimeAdapters(Mouse, null!, null!, null!, Mouse, null!),
                NodeRegistry.CreateDefault()) { Journal = Journal };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return runtime.Execute(prepared.MainPlan!, ".", prepared.AssetLibrary!, timeout.Token,
                debug ? new ManualDebugSession(new DebugLaunch()) : null);
        }
    }

    [TestMethod]
    [DataRow(NodeKind.ForLoop)]
    [DataRow(NodeKind.ForRange)]
    [DataRow(NodeKind.ForEachLoop)]
    [DataRow(NodeKind.WhileLoop)]
    public void ReenteringFromAnotherSequencePathCannotClickAnOldHit(NodeKind kind)
    {
        foreach (bool debug in new[] { true, false })
        {
            var f = new Flow();
            var count = new VariableBinding("计数", Type: PinKind.Integer, Literal: "0");
            f.Declare(count);
            var get = (VariableNodeViewModel)f.Add(NodeKind.GetVariable);
            var inc = (VariableNodeViewModel)f.Add(NodeKind.Increment);
            get.Binding = inc.Binding = count;
            var check = (NumberNodeViewModel)f.Add(NodeKind.IntegerGreater);
            Assert.IsTrue(check.TrySetDefault("b", 0));
            var seq = f.Add(NodeKind.Sequence);
            var loop = f.Add(kind);
            var find = f.Add(NodeKind.FindImage);
            var hit = f.Add(NodeKind.If);
            var click = f.Add(NodeKind.MouseClick);
            f.Wire(f.Start, seq);
            f.Wire(seq, loop, FlowSpec.Path(0));
            f.Wire(seq, loop, FlowSpec.Path(1));
            f.Wire(get, check, "value", "a");
            f.Wire(check, loop, "value", kind == NodeKind.WhileLoop ? "condition" : "end_condition");
            f.Wire(loop, inc, "exec_loop_body");
            f.Wire(inc, find);
            f.Wire(loop, hit, "exec_completed");
            f.Wire(find, hit, "result", "condition");
            f.Wire(hit, click, "exec_true");
            f.Wire(find, click, "center", "position");
            var result = f.Run(debug);
            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.Message, "布尔");
            Assert.AreEqual(1, f.Mouse.Searches);
            Assert.AreEqual(1, f.Mouse.Clicks);
            Assert.AreEqual(new Point(350, 217), f.Mouse.Moves.Single());
            StringAssert.Contains(f.Journal.Snapshot().Last(r => r.NodeId == loop.Id).Message, "循环体执行 0 次");
        }
    }

    [TestMethod]
    [DataRow(NodeKind.ForLoop, false)]
    [DataRow(NodeKind.ForLoop, true)]
    [DataRow(NodeKind.ForRange, false)]
    [DataRow(NodeKind.ForEachLoop, true)]
    [DataRow(NodeKind.WhileLoop, false)]
    public void SkippedLookupNeverReusesLastHitOrRunsTrueBranch(NodeKind kind, bool debug)
    {
        var f = new Flow();
        var loop = f.Add(kind); var route = f.Add(NodeKind.If);
        var find = f.Add(NodeKind.FindImage); var check = (IfNodeViewModel)f.Add(NodeKind.If);
        check.ConditionValue = true;
        var click = f.Add(NodeKind.MouseClick);
        f.Wire(f.Start, loop);
        f.Wire(loop, route, "exec_loop_body");
        f.TestIndex(loop, route, "condition", 0);
        f.Wire(route, find, "exec_true"); f.Wire(route, check, "exec_false");
        f.Wire(find, check); f.Wire(find, check, "result", "condition");
        f.Wire(check, click, "exec_true"); f.Wire(find, click, "center", "position");
        var result = f.Run(debug);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "布尔");
        Assert.AreEqual(1, f.Mouse.Searches);
        Assert.AreEqual(1, f.Mouse.Clicks);
        Assert.AreEqual(new Point(350,217), f.Mouse.Moves.Single());
        Assert.AreEqual(StepState.Failed, f.Journal.Snapshot().Last().State);
    }

    [TestMethod]
    [DataRow("direct")]
    [DataRow("nested")]
    [DataRow("parallel")]
    public void MissingCoordinateSkipsDirectMouseActionIncludingNestedAndForkedWrites(string mode)
    {
        var f = new Flow();
        var loop = f.Add(NodeKind.ForLoop); var route = f.Add(NodeKind.If);
        var read = f.Add(NodeKind.GetMousePosition); var move = f.Add(NodeKind.MouseMove);
        f.Wire(f.Start, loop); f.Wire(loop, route, "exec_loop_body");
        f.TestIndex(loop, route, "condition", 0); f.Wire(route, move, "exec_false");
        if (mode == "nested")
        {
            var inner = (ForLoopNodeViewModel)f.Add(NodeKind.ForLoop);
            inner.LoopCount = 1;
            f.Wire(route, inner, "exec_true"); f.Wire(inner, read, "exec_loop_body");
            f.Wire(inner, move, "exec_completed");
        }
        else if (mode == "parallel")
        {
            var fork = f.Add(NodeKind.MultiThread);
            f.Wire(route, fork, "exec_true"); f.Wire(fork, read, MultiThreadNodeViewModel.ThreadOutputPinName(1));
            f.Wire(fork, move, MultiThreadNodeViewModel.CompletedPinName);
        }
        else { f.Wire(route, read, "exec_true"); f.Wire(read, move); }
        f.Wire(read, move, "position", "position");
        var result = f.Run();
        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual(1, f.Mouse.Moves.Count);
        Assert.AreEqual(StepState.Warning, f.Journal.Snapshot().Last().State);
    }

    [TestMethod]
    [DataRow(NodeKind.If, true)]
    [DataRow(NodeKind.If, false)]
    [DataRow(NodeKind.ForLoop, true)]
    [DataRow(NodeKind.ForLoop, false)]
    [DataRow(NodeKind.WhileLoop, true)]
    [DataRow(NodeKind.WhileLoop, false)]
    [DataRow(NodeKind.ForRange, false)]
    [DataRow(NodeKind.ForEachLoop, false)]
    [DataRow(NodeKind.BooleanNot, false)]
    public void ConnectedMissingConditionDoesNotExecuteAnyBranch(NodeKind kind, bool previous)
    {
        var f = new Flow();
        var gate = f.Add(NodeKind.If); var find = f.Add(NodeKind.FindImage);
        var target = f.Add(kind);
        f.Wire(f.Start, gate); f.Wire(gate, find, "exec_true");
        var action = kind == NodeKind.BooleanNot ? f.Add(NodeKind.If) : target;
        f.Wire(gate, action, "exec_false"); f.Wire(find, action);
        if (kind == NodeKind.BooleanNot)
        {
            f.Wire(find, target, "result", "value"); f.Wire(target, action, "result", "condition");
        }
        else f.Wire(find, target, "result", kind is NodeKind.WhileLoop or NodeKind.If ? "condition" : "end_condition");
        if (action is IfNodeViewModel condition) condition.ConditionValue = previous;
        if (action is ForLoopNodeViewModel loop) loop.EndConditionValue = previous;
        if (action is WhileLoopNodeViewModel repeat) repeat.ConditionValue = previous;
        foreach (var pin in action.OutputPins.Where(p => p.IsExecution))
            f.Wire(action, f.Add(NodeKind.PrintLog), pin.Name);
        var result = f.Run();
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "布尔");
        Assert.AreEqual(0, f.Mouse.Searches);
        Assert.IsFalse(f.Journal.Snapshot().Any(s => s.Message.StartsWith("已输出")));
    }

    [TestMethod]
    [DataRow("wire")]
    [DataRow("jump")]
    [DataRow("return")]
    public void ExplicitExecutionBackEdgesDoNotReuseOldCoordinates(string mode)
    {
        var f = new Flow();
        var flag = new VariableBinding("first", Type: PinKind.Boolean, Literal: "True");
        var read = (VariableNodeViewModel)f.Add(NodeKind.GetVariable);
        read.Binding = flag;
        var write = (VariableNodeViewModel)f.Add(NodeKind.SetVariable);
        write.Binding = flag with { Literal = "False" };
        var gate = f.Add(NodeKind.If);
        var lookup = f.Add(NodeKind.GetMousePosition);
        var move = f.Add(NodeKind.MouseMove);
        var continueLoop = f.Add(NodeKind.If);

        NodeBaseViewModel Jump(bool returns)
        {
            var jump = (ToDoNodeViewModel)f.Add(NodeKind.ToDo);
            jump.TargetNodeId = gate.Id;
            jump.TargetNodeNumber = gate.NodeNumber;
            jump.TargetNodeTitle = gate.Title;
            jump.ReturnAfterTarget = returns;
            return jump;
        }

        if (mode == "return")
        {
            var first = Jump(true);
            f.Wire(f.Start, first);
            f.Wire(first, write);
            f.Wire(write, Jump(true));
        }
        else
        {
            f.Wire(f.Start, gate);
            f.Wire(continueLoop, write, "exec_true");
            f.Wire(write, mode == "wire" ? gate : Jump(false));
        }
        f.Wire(read, gate, "value", "condition");
        f.Wire(gate, lookup, "exec_true");
        f.Wire(gate, move, "exec_false");
        f.Wire(lookup, move);
        f.Wire(lookup, move, "position", "position");
        f.Wire(move, continueLoop);
        f.Wire(read, continueLoop, "value", "condition");
        var run = f.Run();
        Assert.IsTrue(run.Success, run.Message);
        Assert.HasCount(1, f.Mouse.Moves);
        Assert.AreEqual(2, f.Journal.Snapshot().Count(s => s.NodeId == move.Id));
        Assert.AreEqual(StepState.Warning, f.Journal.Snapshot().Last(s => s.NodeId == move.Id).State);
    }

    [TestMethod]
    public void CompileFlagsMissingExecutionInputAndOnlyWarnsForPossibleBypass()
    {
        var f = new Flow();
        var gate = f.Add(NodeKind.If);
        var read = f.Add(NodeKind.GetMousePosition); var consumer = f.Add(NodeKind.If);
        f.Wire(f.Start, gate);
        f.Wire(gate, consumer, "exec_false");
        f.Wire(read, consumer, "result", "condition");
        var validator = new GraphValidator();
        Assert.IsTrue(validator.Validate(f.Plan).Issues.Any(i => i.NodeId == consumer.Id &&
            i.Severity == GraphValidationSeverity.Error && i.Message.Contains("未接线")));
        f.Wire(gate, read, "exec_true"); f.Wire(read, consumer);
        Assert.IsTrue(validator.Validate(f.Plan).Issues.Any(i => i.NodeId == consumer.Id &&
            i.Severity == GraphValidationSeverity.Warning && i.Message.Contains("跳过")));
        var good = new Flow();
        var producer = good.Add(NodeKind.GetMousePosition); var check = good.Add(NodeKind.If);
        good.Wire(good.Start, producer); good.Wire(producer, check);
        good.Wire(producer, check, "result", "condition");
        Assert.IsFalse(validator.Validate(good.Plan).Issues.Any(i => i.NodeId == check.Id));
    }

    [TestMethod]
    public void LoopPreservesInputsProducedBeforeEntry()
    {
        var f = new Flow();
        var find = f.Add(NodeKind.FindImage); var loop = f.Add(NodeKind.ForRange);
        var click = f.Add(NodeKind.MouseClick);
        f.Wire(f.Start, find); f.Wire(find, loop); f.Wire(loop, click, "exec_loop_body");
        f.Wire(find, click, "center", "position");
        Assert.IsTrue(f.Run().Success);
        Assert.AreEqual(1, f.Mouse.Searches);
        Assert.AreEqual(2, f.Mouse.Clicks);
    }

    [TestMethod]
    [DataRow(NodeKind.SelectInteger)]
    [DataRow(NodeKind.SelectFloat)]
    public void WiredSelectNeverEvaluatesTheDefaultBranchWhenConditionIsMissing(NodeKind kind)
    {
        var f = new Flow();
        var route = f.Add(NodeKind.If); var find = f.Add(NodeKind.FindImage);
        var select = f.Add(kind); var log = f.Add(NodeKind.PrintLog);
        f.Wire(f.Start, route); f.Wire(route, find, "exec_true"); f.Wire(route, log, "exec_false");
        f.Wire(find, log); f.Wire(find, select, "result", "condition"); f.Wire(select, log, "value", "message");
        Assert.IsFalse(f.Run().Success);
        Assert.IsFalse(f.Journal.Snapshot().Any(s => s.Message.StartsWith("已输出")));
    }

    [TestMethod]
    public void ActualMissIsFalseNotMissing()
    {
        var f = new Flow();
        var loop = f.Add(NodeKind.ForLoop); var find = f.Add(NodeKind.FindImage);
        var test = f.Add(NodeKind.If); var click = f.Add(NodeKind.MouseClick);
        f.Wire(f.Start, loop); f.Wire(loop, find, "exec_loop_body"); f.Wire(find, test);
        f.Wire(find, test, "result", "condition"); f.Wire(test, click, "exec_true");
        f.Wire(find, click, "center", "position");
        Assert.IsTrue(f.Run().Success);
        Assert.AreEqual(2, f.Mouse.Searches);
        Assert.AreEqual(1, f.Mouse.Clicks);
        Assert.AreEqual("exec_false", f.Journal.Snapshot().Last().NextPin);
    }

    [TestMethod]
    [DataRow(NodeKind.ForLoop)]
    [DataRow(NodeKind.ForRange)]
    [DataRow(NodeKind.WhileLoop)]
    [DataRow(NodeKind.ForEachLoop)]
    public void ConditionSeesCurrentIndexAndOuterInputsAndLastExecutedResultSurvive(NodeKind kind)
    {
        var f = new Flow();
        var before = f.Add(NodeKind.GetMousePosition); var loop = f.Add(kind);
        var move = f.Add(NodeKind.MouseMove); var after = f.Add(NodeKind.MouseMove);
        f.Wire(f.Start, before); f.Wire(before, loop); f.Wire(loop, move, "exec_loop_body");
        f.Wire(before, move, "position", "position");
        f.TestIndex(loop, loop, kind == NodeKind.WhileLoop ? "condition" : "end_condition", 1);
        f.Wire(loop, after, "exec_completed"); f.Wire(move, after, "position", "position");
        var run = f.Run();
        Assert.IsTrue(run.Success, run.Message);
        Assert.AreEqual(2, f.Mouse.Moves.Count);
    }
}
