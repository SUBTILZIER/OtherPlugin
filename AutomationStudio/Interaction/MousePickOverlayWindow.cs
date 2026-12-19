using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using Rectangle = System.Drawing.Rectangle;
using WpfImage = System.Windows.Controls.Image;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;

namespace AutomationStudioWpf.Interaction;

/// <summary>One opaque, hit-testable surface per physical monitor. Except for
/// holding Space the source is immutable; the cursor never samples the UI.</summary>
internal sealed class MousePickOverlayWindow : Window
{
    private static readonly SolidColorBrush BackgroundBrush = FrozenBrush(16, 20, 27, 246);
    private static readonly SolidColorBrush Accent = FrozenBrush(92, 178, 255);
    private static readonly SolidColorBrush TextBrush = FrozenBrush(232, 237, 245);
    private static readonly SolidColorBrush Muted = FrozenBrush(180, 193, 210);

    private readonly TextBlock _coordinate = new() { Foreground = TextBrush, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _color = new() { Foreground = TextBrush, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _values = new() { Foreground = Muted, FontSize = 11, LineHeight = 17 };
    private readonly TextBlock _caption = new() { Foreground = Accent, FontSize = 12 };
    private readonly Border _swatch = new() { Width = 21, Height = 14, BorderBrush = Muted,
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Border _selection = new() { IsHitTestVisible = false, BorderBrush = Accent,
        BorderThickness = new Thickness(1.5), Visibility = Visibility.Hidden };
    private readonly Canvas _layer = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Canvas _markers = new() { IsHitTestVisible = false };
    private readonly WpfImage _image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly ImageBrush _magnifier = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private readonly Border _focusPixel = new() { BorderThickness = new Thickness(1.5), BorderBrush = Brushes.White,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly UIElement _tip;
    private readonly MousePickController _controller;
    private MousePickChoicePanel? _choice;
    internal ScreenPixelSampler Frame { get; private set; }

    internal MousePickOverlayWindow(Window owner, ScreenPixelSampler frame, MousePickController controller)
    {
        Frame = frame;
        _controller = controller;
        Owner = owner;
        Title = "冻结拾取";
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Width = Height = 1;
        Cursor = Cursors.Cross;
        _image.Source = _magnifier.ImageSource = frame.Image;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        _tip = CreateTip();
        _tip.IsHitTestVisible = false;
        _tip.Visibility = Visibility.Hidden;
        _layer.Children.Add(_selection);
        _layer.Children.Add(_markers);
        _layer.Children.Add(_tip);
        Content = new Grid { Children = { _image, _layer } };

        MouseMove += (_, _) => RefreshPointer();
        MouseLeave += (_, _) => HideTip();
        PreviewMouseWheel += (_, e) => { _controller.ZoomBy(e.Delta); e.Handled = true; };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_controller.Choosing) return;
            e.Handled = true;
            if (!_controller.IsBox) return;
            var p = System.Windows.Forms.Cursor.Position;
            _controller.BeginBox(p.X, p.Y);
            CaptureMouse();
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_controller.Choosing) return;
            e.Handled = true;
            if (IsMouseCaptured) ReleaseMouseCapture();
            var cursor = System.Windows.Forms.Cursor.Position;
            PickAt(cursor.X, cursor.Y);
        };
        PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            _controller.Stop("已退出鼠标拾取。");
        };
        CommandInput.Attach(this);
        PreviewKeyDown += (_, e) => e.Handled = _controller.HandleKey(CommandInput.ForCapture(e), e.IsRepeat);
        PreviewKeyUp += (_, e) => { if (CommandInput.ForCapture(e) == Key.Space && _controller.IsLive) _controller.FreezeAgain(); };
        Closed += (_, _) => _controller.SurfaceClosed(this);
    }

    internal void ShowFrozen()
    {
        PlaceAndShow(this);
        RefreshPointer();
    }

    internal Window CreateLiveGuard(Window owner)
    {
        var window = new Window
        {
            Owner = owner, Title = "松开空格重新冻结", ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
            ResizeMode = ResizeMode.NoResize, Topmost = true, Width = 1, Height = 1,
            AllowsTransparency = true, Background = FrozenBrush(0, 0, 0, 1), Cursor = Cursors.Cross,
        };
        CommandInput.Attach(window);
        try { PlaceAndShow(window); return window; }
        catch { window.Close(); throw; }
    }

    internal void ReplaceFrame(ScreenPixelSampler frame)
    {
        Frame = frame;
        _image.Source = _magnifier.ImageSource = frame.Image;
        HideTip();
        PlaceAndShow(this);
    }

    private void PlaceAndShow(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        const uint noActivate = 0x0010, noOwnerZOrder = 0x0200;
        var b = Frame.Bounds;
        void Place()
        {
            if (!SetWindowPos(handle, new IntPtr(-1), b.Left, b.Top, b.Width, b.Height, noActivate | noOwnerZOrder))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        Place();
        window.Show();
        Place();
        window.UpdateLayout();
    }

    internal void RefreshPointer()
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        PreviewAt(cursor.X, cursor.Y);
    }

    internal void PreviewAt(int x, int y) => _controller.Move(x, y);
    internal void PickAt(int x, int y) => _controller.Select(x, y);

    internal void RenderPointer(int x, int y)
    {
        if (!IsVisible) return;
        if (_controller.Region is { } r && r.IntersectsWith(Frame.Bounds))
        {
            var a = PointFromScreen(new Point(r.Left, r.Top));
            var b = PointFromScreen(new Point(r.Right, r.Bottom));
            Canvas.SetLeft(_selection, a.X);
            Canvas.SetTop(_selection, a.Y);
            _selection.Width = Math.Max(1, b.X - a.X);
            _selection.Height = Math.Max(1, b.Y - a.Y);
            _selection.Visibility = Visibility.Visible;
        }
        else _selection.Visibility = Visibility.Hidden;
        if (!Frame.Bounds.Contains(x, y)) { HideTip(); return; }

        var s = Frame.SampleAt(x, y);
        int zoom = _controller.Zoom;
        _magnifier.Viewbox = new Rect(x - Frame.Bounds.Left - zoom / 2, y - Frame.Bounds.Top - zoom / 2, zoom, zoom);
        _focusPixel.Width = _focusPixel.Height = 90d / zoom;
        _focusPixel.BorderBrush = s.R * 3 + s.G * 6 + s.B > 1400 ? Brushes.Black : Brushes.White;
        _coordinate.Text = $"X {x}   Y {y}";
        _caption.Text = _controller.Region is { } rect
            ? $"{_controller.WindowAtPointer?.Name}  {rect.Width} × {rect.Height} px".Trim()
            : _controller.Instruction;
        _swatch.Background = new SolidColorBrush(WpfColor.FromRgb(s.R, s.G, s.B));
        _color.Text = s.HexText;
        _values.Text = $"{s.RgbText}\n{s.HsvText}";
        _tip.Visibility = Visibility.Visible;
        PositionNear(_tip, s);
    }

    internal void UpdateMarkers()
    {
        _markers.Children.Clear();
        int index = 0;
        foreach (var p in _controller.Points)
        {
            index++;
            if (!Frame.Bounds.Contains(p.X, p.Y)) continue;
            var pos = PointFromScreen(new Point(p.X, p.Y));
            var item = new Border
            {
                Background = BackgroundBrush, BorderBrush = Accent, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(6, 3, 6, 3),
                Child = new TextBlock { Foreground = TextBrush, Text = index.ToString(), FontSize = 11 },
            };
            Canvas.SetLeft(item, pos.X - 10);
            Canvas.SetTop(item, pos.Y - 10);
            _markers.Children.Add(item);
        }
    }

    internal void HideTip() => _tip.Visibility = Visibility.Hidden;

    internal void ShowChoice(ScreenPickSample sample)
    {
        _controller.BeginChoice(this);
        Cursor = Cursors.Arrow;
        _choice = new MousePickChoicePanel(sample, result => _controller.CompleteChoice(this, sample, result));
        _layer.Children.Add(_choice);
        PositionNear(_choice, sample);
    }

    internal void DismissChoice()
    {
        if (_choice is null) return;
        _layer.Children.Remove(_choice);
        _choice = null;
        Cursor = Cursors.Cross;
    }

    private void PositionNear(UIElement element, ScreenPickSample sample)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var point = PointFromScreen(new Point(sample.X, sample.Y));
        var size = element.DesiredSize;
        Canvas.SetLeft(element, Offset(point.X, size.Width, ActualWidth));
        Canvas.SetTop(element, Offset(point.Y, size.Height, ActualHeight));
    }

    private static double Offset(double coordinate, double size, double available)
    {
        const double gap = 18;
        double position = coordinate + gap + size <= available - 4 ? coordinate + gap : coordinate - gap - size;
        return Math.Clamp(position, 4, Math.Max(4, available - size - 4));
    }

    private UIElement CreateTip()
    {
        var root = new Border
        {
            Background = BackgroundBrush, BorderBrush = Accent, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
        };
        var panel = new StackPanel();
        panel.Children.Add(_caption);
        var magnified = new Grid { Width = 90, Height = 90, Background = _magnifier, ClipToBounds = true };
        RenderOptions.SetBitmapScalingMode(magnified, BitmapScalingMode.NearestNeighbor);
        foreach (bool horizontal in new[] { true, false })
            magnified.Children.Add(new Border { Background = FrozenBrush(110, 191, 255, 160),
                Width = horizontal ? 90 : 1, Height = horizontal ? 1 : 90 });
        magnified.Children.Add(_focusPixel);
        var detail = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 6) };
        detail.Children.Add(new Border { Background = Brushes.Black, Child = magnified });
        var right = new StackPanel { Margin = new Thickness(10, 1, 1, 0) };
        right.Children.Add(_coordinate);
        var colors = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
        colors.Children.Add(_swatch);
        colors.Children.Add(_color);
        right.Children.Add(colors);
        right.Children.Add(_values);
        detail.Children.Add(right);
        panel.Children.Add(detail);
        panel.Children.Add(new TextBlock
        {
            Text = "方向键微调 · 滚轮缩放 · Enter 确认\n按住空格预览 · 松开冻结 · 右键退出",
            Foreground = Muted, FontSize = 11, LineHeight = 17,
        });
        root.Child = panel;
        return root;
    }

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(WpfColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr order, int x, int y, int width, int height, uint flags);
}
