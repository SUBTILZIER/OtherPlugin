using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using MouseButton = AutomationStudioWpf.Graph.MouseButton;

namespace AutomationStudioWpf.Adapters;

public sealed class Win32MouseAdapter : IMouseAdapter, IExecutionScopedInputAdapter, IInputRecovery
{
    private readonly PhysicalInputLedger<MouseButton> _buttons;
    private readonly Action<Point> _move;
    private readonly Action<int> _scroll;

    public Win32MouseAdapter() : this(SendButton, MoveCursor,
        delta => SendMouseInput(MOUSEEVENTF_WHEEL, unchecked((uint)delta))) { }

    internal Win32MouseAdapter(Action<MouseButton, bool> send, Action<Point> move,
        Action<int> scroll, Action? delay = null)
    {
        _buttons = new(send, delay);
        _move = move;
        _scroll = scroll;
    }

    public void MoveTo(Point point)
    {
        RuntimeShutdownGate.ThrowIfShutdownStarted();
        _buttons.RecoverPendingReleases();
        _move(point);
    }

    private static void MoveCursor(Point point)
    {
        if (!SetCursorPos(point.X, point.Y))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCursorPos failed.");
        // Windows can report success while clipping an off-screen or
        // constrained cursor. Never send the button at the clipped point.
        if (!GetCursorPos(out POINT actual) || actual.X != point.X || actual.Y != point.Y)
            throw new InvalidOperationException($"鼠标未到达目标 ({point.X},{point.Y})，已停止后续操作。");
    }

    public void ExecuteButton(MouseButton button, PressReleaseMode mode) => _buttons.Apply(button, mode);

    public Point GetPosition()
    {
        if (!TryGetPosition(out Point point))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetCursorPos failed.");
        return point;
    }

    public bool TryGetPosition(out Point point)
    {
        if (GetCursorPos(out POINT nativePoint))
        {
            point = new Point(nativePoint.X, nativePoint.Y);
            return true;
        }
        point = default;
        return false;
    }

    public void ScrollOnce(ScrollWheelAction action, int speed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RuntimeShutdownGate.ThrowIfShutdownStarted();
        int delta = action == ScrollWheelAction.ScrollForward ? speed : -speed;
        _buttons.RecoverPendingReleases();
        _scroll(delta);
    }

    public void ExecuteScroll(ScrollWheelAction action, int speed, int intervalMs, int durationMs, CancellationToken ct)
    {
        if (action != ScrollWheelAction.Release)
            RuntimeShutdownGate.ThrowIfShutdownStarted();

        switch (action)
        {
            case ScrollWheelAction.Press:
                ExecuteButton(MouseButton.Middle, PressReleaseMode.Press);
                break;
            case ScrollWheelAction.Release:
                ExecuteButton(MouseButton.Middle, PressReleaseMode.Release);
                break;
            case ScrollWheelAction.ScrollForward:
            case ScrollWheelAction.ScrollBackward:
            {
                if (durationMs < 0) throw new ArgumentOutOfRangeException(nameof(durationMs));
                if (intervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(intervalMs));
                var deadline = new WaitDeadline(durationMs);
                while (!deadline.Expired)
                {
                    ScrollOnce(action, speed, ct);
                    int slice = deadline.Slice(intervalMs);
                    if (slice <= 0) break;
                    CancellationWait.WaitOrThrow(slice, ct);
                }
                break;
            }
        }
    }

    void IExecutionScopedInputAdapter.ReleaseExecution(Guid id) => _buttons.ReleaseExecution(id);
    void IExecutionScopedInputAdapter.ReleaseAllExecutions() => _buttons.ReleaseAll();
    void IInputRecovery.RecoverPendingReleases() => _buttons.RecoverPendingReleases();

    private static void SendButton(MouseButton button, bool up)
    {
        var (downFlag, upFlag, data) = GetMouseEventFlags(button);
        SendMouseInput(up ? upFlag : downFlag, data);
    }

    private static (uint downFlag, uint upFlag, uint xButtonData) GetMouseEventFlags(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0),
            MouseButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 0),
            MouseButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 0),
            MouseButton.XButton1 => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, XBUTTON1),
            MouseButton.XButton2 => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, XBUTTON2),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0),
        };
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private static void SendMouseInput(uint flags, uint data)
    {
        var input = new INPUT64
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT
            {
                dx = 0,
                dy = 0,
                mouseData = data,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = RuntimeExecutionInputContext.OutputTag,
            },
        };
        if (SendInput(1, new[] { input }, Marshal.SizeOf<INPUT64>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput mouse event failed.");
    }

    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint XBUTTON1 = 0x0001;
    private const uint XBUTTON2 = 0x0002;
    private const uint INPUT_MOUSE = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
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
        public MOUSEINPUT mi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT64[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }
}
