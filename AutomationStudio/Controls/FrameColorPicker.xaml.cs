using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using TextBox = System.Windows.Controls.TextBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace AutomationStudioWpf.Controls;

public partial class FrameColorPicker : Window
{
    private readonly Color _initial;
    private readonly int _opacity;
    private readonly bool _withOpacity;
    private double _hue, _saturation, _value;
    private bool _sync = true;
    private bool _dragging;

    internal event Action? PreviewChanged;
    internal event Action? Applied;
    internal event Action<bool>? Dismissed;
    internal Color SelectedColor => HsvColor.ToColor(_hue, _saturation, _value);
    internal int FillPercent => (int)Math.Round(Alpha.Value);
    internal bool IsOriginal => SelectedColor == _initial && FillPercent == _opacity;

    internal FrameColorPicker(Color initial, int? opacity, FrameworkElement anchor, FramePickerSettings settings,
        Action savePreferences, MousePickController screenPicker)
    {
        _anchor = anchor;
        _settings = settings;
        _savePreferences = savePreferences;
        _screenPicker = screenPicker;
        Owner = Window.GetWindow(anchor);
        InitializeComponent();
        CommandInput.Attach(this);
        InputMethod.SetIsInputMethodEnabled(Plane, false);
        _withOpacity = opacity.HasValue;
        if (!_withOpacity)
        {
            Title = PickerHeading.Text = "选择颜色";
            BackButton.Visibility = FillHeading.Visibility = Alpha.Visibility = Visibility.Collapsed;
        }
        PopulateSlots();
        Loaded += (_, _) =>
        {
            PlaceWindow();
            Plane.Focus();
        };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(PlaceWindow, System.Windows.Threading.DispatcherPriority.Loaded);
        _initial = initial;
        _opacity = opacity ?? 100;
        Original.Background = new SolidColorBrush(initial);
        Restore();
    }

    private void Restore()
    {
        UseColor(_initial, _opacity);
    }

    private void Refresh(TextBox? source = null)
    {
        _sync = true;
        try
        {
            var color = SelectedColor;
            Hue.Value = _hue;
            HueBase.Background = new SolidColorBrush(HsvColor.ToColor(_hue, 1, 1));
            NewColor.Background = new SolidColorBrush(color);
            Percent.Text = $"{FillPercent}%";
            if (source != HexBox) HexBox.Text = AppThemeService.ToHex(color);
            if (source != RBox) RBox.Text = color.R.ToString(CultureInfo.InvariantCulture);
            if (source != GBox) GBox.Text = color.G.ToString(CultureInfo.InvariantCulture);
            if (source != BBox) BBox.Text = color.B.ToString(CultureInfo.InvariantCulture);
            PositionCursor();
            ErrorText.Visibility = Visibility.Collapsed;
            ApplyButton.IsEnabled = true;
        }
        finally { _sync = false; }
        PreviewChanged?.Invoke();
    }

    private void Channel_Changed(object sender, TextChangedEventArgs e)
    {
        if (_sync) return;
        var box = (TextBox)sender;
        Color color;
        if (box == HexBox)
        {
            if (!FramePaint.TryRgb(HexBox.Text, out color))
            {
                Invalid("请输入六位 HEX 颜色，例如 #EF6046。");
                return;
            }
        }
        else
        {
            static bool Read(TextBox field, out byte value) =>
                byte.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            if (!Read(RBox, out byte r) || !Read(GBox, out byte g) || !Read(BBox, out byte b))
            {
                Invalid("R、G、B 分别填写 0 到 255 的整数。");
                return;
            }
            color = Color.FromRgb(r, g, b);
        }
        HsvColor.FromColor(color, out _hue, out _saturation, out _value);
        Refresh(box);
    }

    private void Invalid(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        ApplyButton.IsEnabled = false;
    }

    private void Hue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sync) return;
        _hue = e.NewValue;
        Refresh();
    }

    private void Alpha_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sync) return;
        Percent.Text = $"{FillPercent}%";
        PreviewChanged?.Invoke();
    }

    private void Plane_Key(object sender, KeyEventArgs e)
    {
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : .01;
        switch (e.Key)
        {
            case Key.Left: _saturation -= step; break;
            case Key.Right: _saturation += step; break;
            case Key.Up: _value += step; break;
            case Key.Down: _value -= step; break;
            default: return;
        }
        _saturation = Math.Clamp(_saturation, 0, 1);
        _value = Math.Clamp(_value, 0, 1);
        Refresh();
        e.Handled = true;
    }

    private void Plane_Down(object sender, MouseButtonEventArgs e)
    {
        Plane.Focus();
        _dragging = Plane.CaptureMouse();
        Pick(e);
    }

    private void Plane_Move(object sender, MouseEventArgs e)
    {
        if (_dragging && e.LeftButton == MouseButtonState.Pressed) Pick(e);
    }

    private void Plane_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        Pick(e);
        Plane.ReleaseMouseCapture();
    }

    private void Plane_CaptureLost(object sender, MouseEventArgs e) => _dragging = false;

    private void Pick(MouseEventArgs e)
    {
        var point = e.GetPosition(Plane);
        _saturation = Math.Clamp(point.X / Math.Max(1, Plane.ActualWidth), 0, 1);
        _value = 1 - Math.Clamp(point.Y / Math.Max(1, Plane.ActualHeight), 0, 1);
        Refresh();
        e.Handled = true;
    }

    private void PositionCursor()
    {
        Canvas.SetLeft(CursorRing, _saturation * Plane.ActualWidth - CursorRing.Width / 2);
        Canvas.SetTop(CursorRing, (1 - _value) * Plane.ActualHeight - CursorRing.Height / 2);
    }

    private void Plane_Resized(object sender, SizeChangedEventArgs e) => PositionCursor();
    private void OnPickerKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBox && CommandInput.ForCapture(e) == Key.I && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) StartPicking();
        }
        else if (e.Key == Key.Escape) Dismissed?.Invoke(false);
        else if (e.Key == Key.Enter && e.OriginalSource is TextBox && ApplyButton.IsEnabled) Applied?.Invoke();
        else return;
        e.Handled = true;
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => Restore();
    private void Back_Click(object sender, RoutedEventArgs e) => Dismissed?.Invoke(true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => Dismissed?.Invoke(false);
    private void Apply_Click(object sender, RoutedEventArgs e) => Applied?.Invoke();
}
