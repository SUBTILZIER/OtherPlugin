using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBlock = System.Windows.Controls.TextBlock;
using MouseButton = System.Windows.Input.MouseButton;

namespace AutomationStudioWpf.Interaction;

/// <summary>Use focused WPF events only. Rehearsal has no graph executor, device adapter or global listener.</summary>
internal partial class ScriptHotkeyCaptureWindow : Window
{
    private readonly bool _keyboardOnly;
    private readonly HotkeySequence? _trial;
    private HotkeyAddress? _lastKey;
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromMilliseconds(80) };
    public ScriptHotkeySettings? Result { get; private set; }

    internal ScriptHotkeyCaptureWindow(Window owner, bool keyboardOnly = false, ScriptRunSettings? test = null)
    {
        Owner = owner;
        InitializeComponent();
        _keyboardOnly = keyboardOnly;
        Title = keyboardOnly ? "录入按键" : test == null ? "设置全局热键" : "试按快捷键";
        Description.Text = keyboardOnly ? "按下一个键填入节点。多键输入请使用「组合键」。" :
            test == null ? "按下键盘键，或在下方区域单击鼠标、滚动滚轮。" :
            "只检测本窗口的按键和连按次数，不执行脚本。";
        Footer.Text = test == null ? "Esc 取消" : "全局监听请看「响应中」。Esc 退出";
        Outcome.Text = "等待按键";
        Hint.Text = keyboardOnly ? "需要 Esc 时请从下拉列表选择" : "按键或在此区域操作鼠标";
        if (test == null) return;

        static string Describe(string name, ScriptHotkeySettings value) =>
            $"{name}    {value.Key}" + (value.PressCount > 1 ? $"   ·   {value.PressCount} 次 / {value.TriggerWindowMs} ms" : "");
        var labels = new List<string>();
        if (test.StartHotkey.IsConfigured) labels.Add(Describe("启动", test.StartHotkey));
        if (test.StopHotkey.IsConfigured) labels.Add(Describe("终止", test.StopHotkey));
        BindingList.Text = string.Join(Environment.NewLine, labels);
        BindingList.Visibility = Visibility.Visible;
        var candidate = new ContentAssetViewModel { Name = "试按", IsScriptEnabled = true, RunSettings = test };
        _trial = new HotkeySequence(match =>
        {
            string label = match.Action == ScriptHotkeyAction.Start ? "启动" : "终止";
            Feedback($"匹配{label}热键", "可继续试按其他按键。", "NodeEntryBrush");
        });
        _trial.Replace(ScriptHotkeyPlan.Build([candidate]).Bindings, _ => true);
        _expiry.Tick += (_, _) =>
        {
            if (!_trial.HasPending) { _expiry.Stop(); return; }
            _trial.Flush(Environment.TickCount64);
            if (!_trial.HasPending)
            {
                _expiry.Stop();
                Feedback("连按超时", "未达到指定次数，请再试一次。", "CompileDirtyBorderBrush");
            }
        };
        Closed += (_, _) => _expiry.Stop();
    }

    private void Feedback(string title, string hint, string role)
    {
        Outcome.Text = title;
        Outcome.SetResourceReference(TextBlock.ForegroundProperty, role);
        Hint.Text = hint;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void MoveTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void CaptureKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (e.IsRepeat || Result != null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { DialogResult = false; return; }
        Receive(ScriptHotkeyInputKind.Keyboard, key.ToString());
    }

    private void CaptureMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_keyboardOnly) Receive(ScriptHotkeyInputKind.Mouse, e.ChangedButton.ToString());
    }

    private void CaptureMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (!_keyboardOnly && e.Delta != 0)
            Receive(ScriptHotkeyInputKind.Mouse, e.Delta > 0 ? "WheelForward" : "WheelBackward");
    }

    private void Receive(ScriptHotkeyInputKind kind, string key)
    {
        if (Result != null) return;
        var address = new HotkeyAddress(kind, key);
        if (_trial != null)
        {
            if (_lastKey != address)
            {
                _trial.Cancel();
                _lastKey = address;
            }
            if (!_trial.HasKey(address))
            {
                _trial.Cancel();
                Feedback("未匹配", "请按上方列出的启动键或终止键。", "CompileDirtyBorderBrush");
                return;
            }
            _trial.Press(address, Environment.TickCount64);
            int count = _trial.PendingCount(address);
            if (count > 0)
            {
                Feedback($"{address}  ·  已按 {count} 次", "等待继续按下…", "EditorSelectedAccentBrush");
                _expiry.Start();
            }
            return;
        }

        if (_keyboardOnly)
        {
            if (KeyboardKeys.Canonical(key) is not { } output)
            {
                Feedback("暂不支持该键", "请换一个键，或按 Esc 返回并从列表选择。", "CompileDirtyBorderBrush");
                return;
            }
            key = output;
        }
        var captured = new ScriptHotkeySettings { InputKind = kind, Key = key };
        if (!_keyboardOnly && HotkeyAddress.Resolve(captured) == null)
        {
            Feedback("无法识别该键", "请换一个按键。", "CompileDirtyBorderBrush");
            return;
        }
        Result = captured;
        DialogResult = true;
    }
}
