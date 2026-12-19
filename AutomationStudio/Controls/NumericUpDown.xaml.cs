using System.Globalization;
using AutomationStudioWpf.Interaction;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf.Controls;

public partial class NumericUpDown : WpfUserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(NumericUpDown), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(NumericUpDown), new PropertyMetadata(double.MinValue));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(NumericUpDown), new PropertyMetadata(double.MaxValue));
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(nameof(Step), typeof(double), typeof(NumericUpDown), new PropertyMetadata(1d));
    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(nameof(Format), typeof(string), typeof(NumericUpDown), new PropertyMetadata("G", OnValueChanged));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(NumericUpDown), new PropertyMetadata(string.Empty));
    public static readonly DependencyProperty IsValidProperty = DependencyProperty.Register(nameof(IsValid), typeof(bool), typeof(NumericUpDown), new PropertyMetadata(true));
    public static readonly DependencyProperty ErrorMessageProperty = DependencyProperty.Register(nameof(ErrorMessage), typeof(string), typeof(NumericUpDown), new PropertyMetadata(string.Empty));
    public double Value { get=>(double)GetValue(ValueProperty); set=>SetValue(ValueProperty,value); }
    public double Minimum { get=>(double)GetValue(MinimumProperty); set=>SetValue(MinimumProperty,value); }
    public double Maximum { get=>(double)GetValue(MaximumProperty); set=>SetValue(MaximumProperty,value); }
    public double Step { get=>(double)GetValue(StepProperty); set=>SetValue(StepProperty,value); }
    public string Format { get=>(string)GetValue(FormatProperty); set=>SetValue(FormatProperty,value); }
    public string Unit { get=>(string)GetValue(UnitProperty); set=>SetValue(UnitProperty,value); }
    public bool IsValid { get=>(bool)GetValue(IsValidProperty); private set=>SetValue(IsValidProperty, value); }
    public string ErrorMessage { get=>(string)GetValue(ErrorMessageProperty); private set=>SetValue(ErrorMessageProperty, value); }
    public static readonly DependencyProperty IntegerOnlyProperty =
        DependencyProperty.Register(nameof(IntegerOnly), typeof(bool), typeof(NumericUpDown), new PropertyMetadata(false));

    public bool IntegerOnly
    {
        get => (bool)GetValue(IntegerOnlyProperty);
        set => SetValue(IntegerOnlyProperty, value);
    }

    internal event Action<double>? ValueCommitted;
    private bool _refreshing;
    internal bool HasPendingInput { get; private set; }
    public NumericUpDown()
    {
        InitializeComponent();
        RefreshText();
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is NumericUpDown { Input: not null } editor) editor.RefreshText();
    }

    private void RefreshText()
    {
        _refreshing = true;
        try
        {
            HasPendingInput = false;
            Input.Text = Format == "Float" ? Graph.NumberText.Float(Value, culture: CultureInfo.CurrentCulture)
                : Value.ToString(Format, CultureInfo.CurrentCulture);
            IsValid = true;
            ErrorMessage = "";
        }
        finally { _refreshing = false; }
    }

    internal static bool TryParseFinite(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);

    private bool ValidateInput(out double number)
    {
        string error = !TryParseFinite(Input.Text, out number) ? "请输入有效数字" :
            IntegerOnly && number != Math.Truncate(number) ? "请输入整数" :
            number < Minimum || number > Maximum ? $"范围 {Minimum:g} – {Maximum:g}" :
            number == 0 && DataContext is InspectorFieldViewModel { ExcludeZero: true } ? "步长不能为 0" :
            (DataContext as InspectorFieldViewModel)?.Number?.Check(number) ?? "";
        ErrorMessage = error;
        return IsValid = error.Length == 0;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_refreshing) return;
        ValidateInput(out _);
        if (HasPendingInput || !IsLoaded) return;
        HasPendingInput = true;
        for (DependencyObject? parent = this; parent != null; parent = VisualTreeUtility.GetParent(parent))
        {
            if (parent is not EditorSurfaceControl surface) continue;
            surface.TrackNumberEdit(this);
            break;
        }
    }

    private void Input_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Never replace invalid literal text with the previous number on a focus change.
        if (HasPendingInput && e.NewFocus != null) Commit();
    }

    private void Input_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Tab when !IsValid:
            case Key.Enter: Commit(); break;
            case Key.Escape: RefreshText(); break;
            case Key.Up: Nudge(1); break;
            case Key.Down: Nudge(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    // Do not format the model back into the field while the user types a decimal or minus sign.
    internal bool Commit()
    {
        if (!ValidateInput(out double value)) return false;
        UpdateCommittedValue(value);
        return true;
    }

    private void Nudge(int direction)
    {
        if (!ValidateInput(out var basis) && HasPendingInput) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 * Step : Step;
        double next = Math.Clamp(basis + direction * step, Minimum, Maximum);
        if (Step > 0 && Step < 1 && Math.Abs(next) < 1e10)
            next = Math.Round(next, 12, MidpointRounding.AwayFromZero);
        if (next == 0 && DataContext is InspectorFieldViewModel { ExcludeZero: true })
            next = Math.Clamp(direction * Step, Minimum, Maximum);
        UpdateCommittedValue(next);
    }

    private void UpdateCommittedValue(double next)
    {
        bool changed = Value != next;
        SetCurrentValue(ValueProperty, next);
        RefreshText();
        if (changed) ValueCommitted?.Invoke(next);
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Nudge(1);
    private void Down_Click(object sender, RoutedEventArgs e) => Nudge(-1);
}
