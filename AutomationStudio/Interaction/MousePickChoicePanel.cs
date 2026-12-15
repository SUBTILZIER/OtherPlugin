using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfControl = System.Windows.Controls.Control;

namespace AutomationStudioWpf.Interaction;

// Stay in the frozen surface, including when the pointer crosses a DPI boundary.
internal sealed class MousePickChoicePanel : Decorator
{
    private readonly ScreenPickSample _sample;
    private readonly Action<MessageBoxResult> _completed;

    internal MousePickChoicePanel(ScreenPickSample sample, Action<MessageBoxResult> completed)
    {
        _sample = sample;
        _completed = completed;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        Child = CreateContent();
    }

    private UIElement CreateContent()
    {
        var root = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            MinWidth = 236,
        };
        ThemeResourceHelper.SetResource(root, Border.BackgroundProperty, "EditorPanelElevatedBrush");
        ThemeResourceHelper.SetResource(root, Border.BorderBrushProperty, "EditorToolTipBorderBrush");

        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical };
        var title = new TextBlock
        {
            Text = "鼠标拾取",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        ThemeResourceHelper.SetResource(title, TextBlock.ForegroundProperty, "EditorToolTipBorderBrush");
        panel.Children.Add(title);

        var sampleText = new TextBlock
        {
            Text = $"坐标：{_sample.CoordinateText}\n颜色：{_sample.RgbText} / {_sample.HexText}",
            FontSize = 12,
            LineHeight = 19,
            Margin = new Thickness(0, 0, 0, 10),
        };
        ThemeResourceHelper.SetResource(sampleText, TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        panel.Children.Add(sampleText);

        var hint = new TextBlock
        {
            Text = "选择要复制的内容",
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 10),
        };
        ThemeResourceHelper.SetResource(hint, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        panel.Children.Add(hint);

        var row = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
        };
        row.Children.Add(CreateButton("复制坐标", MessageBoxResult.Yes, true));
        row.Children.Add(CreateButton("复制颜色", MessageBoxResult.No, false));
        row.Children.Add(CreateButton("取消", MessageBoxResult.Cancel, false));
        panel.Children.Add(row);

        root.Child = panel;
        return root;
    }

    private System.Windows.Controls.Button CreateButton(string text, MessageBoxResult result, bool primary)
    {
        var button = new System.Windows.Controls.Button
        {
            Content = text,
            MinWidth = 72,
            Height = 28,
            Margin = new Thickness(7, 0, 0, 0),
            Padding = new Thickness(10, 0, 10, 0),
            IsDefault = primary,
            ContentTemplate = TryFindResource("ActionCaption") as DataTemplate,
            Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(1),
        };
        ThemeResourceHelper.SetResource(button, WpfControl.ForegroundProperty,
            primary ? "AccentForegroundBrush" : "EditorTextBrightBrush");
        ThemeResourceHelper.SetResource(button, WpfControl.BackgroundProperty,
            primary ? "AccentBrush" : "EditorFieldCardBrush");
        ThemeResourceHelper.SetResource(button, WpfControl.BorderBrushProperty, "EditorPanelBorderBrush");
        button.Click += (_, _) => _completed(result);
        return button;
    }
}
