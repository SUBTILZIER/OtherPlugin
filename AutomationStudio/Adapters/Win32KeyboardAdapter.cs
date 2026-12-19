using System.ComponentModel;
using System.Runtime.InteropServices;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Adapters;

public sealed class Win32KeyboardAdapter : IKeyboardAdapter, IExecutionScopedInputAdapter, IInputRecovery
{
    private readonly PhysicalInputLedger<byte> _keys;

    public Win32KeyboardAdapter() : this(SendKey) { }

    internal Win32KeyboardAdapter(Action<byte, bool> send, Action? delay = null) =>
        _keys = new(send, delay);

    public void ExecuteKey(string key, PressReleaseMode mode)
    {
        byte code = KeyboardKeys.PhysicalKey(key);
        if (code == 0) throw new ArgumentException($"不支持的键盘按键：{key}", nameof(key));
        _keys.Apply(code, mode);
    }

    public void ReleaseAllKeys() => _keys.ReleaseAll();
    void IExecutionScopedInputAdapter.ReleaseExecution(Guid id) => _keys.ReleaseExecution(id);
    void IExecutionScopedInputAdapter.ReleaseAllExecutions() => _keys.ReleaseAll();
    void IInputRecovery.RecoverPendingReleases() => _keys.RecoverPendingReleases();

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
