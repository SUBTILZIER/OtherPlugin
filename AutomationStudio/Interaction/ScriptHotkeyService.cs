using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.Adapters;

namespace AutomationStudioWpf.Interaction;

public enum ScriptHotkeyAction
{
    Start,
    Stop,
}

public sealed record ScriptHotkeyTrigger(ContentAssetViewModel Asset, ScriptHotkeyAction Action);

internal sealed class ScriptHotkeyService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_MOUSEWHEEL = 0x020A;

    private readonly Window _owner;
    private readonly HotkeySequence _sequence;
    private readonly Func<Key, bool>? _localCommand;
    private readonly Func<bool>? _detachedActive;
    private readonly HashSet<int> _claimedStops = [];
    private readonly LowLevelKeyboardProc _keyboardProc;
    private readonly LowLevelMouseProc _mouseProc;
    private readonly HashSet<int> _pressedKeys = [];
    private readonly DispatcherTimer _flushTimer;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private int _triggerSuspendCount;
    private long _inputEpoch;
    private long _startEpoch;
    private long _typingEpoch;
    private readonly HashSet<Window> _editors = [];
    private Window? _activeTool;
    private bool _disposed;

    public ScriptHotkeyService(Window owner, Action<ScriptHotkeyTrigger> onTrigger, Func<Key, bool>? localCommand = null,
        Func<bool>? detachedActive = null)
    {
        _owner = owner;
        _sequence = new HotkeySequence(onTrigger);
        _localCommand = localCommand;
        _detachedActive = detachedActive;
        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
        _flushTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(80),
        };
        _flushTimer.Tick += (_, _) => FlushReadyPresses();
        TrackEditor(owner);
        ComponentDispatcher.EnterThreadModal += CancelQueuedStarts;
    }

    // A detached editor can receive focus while execution has frozen the
    // selected session. Follow actual window focus, not the active tab.
    internal void TrackEditor(Window window)
    {
        if (!_editors.Add(window)) return;
        window.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(EditorFocus), true);
        window.Closed += UntrackEditor;
    }

    private void UntrackEditor(object? sender, EventArgs args)
    {
        if (sender is not Window window || !_editors.Remove(window)) return;
        window.RemoveHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(EditorFocus));
        window.Closed -= UntrackEditor;
    }

    private static bool TypingKey(HotkeyAddress key) =>
        key.Device == ScriptHotkeyInputKind.Keyboard && Enum.TryParse<Key>(key.Key, out var value) &&
        CommandInput.TextKey(value);

    private void EditorFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_disposed || !CommandInput.IsTextEntry(e.NewFocus)) return;
        // A single tap may still be waiting for a possible double. Never
        // let a queued start, or its taps, cross into a text-edit session.
        _typingEpoch++;
        _sequence.CancelStarts(TypingKey);
        if (!_sequence.HasPending) _flushTimer.Stop();
    }

    private bool EditorActive => _editors.Any(window => window.IsActive) || _detachedActive?.Invoke() == true;

    // Owner dialogs have their own shortcuts. A key used to edit a shortcut
    // must not also start a script, even if the dialog closes before dispatch.
    // Stop commands for already running scripts remain available.
    private void CancelQueuedStarts(object? sender, EventArgs args)
    {
        _startEpoch++;
        _sequence.CancelStarts();
        if (!_sequence.HasPending) _flushTimer.Stop();
    }

    // Modeless tools do not enter ComponentDispatcher's modal loop. Treat
    // their active lifetime like a dialog, not like the canvas or an external
    // program. A queued tap must not leak across a brief activation either.
    internal T TrackTool<T>(T tool) where T : Window
    {
        tool.Activated += (_, _) =>
        {
            if (_disposed) return;
            _activeTool = tool;
            CancelQueuedStarts(tool, EventArgs.Empty);
        };
        tool.Deactivated += Leave;
        tool.Closed += Leave;
        return tool;

        void Leave(object? sender, EventArgs args)
        {
            if (ReferenceEquals(_activeTool, tool)) _activeTool = null;
        }
    }

    private bool SuppressStarts => _activeTool != null || ComponentDispatcher.IsThreadModal;

    public ScriptHotkeyRefreshResult Refresh(
        IEnumerable<ContentAssetViewModel> assets,
        Func<ContentAssetViewModel, object?> stopTarget, bool runningChange = false)
    {
        if (_disposed || _owner.Dispatcher.HasShutdownStarted || _owner.Dispatcher.HasShutdownFinished)
            return new ScriptHotkeyRefreshResult([], HookInstallResult.None);

        var plan = ScriptHotkeyPlan.Build(assets);
        if (!runningChange) CancelQueuedPresses();
        // Arm both devices before dispatching a start. A mouse stop must be ready
        // even when the start key is on the keyboard (and vice versa).
        var needed = plan.Bindings.Where(b => b.Action == ScriptHotkeyAction.Start ||
            b.Asset.RunSettings.StartHotkey.IsConfigured || stopTarget(b.Asset) != null).ToArray();
        var hooks = InstallHooks(needed.Any(b => b.Address.Device == ScriptHotkeyInputKind.Keyboard),
            needed.Any(b => b.Address.Device == ScriptHotkeyInputKind.Mouse));
        bool Available(HotkeyBinding b) => b.Address.Device == ScriptHotkeyInputKind.Keyboard
            ? hooks.Keyboard.Installed : hooks.Mouse.Installed;
        var unavailable = needed.Where(b => !Available(b)).Select(b => b.Asset.Id).ToHashSet();
        _sequence.ReplaceWithOwners(needed.Where(b => Available(b) &&
            (b.Action == ScriptHotkeyAction.Stop || !unavailable.Contains(b.Asset.Id))), stopTarget, runningChange);
        if (!_sequence.HasPending) _flushTimer.Stop();
        return new ScriptHotkeyRefreshResult(plan.Issues.Select(i => i.Message).ToArray(), hooks) { Plan = plan };
    }

    public IReadOnlyList<string> Validate(IEnumerable<ContentAssetViewModel> assets,
        ContentAssetViewModel? editingAsset = null, ScriptRunSettings? editingSettings = null,
        IReadOnlyDictionary<ContentAssetViewModel, ScriptRunSettings>? pending = null) =>
        ScriptHotkeyPlan.Build(assets, asset => ReferenceEquals(asset, editingAsset) && editingSettings != null
            ? editingSettings : pending?.GetValueOrDefault(asset) ?? asset.RunSettings)
            .Issues.Select(i => i.Message).ToArray();

    public static bool SameHotkey(ScriptHotkeySettings left, ScriptHotkeySettings right) =>
        HotkeyAddress.Resolve(left) is { } a && a == HotkeyAddress.Resolve(right);

    public IDisposable SuspendTriggers()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _triggerSuspendCount++;
        if (_triggerSuspendCount == 1)
        {
            CancelQueuedPresses();
        }

        return new TriggerSuspension(this);
    }

    public void Dispose()
    {
        ComponentDispatcher.EnterThreadModal -= CancelQueuedStarts;
        if (_disposed)
            return;

        _disposed = true;
        foreach (var window in _editors.ToArray()) UntrackEditor(window, EventArgs.Empty);
        _flushTimer.Stop();
        _sequence.Cancel();
        UninstallHooks();
    }

    internal void EmergencyStopWithoutUi()
    {
        _disposed = true;
        UninstallHooks();
    }

    // The global hook already dispatches these keys. Do not start a second, local debug action.
    internal bool OwnsEditorKey(Key key, ModifierKeys modifiers, bool debugging)
    {
        if (_disposed || _triggerSuspendCount != 0 || _keyboardHook == IntPtr.Zero) return false;
        if (_claimedStops.Contains(KeyInterop.VirtualKeyFromKey(key))) return true;
        var address = new HotkeyAddress(ScriptHotkeyInputKind.Keyboard, key.ToString());
        if (!_sequence.IsStart(address)) return _sequence.Handles(address, Environment.TickCount64);
        return !debugging && modifiers == ModifierKeys.None && !SuppressStarts &&
            _localCommand?.Invoke(key) != true;
    }

    internal bool IsListeningForStart(ContentAssetViewModel saved) => !_disposed && _sequence.HasStart(saved);

    private void QueuePress(HotkeyAddress key, long now)
    {
        if (_triggerSuspendCount > 0 || !_sequence.HasKey(key)) return;
        bool start = _sequence.IsStart(key);
        if (start && SuppressStarts) return;
        long epoch = _startEpoch;
        long typing = _typingEpoch;
        PostToOwner(() =>
        {
            if (_triggerSuspendCount > 0 || start && (epoch != _startEpoch || SuppressStarts)) return;
            if (start && typing != _typingEpoch && TypingKey(key)) return;
            _sequence.Press(key, now);
            if (!_disposed && _sequence.HasPending && !_flushTimer.IsEnabled) _flushTimer.Start();
        });
    }

    // A single-key start is not a combination, even in another program.
    // A stop always wins, including while modifiers are held.
    private static readonly int[] ModifierKeysVk = [0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5];

    private bool AnotherModifierDown(int vk) =>
        _pressedKeys.Any(k => k != vk && k is
            0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5);

    private void KeyDown(int vk)
    {
        if (!_pressedKeys.Add(vk) || _triggerSuspendCount > 0) return;
        var key = KeyInterop.KeyFromVirtualKey(vk);
        var address = new HotkeyAddress(ScriptHotkeyInputKind.Keyboard, key.ToString());
        // Decide before posting: the local command can close the asset page.
        bool start = _sequence.IsStart(address);
        if (start && (AnotherModifierDown(vk) ||
            (EditorActive && _localCommand?.Invoke(key) == true))) return;
        long now = Environment.TickCount64;
        if (!start && _sequence.Handles(address, now)) _claimedStops.Add(vk);
        QueuePress(address, now);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && !_disposed)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (info.dwExtraInfo != RuntimeExecutionInputContext.OutputTag)
                {
                    int message = wParam.ToInt32();
                    if (message is WM_KEYDOWN or WM_SYSKEYDOWN)
                        KeyDown(info.vkCode);
                    else if (message is WM_KEYUP or WM_SYSKEYUP)
                    {
                        _pressedKeys.Remove(info.vkCode);
                        _claimedStops.Remove(info.vkCode);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.Logger.Error($"键盘热键 Hook 回调失败：{ex.Message}");
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int message = wParam.ToInt32();
            if (nCode >= 0 && !_disposed && _triggerSuspendCount == 0 &&
                message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN or WM_MOUSEWHEEL)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                string? key = info.dwExtraInfo == RuntimeExecutionInputContext.OutputTag ? null : message switch
                {
                    WM_LBUTTONDOWN => "Left",
                    WM_RBUTTONDOWN => "Right",
                    WM_MBUTTONDOWN => "Middle",
                    WM_XBUTTONDOWN => (short)(info.mouseData >> 16) == 1 ? "XButton1" : "XButton2",
                    WM_MOUSEWHEEL => (short)(info.mouseData >> 16) > 0 ? "WheelForward" : "WheelBackward",
                    _ => null,
                };
                if (key is not null)
                {
                    var address = new HotkeyAddress(ScriptHotkeyInputKind.Mouse, key);
                    // A mouse-only binding does not require a keyboard hook.
                    if (!_sequence.IsStart(address) || !(_keyboardHook != IntPtr.Zero
                        ? AnotherModifierDown(0) : ModifierKeysVk.Any(Down)))
                        QueuePress(address, Environment.TickCount64);
                }
            }
        }
        catch (Exception ex)
        {
            Logging.Logger.Error($"鼠标热键 Hook 回调失败：{ex.Message}");
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void FlushReadyPresses()
    {
        if (!_disposed && _triggerSuspendCount == 0) _sequence.Flush(Environment.TickCount64);
        if (!_sequence.HasPending) _flushTimer.Stop();
    }

    private HookInstallResult InstallHooks(bool keyboardRequired, bool mouseRequired)
    {
        if (!keyboardRequired)
            UninstallKeyboardHook();
        if (!mouseRequired)
            UninstallMouseHook();
        if (!keyboardRequired && !mouseRequired) return HookInstallResult.None;
        if ((!keyboardRequired || _keyboardHook != IntPtr.Zero) && (!mouseRequired || _mouseHook != IntPtr.Zero))
            return new(new(keyboardRequired, keyboardRequired, 0), new(mouseRequired, mouseRequired, 0));

        IntPtr moduleHandle;
        try
        {
            using var process = Process.GetCurrentProcess();
            using var module = process.MainModule;
            moduleHandle = module is null ? IntPtr.Zero : GetModuleHandle(module.ModuleName);
        }
        catch (Win32Exception ex)
        {
            int errorCode = ex.NativeErrorCode == 0 ? -1 : ex.NativeErrorCode;
            return new HookInstallResult(
                new HookEndpointInstallResult(keyboardRequired, _keyboardHook != IntPtr.Zero, keyboardRequired ? errorCode : 0),
                new HookEndpointInstallResult(mouseRequired, _mouseHook != IntPtr.Zero, mouseRequired ? errorCode : 0));
        }
        catch
        {
            return new HookInstallResult(
                new HookEndpointInstallResult(keyboardRequired, _keyboardHook != IntPtr.Zero, keyboardRequired ? -1 : 0),
                new HookEndpointInstallResult(mouseRequired, _mouseHook != IntPtr.Zero, mouseRequired ? -1 : 0));
        }
        int keyboardError = 0;
        if (keyboardRequired && _keyboardHook == IntPtr.Zero)
        {
            _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);
            if (_keyboardHook == IntPtr.Zero)
                keyboardError = Marshal.GetLastWin32Error();
            else
                // A modifier may already be held when the first script is enabled.
                foreach (int modifier in ModifierKeysVk)
                    if (Down(modifier)) _pressedKeys.Add(modifier);
        }

        int mouseError = 0;
        if (mouseRequired && _mouseHook == IntPtr.Zero)
        {
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
            if (_mouseHook == IntPtr.Zero)
                mouseError = Marshal.GetLastWin32Error();
        }

        return new HookInstallResult(
            new HookEndpointInstallResult(keyboardRequired, _keyboardHook != IntPtr.Zero, keyboardError),
            new HookEndpointInstallResult(mouseRequired, _mouseHook != IntPtr.Zero, mouseError));
    }

    private void UninstallHooks()
    {
        UninstallKeyboardHook();
        UninstallMouseHook();

        _pressedKeys.Clear();
    }

    private void UninstallKeyboardHook()
    {
        _claimedStops.Clear();
        if (_keyboardHook == IntPtr.Zero)
            return;

        if (!UnhookWindowsHookEx(_keyboardHook))
            Logging.Logger.Warn($"键盘热键 Hook 卸载失败，Win32 错误码：{Marshal.GetLastWin32Error()}");
        _keyboardHook = IntPtr.Zero;
        _pressedKeys.Clear();
    }

    private void UninstallMouseHook()
    {
        if (_mouseHook == IntPtr.Zero)
            return;

        if (!UnhookWindowsHookEx(_mouseHook))
            Logging.Logger.Warn($"鼠标热键 Hook 卸载失败，Win32 错误码：{Marshal.GetLastWin32Error()}");
        _mouseHook = IntPtr.Zero;
    }

    private void ResumeTriggers()
    {
        if (_triggerSuspendCount <= 0)
            return;

        _triggerSuspendCount--;
        if (_triggerSuspendCount == 0) CancelQueuedPresses();
    }

    internal void CancelQueuedPresses()
    {
        Interlocked.Increment(ref _inputEpoch);
        _sequence.Cancel();
        _flushTimer.Stop();
    }

    private void PostToOwner(Action action)
    {
        long epoch = Interlocked.Read(ref _inputEpoch);
        if (_disposed || _owner.Dispatcher.HasShutdownStarted || _owner.Dispatcher.HasShutdownFinished)
            return;

        try
        {
            _owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (epoch != Interlocked.Read(ref _inputEpoch) || _disposed ||
                    _owner.Dispatcher.HasShutdownStarted || _owner.Dispatcher.HasShutdownFinished)
                    return;

                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Logging.Logger.Error($"全局热键 UI 回调失败：{ex.Message}");
                }
            }));
        }
        catch (InvalidOperationException)
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public int vkCode;
        public int scanCode;
        public int flags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    private sealed class TriggerSuspension(ScriptHotkeyService owner) : IDisposable
    {
        private ScriptHotkeyService? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.ResumeTriggers();
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public int mouseData;
        public int flags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, Delegate lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
