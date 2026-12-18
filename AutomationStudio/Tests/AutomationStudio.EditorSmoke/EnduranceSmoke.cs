using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Documents;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    // Opt-in real-time soak. The editor uses its own disposable data directory.
    // Only a log lesson and a cancellable wait are executed. No device input or global bindings.
    private static void CheckEndurance(MainWindow w, int minutes, int cadenceSeconds, bool checkLogs)
    {
        Require(minutes is >= 1 and <= 720 && cadenceSeconds is >= 6 and <= 300, "Use --endurance <1..720 minutes> [6..300 seconds]");
        using var process = Process.GetCurrentProcess();
        process.PriorityClass = ProcessPriorityClass.BelowNormal;
        var elapsed = Stopwatch.StartNew();
        var limit = TimeSpan.FromMinutes(minutes);
        var cadence = TimeSpan.FromSeconds(cadenceSeconds);
        var repo = new GraphLibraryService();
        var store = new WorkspaceRecoveryStore(repo.LibraryPath);
        var lesson = Lessons.All.Single(l => l.Number == 7);
        w.OpenLesson(lesson, true);
        Idle(w);
        var session = w.EditorSessions.Single(s => s.IsActive);
        var script = session.ContentAsset;
        Require(!script.IsScriptEnabled && !script.RunSettings.StartHotkey.IsConfigured, "Expected a disarmed copy.");
        var form = SettingsFor(w, session);
        var input = Visuals<TextBox>(form).Single(t => AutomationProperties.GetName(t) == "循环次数");
        Click(w.SaveButton);
        Idle(w);
        Require(File.Exists(repo.LibraryPath), "No saved library.");
        var journal = new ExecutionJournal();
        var executor = new GraphRuntimeExecutor { Journal = journal };
        var waitPlan = new GraphExecutionPlan([GraphRuntimeNode.ForStart("s", "开始"),
            GraphRuntimeNode.ForDelay("wait", "可取消等待", int.MaxValue)],
            [new GraphRuntimeConnection("s","exec_out", PinKind.Execution, "wait","exec_in",PinKind.Execution)]);
        using var cancel = new CancellationTokenSource();
        var wait = Task.Run(() => executor.Execute(waitPlan, Environment.CurrentDirectory, cancel.Token));
        int rounds = 0, invalid = 0;
        string LogText() => new TextRange(w.LogRichTextBox.Document.ContentStart, w.LogRichTextBox.Document.ContentEnd).Text;
        void CheckOutput(int index)
        {
            // Hold a real visible view for two cycles, then hide it again. A burst
            // exceeding the visible page must never force a hidden document rebuild.
            bool show = index % 4 is 1 or 2;
            // A pinned tab intentionally does not collapse when clicked again.
            if (w.LogPanel.IsVisible != show) Click(show ? w.SplitTab : w.CloseLogButton);
            Idle(w);
            Require(w.LogPanel.IsVisible == show, "Log visibility did not toggle.");
            string before = LogText();
            for (int i = 0; i < 135; i++) Logger.Print($"日志校验 {index:D4} / {i:D3}\n第二行，中文与数字 123");
            string end = $"END-OF-ROUND-{index:D5}";
            Logger.Warn(end);
            Until(w, () => Logger.Entries.LastOrDefault()?.Message == end, "Buffered output did not drain.");
            if (show)
            {
                Until(w, () => LogText().Contains(end), "The visible tail did not catch up.");
                Require(w.LogRichTextBox.Document.Blocks.Count == LogPanelController.PageSize, "Visible log exceeded one page.");
            }
            else Require(LogText() == before, "Hidden log formatted incoming entries.");
            Require(Logger.Entries.Count <= Logger.MaxUiEntries, "Log history exceeded the bound.");
        }
        Console.WriteLine($"START {DateTimeOffset.Now:o} duration={minutes}m cadence={cadenceSeconds}s pid={process.Id}");
        try
        {
            Until(w, () => journal.Snapshot().Any(r => r.NodeId == "wait" && r.State == StepState.Running), "Long delay did not start.");
            while (elapsed.Elapsed + TimeSpan.FromSeconds(5) < limit)
            {
                var next = elapsed.Elapsed + cadence;
                int n = ++rounds;
                var mode = (n % 2 == 0) ? AppThemeMode.Light : AppThemeMode.Dark;
                AppThemeService.Apply(new AppSettings { ThemeMode = mode });
                var previous = script.RunSettings.LoopCount;
                int intended = previous % 3 + 1;
                bool invalidFirst = n % 4 == 0;
                var requested = invalidFirst ? "0" : intended.ToString();
                store.SetBaseline();
                input.Text = requested;
                Idle(w);
                Require(script.HasUnsavedChanges && w.RunEditBadge.IsVisible, $"Draft not visible in round {n}");
                PumpFor(TimeSpan.FromSeconds(2));
                Until(w, () => store.HasDraft && store.Read()?.PendingRunEdits?.GetValueOrDefault(script.Id)?.Count == requested,
                    "Debounced write lost its pending text");
                Require(store.MatchesBase(store.Read()!), "Draft no longer matches its baseline.");
                if (invalidFirst)
                {
                    Click(w.SaveButton);
                    Idle(w);
                    Require(input.Text == "0" && script.RunEditError != null &&
                        repo.LoadContentLibrary().Single().RunSettings.LoopCount == previous, "Rejected save changed the published version.");
                    input.Text = intended.ToString();
                    invalid++;
                }

                Click(w.SaveButton);
                Idle(w);
                var saved = repo.LoadContentLibrary().Single();
                Require(!saved.IsScriptEnabled && saved.RunSettings.LoopCount == intended &&
                    !script.HasUnsavedChanges && !store.HasDraft && store.History().Count() <= 12,
                    "Publish failed, leaked a draft, or exceeded history retention.");
                w.Journal.Clear();
                w.RunConfiguredItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Until(w, () => !w.IsExecuting, "Log-only run stalled.");
                Require(w.Journal.Snapshot().Select(s => s.RunId).Distinct().Count() == intended &&
                    w.Journal.Snapshot().All(s => s.State == StepState.Completed), "Unexpected execution count or state.");
                if (checkLogs) CheckOutput(n);
                else if (n % 2 == 0) Click(w.ViewModeButton);
                Idle(w);
                Require(!wait.IsCompleted, "Long wait finished early.");
                if (n <= 3 || n % 5 == 0 || cadenceSeconds >= 45)
                {
                    long managed = GC.GetTotalMemory(forceFullCollection: n % 10 == 0 || n <= 3);
                    process.Refresh();
                    Console.WriteLine($"CHECK {DateTimeOffset.Now:o} rounds={n} corrected={invalid} history={store.History().Count()} " +
                        $"managedMiB={managed / 1048576} privateMiB={process.PrivateMemorySize64 / 1048576} handles={process.HandleCount} cpuSec={process.TotalProcessorTime.TotalSeconds:F1}");
                }
                PumpFor((next < limit ? next : limit) - elapsed.Elapsed);
            }
            PumpFor(limit - elapsed.Elapsed);
            Require(rounds > 0 && !wait.IsCompleted && !store.HasDraft, "Unexpected late write or early completion.");
        }
        finally
        {
            var stop = Stopwatch.StartNew();
            cancel.Cancel();
            Until(w, () => wait.IsCompleted, "Delay cancellation timed out.");
            if (wait.IsFaulted && wait.Exception!.GetBaseException() is not OperationCanceledException) throw wait.Exception;
            Require(journal.Snapshot().Last().State == StepState.Cancelled, "Delay did not record cancellation.");
            Console.WriteLine($"STOP {DateTimeOffset.Now:o} after={elapsed.Elapsed} cancelledMs={stop.ElapsedMilliseconds}");
        }
        if (checkLogs)
        {
            Require(Logger.FinishFileWrites(TimeSpan.FromSeconds(5)), "Log queue did not drain.");
            var files = Directory.GetFiles(Logger.GetLogDirectory(), "Log_*.txt");
            var markers = files.SelectMany(File.ReadLines).Where(s => s.Contains("END-OF-ROUND-")).ToArray();
            Require(markers.Length == rounds && Enumerable.Range(1,rounds).All(i =>
                markers.Any(m => m.EndsWith($"END-OF-ROUND-{i:D5}", StringComparison.Ordinal))), "Missing hourly log marker.");
            Console.WriteLine($"PASS log rollover: {markers.Length} markers / {files.Length} files; {string.Join(", ",files.Select(Path.GetFileName))}");
        }
        Console.WriteLine($"PASS endurance rounds={rounds}, rejected-invalid={invalid}, version checks, draft expiry, long wait cancelled");
    }

    private static void PumpFor(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }
}
