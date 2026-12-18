using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DrawingPoint = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;

namespace AutomationStudioWpf.Controls;

public partial class FrameColorPicker
{
    private readonly FrameworkElement _anchor;
    private readonly FramePickerSettings _settings;
    private readonly Action _savePreferences;
    private readonly MousePickController _screenPicker;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _picking;
    private Window? _watchOwner;
    private bool _moving;

    // Deactivated also fires during window handoff (Hide / overlay / Show), even
    // after Show has returned. Only explicit input outside the tool, not a focus
    // notification, should discard the color being edited.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _watchOwner = Owner;
        if (_watchOwner is not null)
        {
            _watchOwner.PreviewMouseDown += OwnerPressed;
            _watchOwner.PreviewKeyDown += OwnerKey;
        }
        _anchor.IsVisibleChanged += AnchorChanged;
    }

    private void OwnerPressed(object sender, MouseButtonEventArgs e)
    {
        if (!_picking && IsVisible) Close();
    }

    private void OwnerKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_picking && IsVisible && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void AnchorChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_anchor.IsVisible && !_lifetime.IsCancellationRequested) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_watchOwner is not null)
        {
            _watchOwner.PreviewMouseDown -= OwnerPressed;
            _watchOwner.PreviewKeyDown -= OwnerKey;
            _watchOwner = null;
        }
        _anchor.IsVisibleChanged -= AnchorChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount >= 2)
        {
            _settings.LeftPx = _settings.TopPx = null;
            PlaceWindow();
        }
        else
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            _moving = true;
            try { DragMove(); }
            finally { _moving = false; }
            if (!IsVisible) return;
            var origin = PointToScreen(new System.Windows.Point());
            _settings.LeftPx = (int)Math.Round(origin.X);
            _settings.TopPx = (int)Math.Round(origin.Y);
            PlaceWindow();
        }
        _savePreferences();
    }

    // WPF coordinates are device independent; screen origins and saved positions use physical pixels.
    internal static DrawingPoint ClampOrigin(System.Drawing.Rectangle work, DrawingPoint origin, int width, int height) =>
        new(Math.Clamp(origin.X, work.Left, Math.Max(work.Left, work.Right - width)),
            Math.Clamp(origin.Y, work.Top, Math.Max(work.Top, work.Bottom - height)));

    private void PlaceWindow()
    {
        // A DPI-change notification can be dispatched inside DragMove. Don't snap to the previous screen.
        if (_moving || !IsVisible || !_anchor.IsVisible) return;
        var corner = _anchor.PointToScreen(new System.Windows.Point(_anchor.ActualWidth, _anchor.ActualHeight));
        var fallback = new DrawingPoint((int)corner.X, (int)corner.Y);
        var saved = new DrawingPoint(_settings.LeftPx ?? 0, _settings.TopPx ?? 0);
        var monitor = _settings.LeftPx.HasValue ? Screen.AllScreens.FirstOrDefault(s => s.Bounds.Contains(saved)) : null;
        var work = (monitor ?? Screen.FromPoint(fallback)).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        MaxHeight = Math.Max(180, work.Height / dpi.DpiScaleY - 12);
        UpdateLayout();
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        var origin = monitor is null ? new DrawingPoint(fallback.X - width, fallback.Y + 4) : saved;
        var p = ClampOrigin(work, origin, width, height);
        const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
        SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, p.X, p.Y, 0, 0, noSize | noZOrder | noActivate);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr order, int x, int y, int width, int height, uint flags);

    private void PickScreen_Click(object sender, RoutedEventArgs e) => StartPicking();

    private async void StartPicking() => await PickScreenAsync();

    internal async Task PickScreenAsync(Func<IReadOnlyList<ScreenPixelSampler>>? capture = null)
    {
        if (_picking || _screenPicker.IsActive || !IsVisible || _lifetime.IsCancellationRequested ||
            Owner is not { IsVisible: true } owner) return;
        _picking = true;
        var token = _lifetime.Token;
        try
        {
            // Hand focus back inside the application before hiding the active
            // tool window. Otherwise Windows can activate an unrelated window and
            // deliver Application.Deactivated after the new overlay subscribed.
            if (IsActive) owner.Activate();
            Hide();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (token.IsCancellationRequested || !owner.IsVisible || !_anchor.IsVisible) return;
            var sample = await _screenPicker.PickColorAsync(token, capture);
            if (sample is { } pixel && !token.IsCancellationRequested)
                UseColor(Color.FromRgb(pixel.R, pixel.G, pixel.B), FillPercent);
        }
        finally
        {
            try
            {
                if (!token.IsCancellationRequested && !Dispatcher.HasShutdownStarted)
                {
                    // Closing the overlay posts focus changes. Process them while
                    // dismissal is still suspended, then recheck the original owner.
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (!token.IsCancellationRequested && !Dispatcher.HasShutdownStarted)
                    {
                        if (owner.IsVisible && _anchor.IsVisible)
                        {
                            Show();
                            if (IsVisible && Activate()) Plane.Focus();
                        }
                        else Close();
                    }
                }
            }
            finally { _picking = false; }
        }
    }

    private void UseColor(Color color, int fill)
    {
        _sync = true;
        Alpha.Value = _withOpacity ? fill : 100;
        HsvColor.FromColor(color, out _hue, out _saturation, out _value);
        Refresh();
    }

    private void PopulateSlots()
    {
        Slots.Children.Clear();
        for (int i = 0; i < FramePickerSettings.SlotCount; i++)
        {
            int index = i;
            var button = new Button
            {
                Height = 36, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(2),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            if (_settings.Slots[i] is { } slot && FramePaint.TryRgb(slot.Hex, out var color))
            {
                var brush = new SolidColorBrush(color);
                button.Content = new Border { Background = brush, CornerRadius = new CornerRadius(4) };
                button.ToolTip = $"{slot.Hex}  ·  RGB({color.R}, {color.G}, {color.B})" + (_withOpacity ? $"  ·  填充 {slot.FillPercent}%" : "");
                button.Click += (_, _) => UseColor(color, slot.FillPercent);
                var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenuStyle") };
                var replace = new MenuItem { Header = "用当前颜色替换" };
                replace.Click += (_, _) => SaveSlot(index, false);
                var clear = new MenuItem { Header = "清空槽位" };
                clear.Click += (_, _) => SaveSlot(index, true);
                menu.Items.Add(replace);
                menu.Items.Add(clear);
                button.ContextMenu = menu;
            }
            else
            {
                button.Content = new TextBlock
                {
                    Text = "+", FontSize = 18, HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                button.ToolTip = _withOpacity ? "保存当前颜色和填充不透明度" : "保存当前颜色";
                button.Click += (_, _) => SaveSlot(index, false);
            }
            AutomationProperties.SetName(button, $"常用颜色 {i+1} · {button.ToolTip}");
            Slots.Children.Add(button);
        }
    }

    private void SaveSlot(int index, bool clear)
    {
        if (!clear && !ApplyButton.IsEnabled) return;
        // A node edits RGB only. Preserve an existing frame's fill in shared slots.
        int fill = _withOpacity ? FillPercent : _settings.Slots[index]?.FillPercent ?? 10;
        _settings.Slots[index] = clear ? null : new FrameSwatch(AppThemeService.ToHex(SelectedColor), fill);
        _savePreferences();
        PopulateSlots();
    }
}
