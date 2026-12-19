using System.ComponentModel;
using System.Runtime.InteropServices;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Adapters;

public sealed class Win32KeyboardAdapter : IKeyboardAdapter, IExecutionScopedInputAdapter
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, HashSet<byte>> _pressedKeysByExecution = [];
    private readonly Dictionary<byte, int> _keyHoldCounts = [];

    public void ExecuteKey(string key, PressReleaseMode mode)
    {
        if (mode != PressReleaseMode.Release)
            RuntimeShutdownGate.ThrowIfShutdownStarted();

        byte vkCode = KeyboardKeys.PhysicalKey(key);
        if (vkCode == 0)
            throw new ArgumentException($"不支持的键盘按键：{key}", nameof(key));

        switch (mode)
        {
            case PressReleaseMode.Click:
                ClickKey(vkCode);
                break;
            case PressReleaseMode.Press:
                PressKey(RuntimeExecutionInputContext.CurrentExecutionId, vkCode);
                break;
            case PressReleaseMode.Release:
                ReleaseKey(RuntimeExecutionInputContext.CurrentExecutionId, vkCode);
                break;
        }
    }

    public void ReleaseAllKeys() => ReleaseAllExecutions();

    void IExecutionScopedInputAdapter.ReleaseExecution(Guid executionId) => ReleaseExecution(executionId);

    void IExecutionScopedInputAdapter.ReleaseAllExecutions() => ReleaseAllExecutions();

    private void ClickKey(byte vkCode)
    {
        lock (_gate)
        {
            RuntimeShutdownGate.ThrowIfShutdownStarted();
            SendKey(vkCode, false);
            Thread.Sleep(50);
            SendKey(vkCode, true);
            if (!RuntimeShutdownGate.IsShutdownStarted && _keyHoldCounts.GetValueOrDefault(vkCode) > 0)
                SendKey(vkCode, false);
        }
    }

    private void PressKey(Guid executionId, byte vkCode)
    {
        lock (_gate)
        {
            RuntimeShutdownGate.ThrowIfShutdownStarted();
            if (!_pressedKeysByExecution.TryGetValue(executionId, out var pressedKeys))
            {
                pressedKeys = [];
                _pressedKeysByExecution[executionId] = pressedKeys;
            }

            if (!pressedKeys.Add(vkCode))
            {
                SendKey(vkCode, false);
                return;
            }

            int holdCount = _keyHoldCounts.GetValueOrDefault(vkCode);
            if (holdCount == 0)
                SendKey(vkCode, false);
            _keyHoldCounts[vkCode] = holdCount + 1;
        }
    }

    private void ReleaseKey(Guid executionId, byte vkCode)
    {
        lock (_gate)
        {
            if (_pressedKeysByExecution.TryGetValue(executionId, out var pressedKeys) && pressedKeys.Remove(vkCode))
            {
                if (pressedKeys.Count == 0)
                    _pressedKeysByExecution.Remove(executionId);
                DecrementHold(vkCode);
                return;
            }

            if (_keyHoldCounts.GetValueOrDefault(vkCode) == 0)
                SendKey(vkCode, true);
        }
    }

    private void ReleaseExecution(Guid executionId)
    {
        lock (_gate)
        {
            if (!_pressedKeysByExecution.Remove(executionId, out var pressedKeys))
                return;

            RuntimeExecutionInputContext.ReleaseEach(pressedKeys, DecrementHold);
        }
    }

    private void ReleaseAllExecutions()
    {
        lock (_gate)
        {
            _pressedKeysByExecution.Clear();
            RuntimeExecutionInputContext.ReleaseEach(_keyHoldCounts.Keys.ToArray(), vkCode =>
            {
                SendKey(vkCode, true);
                _keyHoldCounts.Remove(vkCode);
            });
        }
    }

    private void DecrementHold(byte vkCode)
    {
        int holdCount = _keyHoldCounts.GetValueOrDefault(vkCode);
        if (holdCount <= 1)
        {
            SendKey(vkCode, true);
            _keyHoldCounts.Remove(vkCode);
            return;
        }

        _keyHoldCounts[vkCode] = holdCount - 1;
    }

    private static void SendKey(byte vkCode, bool keyUp)
    {
        uint scanCode = MapVirtualKey(vkCode, 0);
        if (scanCode == 0)
            throw new InvalidOperationException($"当前键盘布局没有按键 0x{vkCode:X2} 的扫描码。");
        uint flags = KEYEVENTF_SCANCODE;
        if (keyUp) flags |= KEYEVENTF_KEYUP;
        if (IsExtendedKey(vkCode)) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT64
        {
            type = INPUT_KEYBOARD,
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = (ushort)scanCode,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = RuntimeExecutionInputContext.OutputTag,
            },
        };
        if (SendInput(1, new[] { input }, Marshal.SizeOf<INPUT64>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput keyboard event failed.");
    }

    // NumPad4 and Left share scan 0x4B: only the navigation key has the E0 prefix.
    // Likewise the keypad decimal point is not Delete and right Ctrl/Alt are not left Ctrl/Alt.
    internal static bool IsExtendedKey(byte vkCode)
    {
        return vkCode switch
        {
            0x25 or 0x26 or 0x27 or 0x28 => true,
            0x2D or 0x2E or 0x24 or 0x23 or 0x21 or 0x22 => true,
            0x5B or 0x5C or 0x5D => true,
            0x6F or 0xA3 or 0xA5 => true,
            _ => false,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT64
    {
        [FieldOffset(0)]
        public uint type;
        [FieldOffset(8)]
        public KEYBDINPUT ki;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT64[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
}
