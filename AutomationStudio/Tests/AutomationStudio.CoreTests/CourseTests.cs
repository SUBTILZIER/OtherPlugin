using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class CourseTests
{
    [STATestMethod]
    public void TrainingAssetsAreIndependentDisarmedAndAnnotated()
    {
        CollectionAssert.AreEqual(Enumerable.Range(1, 32).ToArray(), Course.Units.Select(l => l.Unit).ToArray());
        CollectionAssert.AreEqual(new[] { 8,10,10,4 }, Course.Units.GroupBy(l => l.Stage).Select(g => g.Count()).ToArray());
        foreach (var l in Course.Units)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(l.Challenge) || string.IsNullOrWhiteSpace(l.Topics));
            Assert.AreEqual(l.HasLiveCopy, l.LiveNotice.Length > 0);
            var diagram = DemoLibrary.Preview(l);
            var practice = DemoLibrary.Practice(l);
            var clone = DemoLibrary.Fresh(l);
            Assert.AreNotEqual(practice.Id, clone.Id);
            Assert.AreEqual(l.Key, practice.PracticeKey);
            Assert.IsFalse(clone.IsPractice || clone.IsScriptEnabled || practice.IsScriptEnabled);
            Assert.IsFalse(clone.RunSettings.StartHotkey.IsConfigured || practice.RunSettings.StartHotkey.IsConfigured);
            CollectionAssert.AreEqual(diagram.Nodes.Select(n => n.Id).ToArray(),
                practice.EventGraphs.Single().Graph.Nodes.Select(n => n.Id).ToArray(), l.Title);
            foreach (var item in practice.EventGraphs.Concat(practice.Functions))
            {
                CheckLayout(item.Graph, l);
                CheckSimulation(item.Graph);
            }
            if (l.HasLiveCopy)
            {
                var real = CourseExamples.Build(l.Number, live:true);
                foreach (var item in real.EventGraphs.Concat(real.Functions)) CheckLayout(item.Graph, l);
                CheckSimulation(DemoLibrary.Fresh(l).EventGraphs.Single().Graph);
            }
            else Assert.Throws<ArgumentException>(() => CourseExamples.Build(l.Number, live:true));
        }
    }

    private static void CheckSimulation(GraphFileModel g)
    {
        foreach (var node in g.Nodes)
        {
            var kind = NodeDescriptorCatalog.FromTypeKey(node.NodeTypeKey);
            Assert.IsFalse(kind is NodeKind.MouseMove or NodeKind.MouseClick or NodeKind.Keyboard or NodeKind.ScrollWheel
                or NodeKind.KeyChord or NodeKind.StartProgram or NodeKind.SelectWindow or NodeKind.CloseWindow or NodeKind.GetMousePosition
                or NodeKind.GetForegroundWindow or NodeKind.ShowMessage or NodeKind.SaveScreenshot or NodeKind.WaitWindow
                or NodeKind.WindowExists or NodeKind.WaitImage or NodeKind.WaitImageDisappear, node.NodeTypeKey);
            if (kind == NodeKind.FindImage)
            {
                Assert.IsFalse(string.IsNullOrEmpty(node.ImagePath) || string.IsNullOrEmpty(node.SourceImagePath));
                Assert.AreEqual("ManualImage", node.ImageSearchSourceMode?.ToString());
            }
        }
    }

    private static void CheckLayout(GraphFileModel graph, Lesson l)
    {
        var editor = new GraphEditorService();
        editor.LoadFromModel(graph);
        Assert.IsTrue(editor.Frames.Count >= 2, l.Title);
        foreach (var frame in editor.Frames)
        {
            Assert.IsTrue(frame.Valid && frame.Text.Length > 5 && editor.Nodes.Any(frame.Includes), l.Title);
            Assert.IsFalse(editor.Frames.Any(f => f != frame && f.Bounds.IntersectsWith(frame.Bounds)), l.Title);
        }
        foreach (var n in editor.Nodes)
        {
            var r = new Rect(n.X, n.Y, n.Width, n.Height);
            var frame = editor.Frames.Single(f => f.Includes(n));
            Assert.IsTrue(frame.Y + GraphCommentFrame.Header <= n.Y, l.Title);
            Assert.IsFalse(editor.Nodes.Any(b => b != n && r.IntersectsWith(new Rect(b.X,b.Y,b.Width,b.Height))),
                $"{l.Title}: {n.Title}");
        }
    }

    private static string Run(int unit, Action<GraphFileModel>? edit = null)
    {
        var asset = DemoLibrary.Practice(Course.Units[unit-1]);
        var graph = asset.EventGraphs.Single().Graph;
        edit?.Invoke(graph);
        CheckSimulation(graph);
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([asset]),asset.Id);
        Assert.IsTrue(prepared.Success, string.Join("; ", prepared.Issues.Select(i => i.Message)));
        Assert.IsFalse(prepared.Reachability.RequiresPython);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var capture = Logger.BeginCapture();
        var result = new GraphRuntimeExecutor().Execute(prepared.MainPlan!, ApplicationPaths.ReleaseTestRoot!,
            prepared.AssetLibrary!,stop.Token,new(new()));
        Assert.IsTrue(result.Success,result.Message);
        return string.Join('|', capture.Entries.Select(e => e.Message));
    }

    [STATestMethod]
    [DataRow(1,"你好，节点喵|练习开始")]
    [DataRow(2,"3|2|1|时间到")]
    [DataRow(3,"及格")]
    [DataRow(4,"合格")]
    [DataRow(5,"和 15 · 差 9 · 积 36 · 商 4")]
    [DataRow(6,"工单-001|工单-002|工单-003")]
    [DataRow(7,"1|2|3|合计 3")]
    [DataRow(8,"开|关|开|关")]
    [DataRow(9,"-3 是奇数|0 是偶数|4 是偶数")]
    [DataRow(10,"12")]
    [DataRow(11,"5050")]
    [DataRow(12,"-2")]
    [DataRow(13,"不及格 2 人")]
    [DataRow(14,"第 6 项连续命中三次")]
    [DataRow(15,"命中索引 1|共检查 2 项")]
    [DataRow(16,"12|0|7|处理完成")]
    [DataRow(18,"红|绿|黄|红|绿|黄")]
    [DataRow(19,"模拟按键 E|模拟按键 E|模拟按键 E")]
    [DataRow(20,"模拟点击 (320, 240)|模拟点击 (320, 240)")]
    [DataRow(21,"模拟点击 (120, 80)|模拟点击 (240, 80)|模拟点击 (240, 160)")]
    [DataRow(22,"模拟启动记事本|窗口已就绪")]
    [DataRow(23,"跳过：窗口不存在")]
    [DataRow(25,"加载中|加载中|第 3 次：加载完成")]
    [DataRow(26,"重试|重试|第 3 次命中")]
    [DataRow(29,"读取|跳过未知|汇总|完成 2 项")]
    [DataRow(31,"暂停后续任务")]
    [DataRow(32,"巡检 3 项，超限 1 项")]
    public void DefaultLessonTranscript(int unit, string expected) => Assert.AreEqual(expected, Run(unit));

    [STATestMethod]
    public void DistinctWinnersAndScreenNames()
    {
        for (int i = 0; i < 12; i++)
        {
            var winners = Run(17).Split('|');
            Assert.HasCount(3,winners);
            Assert.HasCount(3,winners.Distinct().ToArray());
        }
        StringAssert.Matches(Run(28), new(@"^巡检_\d{8}_\d{6}_00.png\|巡检_\d{8}_\d{6}_01.png$"));
    }

    [STATestMethod]
    [DataRow(12,"[]","没有数据")]
    [DataRow(14,"[1,1,1,0]","第 3 项连续命中三次")]
    [DataRow(15,"[1,2,3]","共检查 3 项")]
    [DataRow(25,"[1,1]","加载中|等待超时")]
    [DataRow(26,"[1,0,0]","第 1 次命中")]
    [DataRow(26,"[0,0,0,0]","重试|重试|重试|未命中")]
    [DataRow(29,"[\"汇总\",\"读取\",\"读取\"]","汇总|读取|读取|完成 3 项")]
    public void EditableSamples(int unit, string input, string expected)
    {
        Assert.AreEqual(expected, Run(unit, graph =>
            graph.Nodes.Single(n => n.NodeTypeKey == (unit is 25 or 26 ? "array_literal" : "for_each_loop"))
                .ValueInputs!["items"] = input));
    }

    [STATestMethod]
    public void OperatorsAndCounterexamples()
    {
        Assert.AreEqual("不及格", Run(3, g => g.Nodes.Single(n => n.NodeTypeKey=="integer_constant").NumericInputs!["literal"]=59));
        Assert.AreEqual("优秀", Run(4, g => g.Nodes.Single(n => n.NodeTypeKey=="integer_constant").NumericInputs!["literal"]=90));
        Assert.AreEqual("继续任务", Run(31, g => g.Nodes.Single(n => n.NumericInputs?.ContainsKey("a")==true).NumericInputs!["a"]=500));
        Assert.AreEqual("巡检 3 项，超限 2 项", Run(32, g =>
        {
            var variables = g.Variables!;
            var v = variables.Single(x => x.Name=="阈值");
            variables[variables.IndexOf(v)] = v with { Literal="400" };
        }));
        Assert.IsTrue(Lessons.All.Count(l => l.Matches("500 延迟")) >= 2);
        Assert.IsTrue(Course.Units[13].Matches("逻辑训练 连续 失败"));
        Assert.IsTrue(Course.Units[8].Matches("取余 偶数"));
    }
}
