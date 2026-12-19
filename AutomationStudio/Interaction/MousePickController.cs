using System.Windows;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using Key = System.Windows.Input.Key;
using System.Windows.Forms;
using Microsoft.Win32;
using AutomationStudioWpf.Logging;
using WpfApplication = System.Windows.Application;

namespace AutomationStudioWpf.Interaction;

internal sealed class MousePickController : IDisposable
{
    private readonly Window _owner;
    private readonly Action<string> _setStatus;
    private readonly Func<IDisposable> _suspendTriggers;
    private readonly Func<string, bool> _copy;
    private readonly List<MousePickOverlayWindow> _surfaces = [];
    private MousePickOverlayWindow? _choiceOwner;
    private IDisposable? _suspension;
    private volatile bool _disposed;
    private readonly List<ScreenPickSample> _points = [];
    private IReadOnlyList<PickWindowInfo> _windows = [];
    private Func<IReadOnlyList<ScreenPixelSampler>>? _capture;
    private Action<ScreenSelection>? _onPicked;
    private TaskCompletionSource<ScreenPickSample?>? _colorRequest;
    private Point? _anchor;
    private Point? _pointer;
    private int _zoom = 9;
    private readonly List<Window> _guards = [];
    internal PickPurpose Purpose { get; private set; }
    internal bool IsBox => Purpose is PickPurpose.Region or PickPurpose.Template;
    internal bool IsLive => _guards.Count != 0;
    internal IReadOnlyList<ScreenPickSample> Points => _points;
    internal int Zoom => _zoom;
    internal Rectangle? Region { get; private set; }
    internal PickWindowInfo? WindowAtPointer { get; private set; }

    internal MousePickController(Window owner, Action<string> setStatus, Func<IDisposable> suspendTriggers,
        Func<string, bool>? copy = null)
    {
        _owner = owner;
        _setStatus = setStatus;
        _suspendTriggers = suspendTriggers;
        _copy = copy ?? ClipboardHelper.TrySetText;
    }

    public bool IsActive { get; private set; }
    internal bool Choosing => _choiceOwner is not null;

    public void Toggle()
    {
        if (IsActive) Stop("已退出鼠标拾取。");
        else Start();
    }

    public void Start() => Start(PickPurpose.Copy, null);

    internal void Start(Func<IReadOnlyList<ScreenPixelSampler>> capture) => Start(PickPurpose.Copy, null, capture);

    // A floating editor must reappear after both a selection and every cancellation path.
    internal async Task<ScreenPickSample?> PickColorAsync(CancellationToken token,
        Func<IReadOnlyList<ScreenPixelSampler>>? capture = null)
    {
        if (token.IsCancellationRequested || IsActive || _disposed || _owner.Dispatcher.HasShutdownStarted)
            return null;
        var request = new TaskCompletionSource<ScreenPickSample?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _colorRequest = request;
        using var registration = token.Register(() => _owner.Dispatcher.InvokeAsync(() =>
        {
            if (_colorRequest == request) Stop();
        }));
        Start(PickPurpose.Color, null, capture);
        return await request.Task;
    }

    internal void Start(PickPurpose purpose, Action<ScreenSelection>? onPicked,
        Func<IReadOnlyList<ScreenPixelSampler>>? capture = null)
    {
        if (IsActive || _disposed || _owner.Dispatcher.HasShutdownStarted) return;
        try
        {
            ImageHitMarker.Clear(_owner);
            _suspension = _suspendTriggers();
            Purpose = purpose;
            _onPicked = onPicked;
            _capture = capture ?? (() => Screen.AllScreens.Select(screen => ScreenPixelSampler.Capture(screen.Bounds)).ToArray());
            if (purpose == PickPurpose.Window) _windows = PickWindowInfo.Snapshot();
            // Take every snapshot before presenting anything. No tooltip or dialog
            // can become part of the frozen image, including on a second monitor.
            if (_colorRequest is not null && capture is null) DwmFlush();
            var frames = _capture();
            if (frames.Count == 0) throw new InvalidOperationException("未找到可拾取的屏幕。");
            foreach (var frame in frames)
                _surfaces.Add(new MousePickOverlayWindow(_owner, frame, this));

            IsActive = true;
            SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
            WpfApplication.Current.Deactivated += ApplicationDeactivated;
            _owner.IsVisibleChanged += OwnerVisibilityChanged;
            foreach (var surface in _surfaces)
                surface.ShowFrozen();

            var cursor = System.Windows.Forms.Cursor.Position;
            int current = 0;
            for (int i = 0; i < frames.Count; i++)
                if (frames[i].Bounds.Contains(cursor)) current = i;
            if (WpfApplication.Current.Windows.OfType<Window>().Any(w => w.IsActive)) _surfaces[current].Activate();
            _setStatus($"画面已冻结：{Instruction}，右键或 Esc 退出。");
        }
        catch (Exception ex)
        {
            Stop();
            Logger.Error($"冻结画面失败：{ex.Message}");
            _setStatus("冻结画面失败，已退出拾取。");
        }
    }

    internal string Instruction => Purpose switch
    {
        PickPurpose.Region => "拖动框选识别区域",
        PickPurpose.Template => "拖动框选目标图片",
        PickPurpose.Window => "单击选择窗口",
        PickPurpose.Multiple => $"单击加点 ({_points.Count}) · 退格撤回 · Enter 完成",
        PickPurpose.Position => "单击回填坐标",
        PickPurpose.Color => "单击取色",
        _ => "单击复制坐标或颜色",
    };

    internal void Move(int x, int y)
    {
        if (!IsActive || Choosing || IsLive) return;
        _pointer = new Point(x, y);
        if (_anchor is { } a)
            Region = ScreenSelection.Inclusive(a.X, a.Y, x, y);
        else if (Purpose == PickPurpose.Window)
        {
            WindowAtPointer = _windows.FirstOrDefault(w => w.Bounds.Contains(x, y));
            Region = WindowAtPointer?.Bounds;
        }
        foreach (var s in _surfaces) s.RenderPointer(x, y);
    }

    internal void BeginBox(int x, int y)
    {
        if (!IsActive || !IsBox || IsLive || Choosing) return;
        _anchor = new Point(x, y);
        Move(x, y);
    }

    internal void Select(int x, int y)
    {
        if (!IsActive || Choosing || IsLive) return;
        Move(x, y);
        var surface = _surfaces.FirstOrDefault(s => s.Frame.Bounds.Contains(x, y));
        if (surface is null) { ResetBox(); return; }
        var sample = surface.Frame.SampleAt(x, y);
        if (Purpose == PickPurpose.Copy)
        {
            surface.ShowChoice(sample);
            return;
        }
        if (Purpose == PickPurpose.Multiple)
        {
            if (_points.Count < 256) _points.Add(sample);
            foreach (var s in _surfaces) s.UpdateMarkers();
            Move(x, y);
            return;
        }
        if (IsBox && _anchor is null) { BeginBox(x, y); return; }
        if (Purpose == PickPurpose.Window && WindowAtPointer is null) return;
        Rectangle area = Region ?? new Rectangle(x, y, 1, 1);
        try
        {
            var png = Purpose == PickPurpose.Template
                ? ScreenSelection.EncodeCrop(_surfaces.Select(s => s.Frame), area) : null;
            Finish(new(sample, area, png, WindowAtPointer?.Name));
        }
        catch (Exception ex) { Stop($"框选失败：{ex.Message}"); }
    }

    private void ResetBox()
    {
        _anchor = null;
        Region = null;
        if (_pointer is { } p) Move(p.X, p.Y);
    }

    private void Finish(ScreenSelection selection)
    {
        var onPicked = _onPicked;
        StopCore(null, selection.Sample);
        try { onPicked?.Invoke(selection); }
        catch (Exception ex)
        {
            Logger.Warn($"拾取回填失败：{ex.Message}");
            _setStatus($"拾取回填失败：{ex.Message}");
        }
    }

    internal void ZoomBy(int delta)
    {
        _zoom = Math.Clamp(_zoom + (delta > 0 ? -2 : 2), 5, 21);
        if (_pointer is { } p) Move(p.X, p.Y);
    }

    internal bool HandleKey(Key key, bool repeat = false)
    {
        if (!IsActive) return false;
        if (key == Key.Escape)
        {
            if (Choosing) CancelChoice(); else Stop("已退出鼠标拾取。");
            return true;
        }
        if (Choosing) return false;
        if (IsLive) return true;
        if (key == Key.Space && !repeat && _anchor is null) { BeginLive(); return true; }
        if (key == Key.Back && _points.Count > 0)
        {
            _points.RemoveAt(_points.Count - 1);
            foreach (var s in _surfaces) s.UpdateMarkers();
            if (_pointer is { } last) Move(last.X, last.Y);
            return true;
        }
        var p = _pointer ?? System.Windows.Forms.Cursor.Position;
        if (key == Key.Enter && !repeat)
        {
            if (Purpose == PickPurpose.Multiple && _points.Count > 0)
                Finish(new(_points[^1], Rectangle.Empty, Points: _points.ToArray()));
            else Select(p.X, p.Y);
        }
        else if (key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            int delta = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            int x = p.X + (key == Key.Left ? -delta : key == Key.Right ? delta : 0);
            int y = p.Y + (key == Key.Up ? -delta : key == Key.Down ? delta : 0);
            if (_surfaces.Any(s => s.Frame.Bounds.Contains(x, y))) Move(x, y);
        }
        return true;
    }

    // Holding Space reveals the live desktop. Separate layered input shields
    // keep buttons underneath inert even as the opaque windows are hidden.
    private void BeginLive()
    {
        try
        {
            bool active = _owner.IsActive || _surfaces.Any(s => s.IsActive);
            foreach (var surface in _surfaces)
            {
                var guard = surface.CreateLiveGuard(_owner);
                _guards.Add(guard);
                guard.PreviewKeyDown += (_, e) => e.Handled = HandleKey(CommandInput.ForCapture(e), e.IsRepeat);
                guard.PreviewKeyUp += (_, e) => { if (CommandInput.ForCapture(e) == Key.Space) { e.Handled = true; FreezeAgain(); } };
                guard.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; Stop("已退出鼠标拾取。"); };
                guard.Closed += (_, _) => { if (IsActive && _guards.Contains(guard)) Stop(); };
            }
            if (active) _guards[0].Activate();
            foreach (var s in _surfaces) s.Hide();
        }
        catch (Exception ex) { Stop($"切换实时预览失败：{ex.Message}"); }
    }

    internal void FreezeAgain()
    {
        if (!IsLive || !IsActive || _capture is null) return;
        try
        {
            DwmFlush();
            var frames = _capture();
            if (frames.Count != _surfaces.Count ||
                frames.Where((f, i) => f.Bounds != _surfaces[i].Frame.Bounds).Any())
            {
                Stop("屏幕布局已变化，请重新拾取。");
                return;
            }
            if (Purpose == PickPurpose.Window)
                _windows = PickWindowInfo.Snapshot(_guards.Select(g => new System.Windows.Interop.WindowInteropHelper(g).Handle).ToHashSet());
            bool active = _guards.Any(g => g.IsActive) || _owner.IsActive;
            for (int i = 0; i < frames.Count; i++) _surfaces[i].ReplaceFrame(frames[i]);
            if (active) _surfaces[0].Activate();
            CloseGuards();
            _surfaces[0].RefreshPointer();
        }
        catch (Exception ex) { Stop($"刷新画面失败：{ex.Message}"); }
    }

    private void CloseGuards()
    {
        var guards = _guards.ToArray();
        _guards.Clear();
        foreach (var guard in guards) guard.Close();
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    internal void BeginChoice(MousePickOverlayWindow surface)
    {
        _choiceOwner = surface;
        foreach (var other in _surfaces) other.HideTip();
    }

    internal void CompleteChoice(MousePickOverlayWindow surface, ScreenPickSample sample, MessageBoxResult result)
    {
        if (!IsActive || !ReferenceEquals(_choiceOwner, surface)) return;
        if (result is not (MessageBoxResult.Yes or MessageBoxResult.No))
        {
            CancelChoice();
            return;
        }

        string text = result == MessageBoxResult.Yes ? sample.CoordinateText : sample.HexText;
        try
        {
            if (_copy(text))
            {
                Stop($"已复制{(result == MessageBoxResult.Yes ? "坐标" : "颜色")}：{text}");
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"拾取复制失败：{ex.Message}");
        }
        Stop("剪贴板写入失败，请重试。");
    }

    internal void CancelChoice()
    {
        _choiceOwner?.DismissChoice();
        _choiceOwner = null;
        if (_surfaces.Count > 0) _surfaces[0].RefreshPointer();
    }

    internal void SurfaceClosed(MousePickOverlayWindow surface)
    {
        if (IsActive && _surfaces.Remove(surface)) Stop("已退出鼠标拾取。");
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || _owner.Dispatcher.HasShutdownStarted) return;
        _owner.Dispatcher.InvokeAsync(() => Stop("屏幕布局已变化，请重新拾取。"));
    }

    private void OwnerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_owner.IsVisible) Stop();
    }

    private void ApplicationDeactivated(object? sender, EventArgs e) => Stop("已退出鼠标拾取。");

    public void Stop(string? status = null) => StopCore(status, null);

    private void StopCore(string? status, ScreenPickSample? sample)
    {
        var request = _colorRequest;
        _colorRequest = null;
        try { ReleaseOverlays(); }
        finally
        {
            // Never resume the floating editor before all overlays have gone.
            // Even an exception during cleanup must release the waiting task.
            request?.TrySetResult(sample);
        }
        if (!string.IsNullOrWhiteSpace(status)) _setStatus(status);
    }

    private void ReleaseOverlays()
    {
        if (!IsActive && _surfaces.Count == 0 && _suspension is null) return;
        IsActive = false;
        _choiceOwner = null;
        _capture = null;
        _pointer = _anchor = null;
        _onPicked = null;
        _windows = [];
        WindowAtPointer = null;
        Region = null;
        _points.Clear();
        SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
        if (WpfApplication.Current is { } app) app.Deactivated -= ApplicationDeactivated;
        _owner.IsVisibleChanged -= OwnerVisibilityChanged;
        try
        {
            CloseGuards();
            foreach (var surface in _surfaces)
            {
                try { surface.Close(); }
                catch (InvalidOperationException ex) { Logger.Warn($"关闭拾取画面失败：{ex.Message}"); }
            }
        }
        finally
        {
            _surfaces.Clear();
            var suspension = _suspension;
            _suspension = null;
            suspension?.Dispose();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }

    internal void EmergencyStopWithoutUi()
    {
        _disposed = true;
        if (!_owner.Dispatcher.HasShutdownStarted)
            _owner.Dispatcher.InvokeAsync(() => Stop());
    }
}
