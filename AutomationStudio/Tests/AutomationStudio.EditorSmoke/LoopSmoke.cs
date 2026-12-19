using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckLoopSampling(MainWindow w)
    {
        w.Width = 1840;
        w.Height = 1060;
        w.OpenLesson(Lessons.All.Single(l => l.Number == 42), false);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        var ctx = session.SurfaceContext!;
        var graph = session.EditorService;
        var loop = session.Nodes.Single(n => n.NodeKind == NodeKind.ForLoop);
        var random = session.Nodes.Single(n => n.NodeKind == NodeKind.StreamInteger);
        var compare = (NumberNodeViewModel)session.Nodes.Single(n => n.NodeKind == NodeKind.IntegerGreater);
        var branch = session.Nodes.Single(n => n.NodeKind == NodeKind.If);
        var valueLog = session.Nodes.Single(n => n.NodeKind == NodeKind.PrintLog && n.FindPin("message")!.HasConnection);

        void Run(int threshold, int bodies, int last, string[] expected)
        {
            ctx.SelectNode(compare);
            Idle(w);
            if (compare.Default("b") != threshold)
                Require(ctx.InspectorController.ApplyExternal(compare, () => compare.TrySetDefault("b", threshold)),
                    "Threshold edit failed");
            w.Journal.Clear();
            AutomationStudioWpf.Logging.Logger.ClearUiEntries();
            Idle(w);
            session.Surface!.GraphViewport.Focus();
            Idle(w);
            RouteKey(w, Key.F5);
            Until(w, () => !w.IsExecuting && w.Journal.Snapshot().Length > 0, "Loop did not stop");
            var rows = w.Journal.Snapshot();
            var output = rows.Where(s => s.Message.StartsWith("已输出：")).Select(s => s.Message[4..]).ToArray();
            Require(output.SequenceEqual(expected), "Unexpected output: " + string.Join(",", output));
            Until(w, () => AutomationStudioWpf.Logging.Logger.Entries.Select(s => s.Message).SequenceEqual(expected),
                "The visible log and loop trace have different results");
            Until(w, () => Visuals<RichTextBox>(w).Any(log => log.IsVisible &&
                new System.Windows.Documents.TextRange(log.Document.ContentStart, log.Document.ContentEnd).Text.Contains(expected[^1])),
                "Missing completion in the visible log");
            var info = rows.Single(s => s.NodeId == loop.Id);
            bool hit = last > threshold;
            Require(info.LoopExit == (hit ? LoopExitReason.Condition : LoopExitReason.Exhausted) &&
                info.Message.Contains($"循环体执行 {bodies} 次") &&
                info.Values!.Outputs[IterationCatalog.ConditionExit] == hit.ToString(), "Wrong termination reason");
            var passes = rows.Where(s => s.NodeId == valueLog.Id).Select(s => s.Iteration).ToArray();
            Require(passes.SequenceEqual(Enumerable.Range(1, bodies).Select(i => (int?)i)), "Missing or extra loop iterations");
            Until(w, () => compare.ExecutionLabel == $"{last} > {threshold} → {hit}" &&
                random.ExecutionLabel == "= " + last && loop.ExecutionLabel == (hit ? "条件退出" : "完成"),
                "Canvas shows an older sample instead of the last guard");
            Console.WriteLine($"PASS >{threshold}: {info.Message}, {compare.ExecutionLabel}, log: {string.Join(", ", output)}");
        }

        if (!w.DiagnosticsList.IsVisible) Click(w.BrowserTraceTab);
        Idle(w);
        ctx.FitGraphToView();
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Run(5, 4, 7, ["3", "5", "3", "5", "满足条件，退出"]);
            Until(w, () => w.DiagnosticsList.IsVisible && w.DiagnosticsList.Items.Count == 8, "Trace list didn't update");
            w.DiagnosticsList.SelectedIndex = 1;
            Idle(w);
            Capture(w, "LoopExit" + theme);
            Run(3, 1, 5, ["3", "满足条件，退出"]);
            Run(0, 0, 3, ["满足条件，退出"]);
            Run(10, 5, 7, ["3", "5", "3", "5", "7", "达到次数上限"]);
        }

        // Reproduce the user's topology, where the branch is in the body
        // rather than after completion, and check that it can't see a new draw.
        var done = session.Nodes.OfType<PrintLogNodeViewModel>().Single(n => n.Message == "满足条件，退出");
        ctx.CommandService.Execute("循环接线回归", () =>
        {
            graph.ClearConnectionsForPin(loop.FindPin("exec_completed")!);
            graph.ClearConnectionsForPin(loop.FindPin("exec_loop_body")!);
            graph.ClearConnectionsForPin(branch.FindPin("condition")!);
            graph.ClearConnectionsForPin(branch.FindPin("exec_true")!);
            graph.ClearConnectionsForPin(branch.FindPin("exec_false")!);
            graph.CreateConnection(loop.FindPin("exec_loop_body")!, branch.FindPin("exec_in")!);
            graph.CreateConnection(compare.FindPin("value")!, branch.FindPin("condition")!);
            graph.CreateConnection(branch.FindPin("exec_false")!, valueLog.FindPin("exec_in")!);
            graph.CreateConnection(loop.FindPin("exec_completed")!, done.FindPin("exec_in")!);
            graph.UpdatePinConnectionStates();
        });
        Run(5, 4, 7, ["3", "5", "3", "5", "满足条件，退出"]);
        var trace = w.Journal.Snapshot();
        Require(trace.Length == 11 && trace.Where(s => s.NodeId == branch.Id).All(s => s.NextPin == "exec_false"),
            "A branch ran despite a true exit test");
        Require(branch.ExecutionLabel == "False" && compare.ExecutionLabel.Contains("True"),
            "Last executed branch is not the last exit test");
        Run(3, 1, 5, ["3", "满足条件，退出"]);
        var secondCheck = w.Journal.Snapshot();
        Require(secondCheck.Length == 5 && secondCheck.Count(s => s.NodeId == branch.Id) == 1 &&
            secondCheck.Count(s => s.NodeId == valueLog.Id) == 1, "Second guard still entered the loop body");
        Require(w.ContentBrowserItems.Count == 0, "An isolated practice became a personal asset");
    }
}
