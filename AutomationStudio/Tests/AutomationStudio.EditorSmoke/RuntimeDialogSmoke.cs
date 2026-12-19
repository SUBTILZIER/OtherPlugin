using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AutomationStudioWpf;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    // Real off-screen WPF modals, real manager/dispatcher, simulated devices
    // and logical hotkey events only. No global hooks or physical input.
    private static void CheckRuntimeDialogs(MainWindow host)
    {
        const string title = "NodeMeow-DialogSmoke";
        var loaded = new List<Window>();
        CancellationTokenSource? cancelOnLoad = null;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, e) =>
            {
                if (sender is not Window w || w != e.OriginalSource || w.Title != title) return;
                w.Opacity = 0;
                w.Left = w.Top = -24000;
                loaded.Add(w);
                cancelOnLoad?.Cancel();
            }));

        var ui = new WpfRuntimeUiAdapter(host);
        var other = new WpfRuntimeUiAdapter(host);
        var frame = new DispatcherFrame();
        Exception? failure = null;
        static async Task Until(Func<bool> ready, string message)
        {
            for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(20);
            Require(ready(), message);
        }
        static async Task Cancelled(Task work)
        {
            try { await work.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("Expected cancellation, not acknowledgement");
        }
        static void Confirm(Window w) => Click(Visuals<Button>(w).Single(b => b.IsDefault));
        Task Prompt(WpfRuntimeUiAdapter adapter, CancellationTokenSource stop) =>
            Task.Run(() => adapter.ShowMessage("confirm", title, stop.Token));

        host.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                // Cancellation while the worker is still awaiting dispatch
                // must not need a round trip to this deliberately busy UI.
                using (var stop = new CancellationTokenSource(5000))
                using (var posted = new ManualResetEventSlim())
                {
                    void Posted(object? _, DispatcherHookEventArgs e)
                    {
                        if (e.Operation.Priority == DispatcherPriority.Normal && !host.Dispatcher.CheckAccess()) posted.Set();
                    }
                    host.Dispatcher.Hooks.OperationPosted += Posted;
                    try
                    {
                        var pending = Prompt(ui, stop);
                        Require(posted.Wait(2000), "No pending dispatcher work");
                        stop.Cancel();
                        Require(SpinWait.SpinUntil(() => pending.IsCompleted, 2000), "Cancellation waited on UI");
                        await Cancelled(pending);
                    }
                    finally { host.Dispatcher.Hooks.OperationPosted -= Posted; }
                }
                Idle(host);
                Require(loaded.Count == 0, "Pre-cancelled dialog appeared late");

                using (var stop = new CancellationTokenSource(5000))
                {
                    cancelOnLoad = stop;
                    await Cancelled(Prompt(ui, stop));
                    cancelOnLoad = null;
                    await Until(() => loaded.Count == 1 && !loaded[0].IsVisible, "Cancelled loaded window remained open");
                }
                Console.WriteLine("PASS cancel before dispatch and during modal load");

                foreach (bool cancelFirst in new[] { false, true })
                {
                    AppThemeService.Apply(new AppSettings { ThemeMode = cancelFirst ? AppThemeMode.Dark : AppThemeMode.Light });
                    using var first = new CancellationTokenSource(7000);
                    using var second = new CancellationTokenSource(7000);
                    int before = loaded.Count;
                    var a = Prompt(ui, first);
                    await Until(() => loaded.Count == before + 1, "First prompt missing");
                    var active = loaded[before];
                    Require(active.IsVisible && System.Windows.Interop.ComponentDispatcher.IsThreadModal,
                        "WPF did not enter modal state");
                    var b = Prompt(other, second);
                    await Task.Delay(75);
                    Require(loaded.Count == before + 1, "Runtime prompts nested instead of queueing");
                    if (cancelFirst)
                    {
                        first.Cancel();
                        await Cancelled(a);
                        await Until(() => loaded.Count == before + 2, "Queue did not advance");
                        var next = loaded[before + 1];
                        Require(!active.IsVisible && next.IsVisible && next.Owner != active,
                            "A different script lost ownership of its dialog");
                        Confirm(next);
                        await b.WaitAsync(TimeSpan.FromSeconds(3));
                    }
                    else
                    {
                        second.Cancel();
                        await Cancelled(b);
                        Require(active.IsVisible && !a.IsCompleted, "Queued cancellation closed another script");
                        Confirm(active);
                        await a.WaitAsync(TimeSpan.FromSeconds(3));
                        Idle(host);
                        Require(loaded.Count == before + 1, "A cancelled queued prompt reappeared");
                    }
                }
                Console.WriteLine("PASS same-title modal isolation, queue cancellation and acknowledgement, light/dark");

                foreach (string mode in new[] { "F9", "toolbar", "duration", "stop", "escape", "close", "dismiss", "confirm" })
                {
                    AppThemeService.Apply(new AppSettings
                    {
                        ThemeMode = mode is "close" or "toolbar" or "stop" ? AppThemeMode.Dark : AppThemeMode.Light
                    });
                    var device = new DialogDevice();
                    var run = new GraphRuntimeExecutor(
                        new RuntimeAdapters(null!, device, null!, null!, null!, null!, ui), NodeRegistry.CreateDefault());
                    static GraphRuntimeConnection Wire(string from, string to) =>
                        new(from, "exec_out", PinKind.Execution, to, "exec_in", PinKind.Execution);
                    var plan = new GraphExecutionPlan([
                        GraphRuntimeNode.ForStart("begin", "开始"),
                        GraphRuntimeNode.ForKeyboard("down", "按住", PressReleaseMode.Press, "Ctrl", 1, 1),
                        GraphRuntimeNode.ForCommon("message", "提示", NodeKind.ShowMessage, mode, title, "", 0, 0, 0, 0, false),
                        GraphRuntimeNode.ForKeyboard("later", "后续", PressReleaseMode.Click, "M", 1, 1)
                    ], [Wire("begin", "down"), Wire("down", "message"), Wire("message", "later")]);
                    var asset = new ContentAssetViewModel { Name = "Dialog", IsScriptEnabled = true };
                    asset.RunSettings.StartHotkey.Key = "F8";
                    if (mode != "duration") asset.RunSettings.StopHotkey.Key = "F9";
                    else
                    {
                        asset.RunSettings.LoopMode = ScriptLoopMode.Duration;
                        asset.RunSettings.DurationSeconds = 1;
                    }
                    using var manager = new ScriptRunManager(
                        (_, _) => Task.FromResult<GraphWorkspaceReadModel?>(GraphWorkspaceReadModel.Create([asset])),
                        (_, _, ct) => Task.Run(() => run.Execute(plan, ".", ct), ct), _ => { });
                    var work = Task.CompletedTask;
                    var sequence = new HotkeySequence(t =>
                    {
                        if (t.Action == ScriptHotkeyAction.Start) work = manager.StartFromHotkeyAsync(t.Asset);
                        else Require(manager.StopFromHotkey(t.Asset), "Stop gesture was ignored");
                    });
                    sequence.Replace(ScriptHotkeyPlan.Build([asset]).Bindings, manager.IsHotkeyRunActive);
                    int before = loaded.Count;
                    sequence.Press(new(ScriptHotkeyInputKind.Keyboard, "F8"), 0);
                    await Until(() => loaded.Count == before + 1, "Runtime did not open prompt: " + mode);
                    Require(device.Held && manager.IsAnyHotkeyRunActive, "Missing simulated hold: " + mode);
                    var popup = loaded[before];
                    var stop = Visuals<Button>(popup).Single(b => Equals(b.Content, "停止本次"));
                    var close = Visuals<Button>(popup).Single(b => Equals(b.Content, "×"));
                    Require(stop.IsCancel && stop.IsVisible && close.IsVisible, "Missing explicit stop/close actions");
                    if (mode == "F9") sequence.Press(new(ScriptHotkeyInputKind.Keyboard, "F9"), 100);
                    if (mode == "toolbar") manager.StopAll(ScriptRunStopReason.Toolbar);
                    if (mode == "stop") Click(stop);
                    if (mode == "escape") RouteKey(popup, Key.Escape);
                    if (mode == "close") Click(close);
                    if (mode == "dismiss") popup.Close();
                    if (mode == "confirm") Confirm(popup);
                    await work.WaitAsync(TimeSpan.FromSeconds(4));
                    await Until(() => !popup.IsVisible, "Orphan modal: " + mode);
                    Require(!device.Held && !manager.IsAnyHotkeyRunActive &&
                        device.SentFollower == (mode == "confirm"), "Incorrect cleanup or continuation: " + mode);
                }
                Console.WriteLine("PASS F9, stop all, timeout, stop-this-run, Escape, X and dismiss release held key; only OK proceeds");

                using (var parent = new CancellationTokenSource(10000))
                {
                    var device = new DialogDevice();
                    var executor = new GraphRuntimeExecutor(
                        new RuntimeAdapters(null!, device, null!, null!, null!, null!, ui), NodeRegistry.CreateDefault());
                    var start = GraphRuntimeNode.ForStart("begin", "开始");
                    var held = GraphRuntimeNode.ForKeyboard("press", "按住", PressReleaseMode.Press, "Ctrl", 1, 1);
                    var fork = GraphRuntimeNode.ForMultiThread("split", "并行", 2);
                    var prompt = GraphRuntimeNode.ForCommon("prompt", "提示", NodeKind.ShowMessage, "one", title, "", 0, 0, 0, 0, false);
                    var peer = prompt with { Id = "peer", Text = "two" };
                    var after = GraphRuntimeNode.ForKeyboard("later", "后续", PressReleaseMode.Click, "M", 1, 1);
                    static GraphRuntimeConnection Wire(string from, string to, string pin = "exec_out") =>
                        new(from, pin, PinKind.Execution, to, "exec_in", PinKind.Execution);
                    var parallel = new GraphExecutionPlan([start, held, fork, prompt, peer, after], [
                        Wire("begin", "press"), Wire("press", "split"),
                        Wire("split", "prompt", MultiThreadNodeViewModel.ThreadOutputPinName(1)),
                        Wire("split", "peer", MultiThreadNodeViewModel.ThreadOutputPinName(2)),
                        Wire("split", "later", MultiThreadNodeViewModel.FailedPinName),
                        Wire("split", "later", MultiThreadNodeViewModel.CompletedPinName)]);
                    var independent = new GraphExecutionPlan([start, prompt, after],
                        [Wire("begin", "prompt"), Wire("prompt", "later")]);
                    int before = loaded.Count;
                    var a = Task.Run(() => executor.Execute(parallel, ".", parent.Token));
                    await Until(() => loaded.Count == before + 1, "Missing parallel prompt");
                    var b = Task.Run(() => executor.Execute(independent, ".", parent.Token));
                    await Task.Delay(80);
                    Click(Visuals<Button>(loaded[before]).Single(x => Equals(x.Content, "停止本次")));
                    await Cancelled(a);
                    await Until(() => loaded.Count == before + 2, "Independent prompt missing or stale sibling");
                    Require(!parent.IsCancellationRequested && !b.IsCompleted && !device.Held && !device.SentFollower,
                        "Local stop leaked to parent/peer or ran recovery");
                    Confirm(loaded[before + 1]);
                    var result = await b.WaitAsync(TimeSpan.FromSeconds(3));
                    Require(result.Success && device.SentFollower && loaded.Count == before + 2,
                        "Independent run did not complete");
                }
                Console.WriteLine("PASS stop-this-run cancels siblings, not shared caller, independent run or unrelated prompt");

                int count = loaded.Count;
                ui.Notify(title, "notification", NotificationSeverity.Warning);
                await Until(() => loaded.Count == count + 1, "Missing independent notification");
                Require(!Visuals<Button>(loaded[count]).Any(b => Equals(b.Content, "停止本次")), "Service notification got run actions");
                Confirm(loaded[count]);
                Console.WriteLine("PASS ordinary notification remains an independent OK dialog");
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                foreach (var w in loaded.Where(w => w.IsVisible).ToArray()) w.Close();
                frame.Continue = false;
            }
        });
        Dispatcher.PushFrame(frame);
        if (failure != null) throw new InvalidOperationException("Runtime modal smoke failed", failure);
    }

    private sealed class DialogDevice : IKeyboardAdapter, IExecutionScopedInputAdapter
    {
        private Guid _owner;
        internal volatile bool Held;
        internal bool SentFollower;
        public void ExecuteKey(string key, PressReleaseMode mode)
        {
            if (mode == PressReleaseMode.Press)
            {
                _owner = RuntimeExecutionInputContext.CurrentExecutionId;
                Held = true;
            }
            if (key == "M") SentFollower = true;
        }
        public void ReleaseExecution(Guid id) { if (id == _owner) Held = false; }
        public void ReleaseAllKeys() => throw new InvalidOperationException("Unexpected global release");
        public void ReleaseAllExecutions() => throw new InvalidOperationException("Unexpected global release");
    }
}
