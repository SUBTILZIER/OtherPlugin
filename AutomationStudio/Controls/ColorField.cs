using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Controls;

/// <summary>Shared swatch around the existing literal editor. During preview the
/// actual text binding, graph snapshot and undo stack remain unchanged.</summary>
public sealed class ColorField : ContentControl
{
    public static readonly DependencyProperty PinProperty = DependencyProperty.Register(nameof(Pin),
        typeof(PinViewModel), typeof(ColorField), new PropertyMetadata(null, (d, e) =>
        {
            var field = (ColorField)d;
            field.Detach();
            field.Active = e.NewValue is PinViewModel { Kind: PinKind.Color };
            field.Attach();
        }));
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active),
        typeof(bool), typeof(ColorField), new PropertyMetadata(false));
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact),
        typeof(bool), typeof(ColorField), new PropertyMetadata(false));
    public static readonly DependencyProperty InlineProperty = DependencyProperty.Register(nameof(Inline),
        typeof(bool), typeof(ColorField), new PropertyMetadata(false));

    public PinViewModel? Pin { get => (PinViewModel?)GetValue(PinProperty); set => SetValue(PinProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
    public bool Inline { get => (bool)GetValue(InlineProperty); set => SetValue(InlineProperty, value); }

    private EditorSurfaceControl? _surface;
    private Button? _swatch, _pick;
    private Border? _paint;
    private TextBlock? _code, _channels, _preview;
    private ContentPresenter? _host;
    private TextBox? _editor;
    private Color? _draft;
    private readonly HashSet<INotifyPropertyChanged> _sources = [];
    private FrameColorPicker? _picker;
    internal Color? DisplayColor { get; private set; }

    public ColorField()
    {
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) => { if (IsVisible) Attach(); else Detach(); };
        DataContextChanged += (_, _) => { ClosePicker(); Refresh(); };
    }

    public override void OnApplyTemplate()
    {
        Detach();
        if (_swatch != null) _swatch.Click -= Open;
        if (_pick != null) _pick.Click -= Open;
        base.OnApplyTemplate();
        _swatch = GetTemplateChild("SwatchButton") as Button;
        _pick = GetTemplateChild("PickButton") as Button;
        _paint = GetTemplateChild("Paint") as Border;
        _code = GetTemplateChild("ChipCode") as TextBlock;
        _channels = GetTemplateChild("Channels") as TextBlock;
        _preview = GetTemplateChild("PreviewCode") as TextBlock;
        _host = GetTemplateChild("EditorHost") as ContentPresenter;
        if (_swatch != null) _swatch.Click += Open;
        if (_pick != null) _pick.Click += Open;
        Attach();
    }

    private void Attach()
    {
        if (!Active || !IsLoaded || !IsVisible || _swatch == null) return;
        if (_surface == null)
        {
            for (DependencyObject? parent = this; parent != null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is EditorSurfaceControl view) { _surface = view; break; }
            _surface?.RegisterColorField(this);
        }
        if (_editor == null && Content is TextBox editor)
        {
            _editor = editor;
            editor.TextChanged += TextChanged;
            editor.LostKeyboardFocus += NormalizeRgb;
        }
        Refresh();
    }

    private void Detach()
    {
        ClosePicker();
        if (_editor != null)
        {
            _editor.TextChanged -= TextChanged;
            _editor.LostKeyboardFocus -= NormalizeRgb;
        }
        _editor = null;
        _surface?.UnregisterColorField(this);
        _surface = null;
        Watch(null, null);
    }

    private PinViewModel? _observed, _upstream;
    private void Watch(PinViewModel? pin, PinViewModel? upstream)
    {
        if (_observed == pin && _upstream == upstream) return;
        foreach (var source in _sources) source.PropertyChanged -= SourceChanged;
        _sources.Clear();
        _observed = pin;
        _upstream = upstream;
        foreach (var p in new[] { pin, upstream })
        {
            if (p == null) continue;
            _sources.Add(p);
            _sources.Add(p.Owner);
            if (EditorSurfaceControl.ColorParameter(p) is { } parameter) _sources.Add(parameter);
        }
        foreach (var source in _sources) source.PropertyChanged += SourceChanged;
    }

    private void SourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PinViewModel.HasConnection) or nameof(PinViewModel.RuntimeValue)
            or nameof(PinViewModel.LiteralText) or nameof(ValueToolNodeViewModel.Parsed)
            or nameof(VariableNodeViewModel.Binding) or nameof(GraphParameterDefinition.DefaultValue))
            Refresh();
    }

    private void TextChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void NormalizeRgb(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (!Locked && _editor is { } box && box.Text.Trim().Length == 6 &&
            FramePaint.TryRgb(box.Text, out var rgb))
            box.SetCurrentValue(TextBox.TextProperty, AppThemeService.ToHex(rgb));
    }

    private bool Locked => _surface?.IsExecutionFrozen == true || !IsEnabled ||
        (Pin is { } pin && (_surface == null || _surface.ColorLocked(pin))) ||
        _editor is { IsReadOnly: true } or { IsEnabled: false };

    internal void Refresh()
    {
        if (!Active || !IsLoaded || !IsVisible || _swatch == null || _paint == null) return;
        var pin = Pin;
        var source = pin == null ? null : _surface?.ColorSource(pin);
        Watch(pin, source);
        Color? color = _draft;
        string hint = "";
        if (color == null && pin != null && _surface != null)
            (color, hint) = _surface.ReadColor(pin, source);
        else if (color == null && FramePaint.TryRgb(_editor?.Text, out var parsed)) color = parsed;
        if (pin?.Owner is ValueToolNodeViewModel { NodeKind: NodeKind.BreakColor } split)
        {
            split.FindPin("r")?.SetChannelPreview(color?.R);
            split.FindPin("g")?.SetChannelPreview(color?.G);
            split.FindPin("b")?.SetChannelPreview(color?.B);
        }
        if (DisplayColor != color || _paint.Background == null)
            _paint.Background = color.HasValue ? new SolidColorBrush(color.Value) : System.Windows.Media.Brushes.Transparent;
        DisplayColor = color;
        var hex = color.HasValue ? AppThemeService.ToHex(color.Value) : "—";
        _code!.Text = hex;
        _preview!.Text = hex;
        bool manual = _editor != null && _draft == null && _surface?.DraftColor(pin) == null &&
                      !(pin is { IsInput: true, HasConnection: true });
        _host!.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        _preview.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        string rgb = color is { } c ? $"R {c.R}     G {c.G}     B {c.B}" : "";
        _channels!.Text = hint.Length == 0 ? (color == null ? "请输入 #RRGGBB" : rgb) : $"{hint}   {rgb}".TrimEnd();
        _swatch.ToolTip = $"{hex}   {_channels.Text}" + (Locked ? "" : "   ·   选择颜色");
        _swatch.IsEnabled = !Locked;
        _pick!.IsEnabled = !Locked;
        if (Locked && _picker != null) ClosePicker();
    }

    internal void ClosePicker() => _picker?.Close();
    internal bool Watches(PinViewModel pin) => Pin == pin || _upstream?.Owner == pin.Owner;

    private void Open(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Locked || _picker != null || !IsVisible) return;
        var pin = Pin;
        var view = _surface;
        if (Compact && pin != null && !pin.Owner.IsSelected) view?.SurfaceContext?.SelectNode(pin.Owner);
        if (!IsVisible || Pin != pin || Locked) return;
        var initial = DisplayColor ?? Colors.White;
        var picker = view?.SurfaceContext?.CreateFramePicker(initial, null, this);
        if (picker == null && Window.GetWindow(this) is VariableEditorWindow dialog)
        {
            var owner = dialog.Owner;
            while (owner != null && owner is not MainWindow) owner = owner.Owner;
            var main = owner as MainWindow ?? System.Windows.Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
            picker = main?.CreateFramePicker(initial, null, this);
        }
        if (picker == null) return;
        _picker = picker;
        var editor = _editor;
        var data = DataContext;
        picker.PreviewChanged += () =>
        {
            if (_picker != picker) return;
            _draft = picker.SelectedColor;
            if (pin != null) view?.PreviewColor(pin, _draft);
            else Refresh();
        };
        picker.Dismissed += _ => picker.Close();
        picker.Closed += (_, _) =>
        {
            if (_picker != picker) return;
            _picker = null;
            _draft = null;
            if (pin != null) view?.PreviewColor(pin, null);
            else Refresh();
        };
        picker.Applied += () =>
        {
            var value = picker.SelectedColor;
            picker.Close();
            if (Locked || !IsVisible || Pin != pin || DataContext != data) return;
            if (DisplayColor == value && (_editor == null || _editor.Text.Trim().StartsWith('#'))) return;
            if (pin != null) view?.CommitColor(pin, value);
            else editor?.SetCurrentValue(TextBox.TextProperty, AppThemeService.ToHex(value));
        };
        picker.Show();
        if (sender == _pick) _ = picker.PickScreenAsync();
    }
}
