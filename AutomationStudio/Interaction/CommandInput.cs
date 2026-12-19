using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf.Interaction;

/// <summary>Command focus is different from text focus. Leave the user's
/// language, IME mode and all text editors alone, including editors inside
/// the canvas. IsInputMethodEnabled applies to the actual focus target.</summary>
internal static class CommandInput
{
    internal static void Attach(UIElement surface)
    {
        InputMethod.SetIsInputMethodEnabled(surface, false);
        surface.PreviewGotKeyboardFocus += PrepareCommandFocus;
    }

    private static void PrepareCommandFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Buttons, slider thumbs and the capture pad can take focus from
        // the surface. Never change a TextBox, editable combo or search field.
        if (e.NewFocus is UIElement target && IsCommandControl(target))
            InputMethod.SetIsInputMethodEnabled(target, false);
    }

    private static bool IsCommandControl(UIElement target) =>
        target is System.Windows.Controls.Primitives.ButtonBase or Thumb or System.Windows.Controls.Slider;

    // WPF may already have marked a pending keystroke as IME-processed on
    // focus transfer. Only recover it at an explicit non-text command target.
    internal static Key ForCanvas(KeyEventArgs e, UIElement? canvas)
    {
        if (e.Key != Key.ImeProcessed) return e.Key == Key.System ? e.SystemKey : e.Key;
        if (canvas?.IsKeyboardFocusWithin != true || Keyboard.FocusedElement is not UIElement focused ||
            !(ReferenceEquals(focused, canvas) || IsCommandControl(focused)) ||
            InputMethod.GetIsInputMethodEnabled(focused)) return Key.None;
        return ForCapture(e);
    }

    internal static Key ForCapture(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        return key is Key.System or Key.ImeProcessed or Key.DeadCharProcessed ? Key.None : key;
    }
}
