using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AutomationStudioWpf.Interaction;

public sealed record ThemedDialogButton(string Text, MessageBoxResult Result, bool IsPrimary = false);

public static class ThemedDialog
{
    public static MessageBoxResult Show(Window? owner, string message, string title, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        return ShowCustom(owner, message, title, image, BuildButtons(buttons));
    }

    public static MessageBoxResult ShowCustom(Window? owner, string message, string title, MessageBoxImage image, params ThemedDialogButton[] buttons)
        => ShowCore(owner, message, title, image, buttons, CancellationToken.None);

    internal static MessageBoxResult ShowRuntime(Window owner, string message, string title, CancellationToken token)
        => ShowCore(owner, message, title, MessageBoxImage.None,
            [new("停止本次", MessageBoxResult.Cancel), new("确定", MessageBoxResult.OK, true)], token, runtime: true);

    private static MessageBoxResult ShowCore(Window? owner, string message, string title, MessageBoxImage image,
        ThemedDialogButton[] buttons, CancellationToken token, bool runtime = false)
    {
        token.ThrowIfCancellationRequested();
        if (buttons.Length == 0)
            buttons = [new ThemedDialogButton("确定", MessageBoxResult.OK, true)];

        var result = GetFallbackResult(buttons);
        string accent = image switch
        {
            MessageBoxImage.Error => "LogErrorBrush",
            MessageBoxImage.Warning => "CompileDirtyBorderBrush",
            _ => "AccentBrush",
        };
        var window = new Window
        {
            Owner = owner,
            Title = title,
            Width = Math.Min(478, Math.Max(320, SystemParameters.WorkArea.Width - 36)),
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            UseLayoutRounding = true,
        };

        var root = new Border
        {
            Margin = new Thickness(12),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 18, 20, 16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 5,
                Opacity = 0.35,
            },
        };

        root.SetResourceReference(Border.BackgroundProperty, "EditorPanelElevatedBrush");
        root.SetResourceReference(Border.BorderBrushProperty, "EditorPanelStrongBorderBrush");
        var panel = new StackPanel();
        var titleRow = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(0, 0, 0, string.IsNullOrWhiteSpace(message) ? 10 : 12),
        };
        var symbol = new System.Windows.Shapes.Path
        {
            Width = 17, Height = 17, Margin = new Thickness(0, 0, 10, 0),
            Data = image is MessageBoxImage.Error or MessageBoxImage.Warning
                ? Geometry.Parse("M9,1 L17,16 H1 Z M9,6 V10 M9,13 V13.2")
                : Geometry.Parse("M17,9 A8,8 0 1 0 1,9 A8,8 0 1 0 17,9 Z M9,8 V13 M9,5 V5.1"),
            StrokeThickness = 1.6, Stretch = Stretch.Uniform,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        symbol.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, accent);
        titleRow.Children.Add(symbol);
        if (runtime)
        {
            // The owner is disabled while modal. Only an explicit OK should
            // proceed: Escape, title close and Alt+F4 all keep the Cancel result.
            var close = new System.Windows.Controls.Button
            {
                Content = "×", FontSize = 18, MinWidth = 28, MinHeight = 28,
                Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(0),
                ToolTip = "停止本次运行（Esc）"
            };
            close.SetResourceReference(FrameworkElement.StyleProperty, "PlainAction");
            System.Windows.Automation.AutomationProperties.SetName(close, "关闭并停止本次运行");
            DockPanel.SetDock(close, Dock.Right);
            titleRow.Children.Add(close);
            close.Click += (_, _) => window.Close();
            window.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                window.Close();
            };
        }
        var titleText = new TextBlock
        {
            Text = title, TextWrapping = TextWrapping.Wrap,
            FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        titleRow.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                window.DragMove();
        };
        titleRow.Children.Add(titleText);
        panel.Children.Add(titleRow);

        if (!string.IsNullOrWhiteSpace(message))
        {
            var body = new TextBlock
            {
                Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 0, 8, 0),
            };
            body.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrush");
            panel.Children.Add(new ScrollViewer
            {
                Content = body, Margin = new Thickness(0, 0, 0, 18),
                MaxHeight = Math.Max(105, SystemParameters.WorkArea.Height * .55),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            });
        }

        var buttonPanel = new WrapPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
        };
        foreach (var item in buttons)
        {
            var button = new System.Windows.Controls.Button
            {
                Content = item.Text, MinWidth = 78, MinHeight = 32, Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(6, 4, 0, 0), IsDefault = item.IsPrimary, IsCancel = item.Result == MessageBoxResult.Cancel,
            };
            if (item.IsPrimary) button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryAction");
            if (runtime && item.Result == MessageBoxResult.Cancel)
            {
                button.ToolTip = "停止本次运行及其并行分支，不影响其他脚本";
                button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "LogErrorBrush");
            }
            button.Click += (_, _) =>
            {
                result = item.Result;
                window.Close();
            };
            buttonPanel.Children.Add(button);
        }

        panel.Children.Add(buttonPanel);
        root.Child = panel;
        window.Content = root;
        window.Loaded += (_, _) =>
        {
            if (token.IsCancellationRequested)
            {
                CloseOnDispatcher(window);
                return;
            }
            buttonPanel.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault(button => button.IsDefault)?.Focus();
        };
        // The registration belongs to this window, not the active editor or
        // the currently focused application dialog. Never block Cancel() on UI.
        using var stop = token.UnsafeRegister(static state => CloseOnDispatcher((Window)state!), window);
        if (token.IsCancellationRequested)
        {
            window.Close();
            token.ThrowIfCancellationRequested();
        }
        window.ShowDialog();
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static void CloseOnDispatcher(Window dialog)
    {
        var dispatcher = dialog.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        dispatcher.InvokeAsync(() =>
        {
            if (dialog.IsVisible) dialog.Close();
        }, DispatcherPriority.Send);
    }

    private static ThemedDialogButton[] BuildButtons(MessageBoxButton buttons) => buttons switch
    {
        MessageBoxButton.OK => [new("确定", MessageBoxResult.OK, true)],
        MessageBoxButton.OKCancel => [new("确定", MessageBoxResult.OK, true), new("取消", MessageBoxResult.Cancel)],
        MessageBoxButton.YesNo => [new("是", MessageBoxResult.Yes, true), new("否", MessageBoxResult.No)],
        MessageBoxButton.YesNoCancel => [new("是", MessageBoxResult.Yes, true), new("否", MessageBoxResult.No), new("取消", MessageBoxResult.Cancel)],
        _ => [new("确定", MessageBoxResult.OK, true)],
    };

    private static MessageBoxResult GetFallbackResult(IReadOnlyList<ThemedDialogButton> buttons) =>
        buttons.FirstOrDefault(button => button.Result == MessageBoxResult.Cancel)?.Result
        ?? buttons.FirstOrDefault(button => button.Result == MessageBoxResult.No)?.Result
        ?? buttons[0].Result;
}
