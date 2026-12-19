using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckHotkeyConflicts(MainWindow window)
    {
        CheckSingleKeyModifiers(window);
        CheckModelessTools(window);
        var lesson = Lessons.All.Single(l => l.Number == 7);
        window.OpenLesson(lesson, true);
        Idle(window);
        var first = window.EditorSessions.Single(s => s.IsActive);
        var a = first.ContentAsset;
        a.IsScriptEnabled = true;
        var edit = ScriptRunEdit.From(a.RunSettings);
        a.SetRunEdit(edit with { Start = edit.Start with { Key = "F8" }, Stop = edit.Stop with { Key = "F9" } });
        first.SurfaceContext!.SelectNode(first.Nodes.First());
        window.OpenLesson(lesson, true);
        Idle(window);
        var second = window.EditorSessions.Single(s => s.IsActive);
        var b = second.ContentAsset;
        b.IsScriptEnabled = true;
        second.SurfaceContext!.SelectNode(null);
        Require(window.TryShowScriptPropertiesInInspector(second, second.Surface!), "Missing inspector");
        var summary = (ScriptPropertiesSummaryControl)second.Surface!.ScriptPropertiesSummaryHost.Content;
        summary.Refresh();
        Idle(window);
        var keys = new Queue<Key>([Key.F8, Key.F9]);
        bool modal = false;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, e) =>
            {
                if (sender is not Window popup || popup == window || popup != e.OriginalSource) return;
                popup.Opacity = 0;
                popup.Dispatcher.BeginInvoke(() =>
                {
                    if (popup is ScriptHotkeyCaptureWindow) RouteKey(popup, keys.Dequeue());
                    else if (popup is ScriptPropertiesWindow)
                    {
                        modal = true;
                        Click(Visuals<Button>(popup).Single(x => Equals(x.Content, "定位脚本")));
                    }
                    if (popup.IsVisible) popup.Close();
                });
            }));
        Button[] Links() => Visuals<Button>(summary).Where(x => Equals(x.Content, "定位脚本")).ToArray();
        void Record()
        {
            Click(Visuals<Button>(summary).First(x => Equals(x.Content, "设置")));
            Idle(window);
        }
        Record();
        Require(Links().Length == 1 && b.PendingRunEdit?.Start.Key == "F8", "No immediate collision on capture");
        foreach (var key in new[] { Key.Q, Key.D, Key.Delete, Key.Left, Key.Back })
            Require(window.EditorOwnsKey(key), $"Global start must yield to local command: {key}");
        Require(!window.EditorOwnsKey(Key.F8), "Unrelated F8 should reach its script");
        var trial = new ScriptHotkeyCaptureWindow(window, test: new ScriptRunSettings
        {
            StartHotkey = new() { Key = "F8", PressCount = 2, TriggerWindowMs = 3000 }
        });
        // Use the routed control events before opening a modal so the capture
        // queue of the surrounding test is not involved.
        foreach (var key in new[] { Key.F8, Key.F11, Key.F8 })
            trial.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Require(trial.Outcome.Text == "匹配启动热键", "Unrelated key reset the trial but not the live trigger");
        trial.Close();
        Console.WriteLine("PASS local shortcuts and rehearsal with intervening unbound key");
        Visuals<Expander>(summary).First(x => Equals(x.Header, "连续按键设置")).IsExpanded = true;
        Idle(window);
        var count = Visuals<TextBox>(summary).Single(x =>
            System.Windows.Automation.AutomationProperties.GetName(x) == "启动按下次数");
        count.Text = "11";
        Idle(window);
        Require(b.RunEditError?.Contains("1～10") == true && Links().Length == 0 &&
            Visuals<TextBlock>(summary).Any(t => t.Text.Contains("1～10")),
            "An invalid repeat count must explain the range, not report a collision.");
        count.Text = "2";
        Idle(window);
        Require(b.RunEditError == null && Links().Length == 0, "Single and double starts must coexist");
        Record();
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(window);
            Require(Links().Length == 1 && Visuals<TextBlock>(summary).Any(x =>
                x.Text.Contains(a.Name) && x.Text.Contains("终止键须独占")), "Stop collision not visible");
            Links().Single().BringIntoView();
            Idle(window);
            Capture(window, "HotkeyConflict" + theme);
        }
        var draft = b.PendingRunEdit;
        Click(Links().Single());
        Idle(window);
        Require(first.IsActive && first.Surface!.ScriptPropertiesSummaryHost.IsVisible &&
            first.Nodes.All(n => !n.IsSelected) && draft == b.PendingRunEdit, "Jump missed settings or destroyed draft");
        window.EditRunSettingsItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Idle(window);
        Require(modal && second.IsActive && b.PendingRunEdit == draft && !b.RunSettings.StartHotkey.IsConfigured,
            "Modal jump published a draft or opened the wrong asset");
        Click(Visuals<Button>(summary).First(x => Equals(x.Content, "清空")));
        Idle(window);
        Require(Links().Length == 0 && window.Journal.Snapshot().Length == 0, "Stale collision or unexpected execution");
        Console.WriteLine("PASS immediate draft conflicts, press counts, stop exclusivity, both themes, inspector and modal jumps, clear");
    }

    private sealed class SimulatedTool : Window
    {
        internal void Enter() => OnActivated(EventArgs.Empty);
        internal void Leave() => OnDeactivated(EventArgs.Empty);
    }

    // Simulate WPF activation and the queued logical presses only. Never
    // activate a native window, register a listener or execute a script.
    private static void CheckModelessTools(MainWindow host)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        List<ScriptHotkeyTrigger> events = [];
        using var service = new ScriptHotkeyService(host, events.Add, _ => false, () => true);
        var sequence = (HotkeySequence)typeof(ScriptHotkeyService).GetField("_sequence", flags)!.GetValue(service)!;
        var a = new ContentAssetViewModel { IsScriptEnabled = true, RunSettings = new()
        {
            StartHotkey = new() { Key = "F5" },
            StopHotkey = new() { Key = "F6", PressCount = 2, TriggerWindowMs = 10000 }
        } };
        var b = new ContentAssetViewModel { IsScriptEnabled = true, RunSettings = new()
            { StartHotkey = new() { Key = "Left", InputKind = ScriptHotkeyInputKind.Mouse } } };
        sequence.Replace(ScriptHotkeyPlan.Build([a, b]).Bindings, s => s == a);
        void Queue(ScriptHotkeySettings key) => typeof(ScriptHotkeyService).GetMethod("QueuePress", flags)!
            .Invoke(service, [HotkeyAddress.Resolve(key)!.Value, Environment.TickCount64]);
        var first = service.TrackTool(new SimulatedTool());
        var next = service.TrackTool(new SimulatedTool());
        Queue(a.RunSettings.StopHotkey);
        Idle(host);
        Queue(a.RunSettings.StartHotkey); // queued just before activation
        first.Enter();
        next.Enter();
        first.Leave();
        Queue(a.RunSettings.StartHotkey);
        Queue(b.RunSettings.StartHotkey);
        Queue(a.RunSettings.StopHotkey);
        next.Leave();
        Idle(host);
        Require(events.Count == 1 && events[0] == new ScriptHotkeyTrigger(a, ScriptHotkeyAction.Stop),
            "A tool activation must cancel starts, never an active script's stop gesture.");
        Queue(a.RunSettings.StartHotkey);
        Queue(b.RunSettings.StartHotkey);
        Idle(host);
        Require(events.Count == 3 && events[1].Asset == a && events[2].Asset == b,
            "Start bindings did not resume outside the tool.");
        first.Close();
        next.Close();
        Console.WriteLine("PASS modeless keyboard/mouse, queued starts, active stops and reactivation");
    }

    // Test the actual dispatch path without installing a hook, starting an
    // automation or sending input to the operating system.
    private static void CheckSingleKeyModifiers(MainWindow host)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        foreach (bool foreground in new[] { true, false })
        foreach (var mod in new[] { Key.None, Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.LeftShift, Key.LWin })
        {
            var owner = new Window();
            var seen = new List<ScriptHotkeyAction>();
            using var service = new ScriptHotkeyService(owner, t => seen.Add(t.Action), _ => false, () => foreground);
            var sequence = (HotkeySequence)typeof(ScriptHotkeyService).GetField("_sequence", flags)!.GetValue(service)!;
            var asset = new ContentAssetViewModel { IsScriptEnabled = true, RunSettings = new()
                { StartHotkey = new() { Key = "S" }, StopHotkey = new() { Key = "F9" } } };
            sequence.Replace(ScriptHotkeyPlan.Build([asset]).Bindings, _ => true);
            void Down(Key key) => typeof(ScriptHotkeyService).GetMethod("KeyDown", flags)!
                .Invoke(service, [KeyInterop.VirtualKeyFromKey(key)]);
            if (mod != Key.None) Down(mod);
            Down(Key.S);
            Down(Key.F9);
            Idle(host);
            Require(seen.Count == (mod == Key.None ? 2 : 1) && seen.Last() == ScriptHotkeyAction.Stop,
                $"Wrong single-key handling: foreground={foreground}, modifier={mod}");
            owner.Close();
        }
        Console.WriteLine("PASS foreground/background single-key starts, modified keys ignored, stop still active");
    }

    // Opt in to a brief registration over the isolated log-only lesson. No physical input is sent.
    private static void CheckKeyboard(MainWindow window)
    {
        var captures = new Queue<Key>([Key.F5, Key.F6, Key.F8]);
        var trialTheme = "Light";
        bool tested = false;
        bool multi = false;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, e) =>
            {
                if (sender is not Window popup || popup == window || popup != e.OriginalSource) return;
                popup.Opacity = 0;
                popup.Dispatcher.BeginInvoke(() =>
                {
                    if (popup is ScriptHotkeyCaptureWindow probe && probe.Title == "试按快捷键")
                    {
                        Require(!InputMethod.GetIsInputMethodEnabled(probe.Pad), "IME enabled in shortcut rehearsal");
                        RouteKey(window: popup, key: Key.F11);
                        Require(probe.Outcome.Text == "未匹配", "Unrelated key matched");
                        RouteKey(popup, Key.F5);
                        if (multi)
                        {
                            Require(probe.Outcome.Text.Contains("已按 1 次"), "Single key was mistaken for double");
                            RouteKey(popup, Key.F5);
                        }
                        Require(probe.Outcome.Text == "匹配启动热键", "Expected start");
                        Capture(probe, "HotkeyTrial" + trialTheme);
                        RouteKey(popup, Key.F6);
                        Require(probe.Outcome.Text == "匹配终止热键" && probe.Result == null, "Expected stop");
                        tested = true;
                        RouteKey(popup, Key.Escape);
                    }
                    else if (popup is ScriptHotkeyCaptureWindow keyWindow && captures.TryDequeue(out var key))
                    {
                        if (keyWindow.Title == "录入按键")
                        {
                            RouteKey(keyWindow, Key.F23);
                            Require(keyWindow.IsVisible && keyWindow.Result == null, "Unsupported keyboard output accepted");
                            Capture(keyWindow, "KeyboardUnsupported");
                        }
                            if (key == Key.E) Press(keyWindow.Pad, key);
                            else RouteKey(popup, key);
                    }
                    if (popup.IsVisible) popup.Close();
                });
            }));
        window.OpenLesson(Lessons.All.Single(l => l.Number == 7), true);
        Idle(window);
        var session = window.EditorSessions.Single(s => s.IsActive);
        var asset = session.ContentAsset;
        var view = session.Surface!;
        var ctx = session.SurfaceContext!;
        view.SetPanel(true, true);
        ctx.SelectNode(null);
        Idle(window);
        Require(window.TryShowScriptPropertiesInInspector(session, view), "Missing settings.");
        Idle(window);
        var settings = (ScriptPropertiesSummaryControl)view.ScriptPropertiesSummaryHost.Content;
        var enabled = Visuals<CheckBox>(settings).Single(c => Equals(c.Content, "全局快捷键响应"));
        enabled.IsChecked = true;
        Idle(window);
        var capture = Visuals<Button>(settings).Where(b => Equals(b.Content, "设置")).ToArray();
        Require(capture.Length == 2, "Missing capture fields");
        foreach (var b in capture) { Click(b); Idle(window); }
        Require(captures.Count == 1, "Missing key captures.");
        Require(!Visuals<Button>(settings).Any(b => Equals(b.Content, "仅存草稿") || Equals(b.Content, "应用设置")),
            "An intermediate apply step returned.");
        Require(asset.IsScriptEnabled && asset.EditingSettings.StartHotkey.Key == "F5" &&
            asset.EditingSettings.StopHotkey.Key == "F6" && asset.ResponseLabel == "待生效" &&
            asset.ResponseKey == "" && asset.HasUnsavedChanges, "Draft incorrectly armed.");
        var publish = Visuals<Button>(settings).Single(b => Equals(b.Content, "保存全部并生效"));
        Require(publish.IsEnabled, "Cannot publish saved draft.");
        publish.BringIntoView();
        Idle(window);
        Capture(window, "HotkeyDraft");
        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            tested = false;
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            trialTheme = theme.ToString();
            Idle(window);
            Click(Visuals<Button>(settings).Single(b => Equals(b.Content, "试按")));
            Idle(window);
            Require(tested && !window.IsExecuting && window.Journal.Snapshot().Length == 0 && asset.ResponseKey == "",
                "Rehearsal must never publish or run.");
        }
        var advanced = Visuals<Expander>(settings).First(e => Equals(e.Header, "连续按键设置"));
        advanced.IsExpanded = true;
        Idle(window);
        var pressCount = Visuals<TextBox>(settings).Single(b =>
            System.Windows.Automation.AutomationProperties.GetName(b) == "启动按下次数");
        pressCount.Text = "2";
        multi = true;
        trialTheme = "Double";
        tested = false;
        Idle(window);
        Click(Visuals<Button>(settings).Single(b => Equals(b.Content, "试按")));
        Require(tested && !window.IsExecuting && window.Journal.Snapshot().Length == 0 && asset.ResponseKey == "",
            "Double-press rehearsal affected live bindings.");
        pressCount.Text = "1";
        advanced.IsExpanded = false;
        Idle(window);
        Console.WriteLine("PASS local rehearsal with unrelated key, F5 single and double, F6 stop, Esc, both themes, no real execution");
        Click(publish);
        Idle(window);
        Require(asset.ResponseLabel == "响应中" && asset.ResponseKey == "F5", "Not listening: " + asset.ScriptEnabledToolTip);
        var saved = new GraphLibraryService().LoadContentLibrary().Single(a => a.Id == asset.Id);
        Require(saved.IsScriptEnabled && saved.RunSettings.StartHotkey.Key == "F5" &&
            saved.RunSettings.StopHotkey.Key == "F6", "Bindings missing from saved copy.");
        enabled.BringIntoView();
        Idle(window);
        Capture(window, "HotkeyActive");
        var f5 = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.F5)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(f5);
        Idle(window);
        Require(f5.Handled && window.Journal.Snapshot().Length == 0, "Local trial stole the global shortcut.");
        Click(capture[0]);
        Idle(window);
        Require(captures.Count == 0 && asset.ResponseKey == "F5" &&
            asset.TriggerSummary.Contains("F5") && !asset.TriggerSummary.Contains("F8") &&
            asset.PendingShortcuts?.Contains("F8") == true, "Pending edit replaced the saved key.");
        enabled.BringIntoView();
        Idle(window);
        Capture(window, "HotkeyPending");
        Click(window.AssetPageTab);
        Idle(window);
        window.ContentBrowserListBox.SelectedItem = asset;
        Idle(window);
        Require(Visuals<TextBlock>(window.AssetDetailRows).Any(t => t.Text.Contains("F5")) &&
            Visuals<TextBlock>(window.AssetDetailRows).Any(t => t.Text.Contains("F8")), "Active/draft details missing");
        Capture(window, "HotkeyDetails");
        Click(window.RestoreAssetPage);
        Idle(window);
        Click(publish);
        Idle(window);
        Require(asset.ResponseLabel == "响应中" && asset.ResponseKey == "F8" &&
            new GraphLibraryService().LoadContentLibrary().Single(a => a.Id == asset.Id).RunSettings.StartHotkey.Key == "F8",
            "Direct save should activate F8 without an intermediate draft click.");
        Console.WriteLine("PASS F5 remains active until direct save, F8 registered after one click");
        enabled.IsChecked = false;
        Idle(window);
        Require(asset.ResponseLabel == "禁止响应", "Stop listening failed");
        Console.WriteLine("PASS F5/F6 capture -> draft -> explicit save -> registration, persisted keys, no local trial, disable.");
        window.AddFromHandbook(NodeKind.Keyboard);
        var node = session.Nodes.OfType<KeyboardNodeViewModel>().Single();
        Require(node.OperationMode == PressReleaseMode.Click, "New keyboard should click");
        node.Key = "Easda";
        ctx.SelectNode(null);
        ctx.SelectNode(node);
        Idle(window);
        ComboBox SelectorForKey() => Visuals<ComboBox>(view.InspectorPanel)
            .Single(c => c.IsVisible && c.DataContext is InspectorFieldViewModel { Key: "key" });
        var combo = SelectorForKey();
        Require(!combo.IsEditable && combo.Items.Count > 75 && combo.SelectedIndex == -1 &&
            node.Key == "Easda", "Unrecognized saved key must remain repairable.");
        Capture(window, "KeyboardInvalid");
        combo.SelectedValue = "E";
        Idle(window);
        Require(node.Key == "E", "Selection did not apply");
        foreach (var (input, expected) in new[] { (Key.Delete, "DeleteKey"), (Key.Escape, "DeleteKey"), (Key.E, "E") })
        {
            captures.Enqueue(input);
            Click(Visuals<Button>(view.InspectorPanel).Single(b => b.IsVisible && Equals(b.Content, "录入")));
            Idle(window);
            Require(node.Key == expected && Equals(combo.SelectedValue, expected), "Recording not applied: " + expected);
        }
        Console.WriteLine("PASS focused key entry rejects F23, maps Delete, Esc preserves value");
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(window);
            combo = SelectorForKey();
            Require(Equals(combo.SelectedValue,"E") && combo.IsTextSearchEnabled &&
                !InputMethod.GetIsInputMethodEnabled(combo), "Selection or key search lost on theme change");
            combo.IsDropDownOpen = true;
            Idle(window);
            Require(combo.IsDropDownOpen, "Dropdown did not open");
            combo.IsDropDownOpen = false;
            Idle(window);
            Capture(window, "Keyboard" + theme);
        }
        Console.WriteLine($"PASS non-editable keyboard dropdown: {combo.Items.Count - 1} keys; Easda -> E, click, Light/Dark.");
    }
}
