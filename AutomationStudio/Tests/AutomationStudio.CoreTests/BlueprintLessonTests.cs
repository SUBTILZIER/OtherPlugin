using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class BlueprintLessonTests
{
    [STATestMethod]
    [DataRow(42, "3|5|3|5|满足条件，退出")]
    [DataRow(26, "794|结束循环")]
    [DataRow(27, "编号不同")]
    [DataRow(28, "整数 497 · 浮点 497.0 · 两位 497.00")]
    [DataRow(29, "-1")]
    [DataRow(30, "首次|第二次|其他")]
    [DataRow(31, "初始化|前两次|A|前两次|B|A")]
    [DataRow(32, "去重排序 [2,5,8] · 平均 5.0")]
    [DataRow(33, "随机流")]
    [DataRow(34, "颜色接近")]
    [DataRow(35, "中心 (130, 100) · 距离 50.0")]
    [DataRow(36, "已超时")]
    [DataRow(37, "1|2|3")]
    [DataRow(38, "缓动 12.5 · 最短角度差 20.0")]
    [DataRow(39, "出口 0|出口 1|出口 2|出口 0")]
    [DataRow(40, "按采用值过滤")]
    [DataRow(41, "间隔 0.5 秒 · 结束 2026-12-19 00:00:00")]
    public void ExecuteShippedExerciseAsAnIndependentPractice(int number, string output)
    {
        var lesson = Lessons.All.Single(l => l.Number == number);
        var asset = DemoLibrary.Practice(lesson);
        Assert.IsTrue(asset.IsPractice);
        Assert.IsFalse(asset.IsScriptEnabled);
        var graph = asset.EventGraphs.Single().Graph;
        var editor = new GraphEditorService();
        editor.LoadFromModel(graph);
        Assert.AreEqual(graph.Nodes.Count, editor.Nodes.Count);
        Assert.AreEqual(graph.Connections.Count, editor.Connections.Count);
        foreach (var a in editor.Nodes)
            foreach (var b in editor.Nodes)
                if (a != b)
                    Assert.IsFalse(a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height,
                        $"{lesson.Title}：{a.Title} 与 {b.Title} 重叠");
        var prepared = new GraphExecutionPreflightService().Prepare(GraphWorkspaceReadModel.Create([asset]), asset.Id);
        Assert.IsTrue(prepared.Success, lesson.Title);
        Assert.IsFalse(prepared.Reachability.RequiresPython);
        var journal = new ExecutionJournal();
        using var capture = Logger.BeginCapture();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var result = new GraphRuntimeExecutor { Journal = journal }.Execute(prepared.MainPlan!, ".", prepared.AssetLibrary!, stop.Token, new(new()));
        Assert.IsTrue(result.Success, result.Message);
        var messages = capture.Entries.Select(x => x.Message).ToArray();
        if (number == 40)
        {
            var steps = journal.Snapshot();
            var delay = graph.Nodes.Single(n => n.NodeTypeKey == "delay");
            int[] samples = steps.Where(s => s.NodeId == delay.Id).Select(s => int.Parse(s.Values!.Outputs["duration_ms"], CultureInfo.InvariantCulture)).ToArray();
            Assert.HasCount(5, samples);
            Assert.IsTrue(samples.All(n => n >= 200 && n <= 800));
            CollectionAssert.AreEqual(samples.Where(n => n > 500).Select(n => n.ToString(CultureInfo.InvariantCulture) + ".0").ToArray(), messages);
        }
        else if (number != 33) Assert.AreEqual(output, string.Join("|", messages));
        else
        {
            Assert.HasCount(5, messages);
            foreach (var message in messages)
            {
                int n = int.Parse(message.Split(' ')[1], CultureInfo.InvariantCulture);
                Assert.IsTrue(n is >= 1 and <= 10);
                Assert.AreEqual($"抽到 {n} · 在区间内 {n is >= 3 and < 7}", message);
            }
        }
    }
}
