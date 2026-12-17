using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DockPanel = System.Windows.Controls.DockPanel;
using Border = System.Windows.Controls.Border;
using Grid = System.Windows.Controls.Grid;
using ColumnDefinition = System.Windows.Controls.ColumnDefinition;
using RadioButton = System.Windows.Controls.RadioButton;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Dock = System.Windows.Controls.Dock;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace AutomationStudioWpf.Interaction;

public sealed class ScriptPropertiesWindow : Window
{
    private ScriptRunSettings _settings;
    private readonly ScriptRunForm _form;
    private readonly Func<ScriptRunSettings, bool>? _apply;
    private readonly HotkeyCaptureCoordinator _hotkeyCaptureCoordinator;
    private readonly RadioButton _countRadio = new() { Content = "按次数循环" };
    private readonly RadioButton _untilStoppedRadio = new() { Content = "持续运行至停止" };
    private readonly RadioButton _durationRadio = new() { Content = "按时长运行" };
    private readonly TextBox _loopCountBox = CreateTextBox("1", 56);
    private readonly TextBox _hoursBox = CreateTextBox("0", 52);
    private readonly TextBox _minutesBox = CreateTextBox("0", 52);
    private readonly TextBox _secondsBox = CreateTextBox("0", 52);
    private readonly CheckBox _preventDuplicateCheck = new() { Content = "禁止重复运行" };
    private readonly TextBlock _startHotkeyText = new();
    private readonly TextBlock _stopHotkeyText = new();
    private readonly TextBox _startPressCountBox = CreateTextBox("1", 52);
    private readonly TextBox _stopPressCountBox = CreateTextBox("1", 52);
    private readonly TextBox _startTriggerWindowBox = CreateTextBox("1000", 64);
    private readonly TextBox _stopTriggerWindowBox = CreateTextBox("1000", 64);
    private readonly TextBlock _errorText = new();

    internal ScriptPropertiesWindow(
        Window owner,
        string assetName,
        ScriptRunSettings settings,
        HotkeyCaptureCoordinator hotkeyCaptureCoordinator,
        ScriptRunEdit? pending = null, Func<ScriptRunSettings, bool>? apply = null)
    {
        _hotkeyCaptureCoordinator = hotkeyCaptureCoordinator;
        Owner = owner;
        Title = $"脚本属性 - {assetName}";
        Width = 880;
        MinWidth = 820;
        Height = Math.Min(724, Math.Max(560, SystemParameters.WorkArea.Height - 24));
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "EditorPanelBackgroundBrush");
        SetResourceReference(ForegroundProperty, "EditorTextBrush");
        _settings = settings.Clone();
        _settings.Normalize();
        Content = BuildContent(assetName);
        _apply = apply;
        _form = new(_settings, _countRadio, _untilStoppedRadio, _durationRadio, _preventDuplicateCheck,
            _startHotkeyText, _stopHotkeyText, _loopCountBox, _hoursBox, _minutesBox, _secondsBox,
            _startPressCountBox, _startTriggerWindowBox, _stopPressCountBox, _stopTriggerWindowBox);
        _form.Load(pending ?? ScriptRunEdit.From(_settings));
        _form.Edited += draft => _errorText.Text = draft.Validate(_settings, out _) ?? "";
    }

    public ScriptRunSettings Result => _settings.Clone();

    private UIElement BuildContent(string assetName)
    {
        var shell = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(22),
        };
        shell.SetResourceReference(Border.BackgroundProperty, "EditorPanelBackgroundBrush");
        shell.SetResourceReference(Border.BorderBrushProperty, "EditorPanelBorderBrush");
        var root = new DockPanel();
        shell.Child = root;

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        var title = new TextBlock
        {
            Text = "脚本属性",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var subtitle = new TextBlock
        {
            Text = $"{assetName}  ·  试跑只执行一次，不受循环设置影响。",
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        header.Children.Add(title);
        header.Children.Add(subtitle);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var save = CreateButton("应用设置", 96, primary: true);
        save.ToolTip = "应用到当前工作区，保存全部后写入正式库。";
        save.IsDefault = true;
        save.Click += (_, _) => SaveAndClose();
        var cancel = CreateButton("取消", 72);
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var panel = new StackPanel();
        var scrollViewer = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };
        root.Children.Add(scrollViewer);

        // ---- ToolTips ----
        _countRadio.ToolTip = "按设定次数重复执行脚本";
        _untilStoppedRadio.ToolTip = "使用工具栏停止。若绑定了启动热键，须同时设置终止热键。";
        _durationRadio.ToolTip = "运行指定时长后自动停止";
        _loopCountBox.ToolTip = "脚本执行的循环次数";
        _hoursBox.ToolTip = "循环时长 - 小时";
        _minutesBox.ToolTip = "循环时长 - 分钟";
        _secondsBox.ToolTip = "循环时长 - 秒";
        _preventDuplicateCheck.ToolTip = "运行中再次触发启动热键时将忽略此次触发";
        _startPressCountBox.ToolTip = "启动热键在触发时间阈值内需要按下的次数";
        _stopPressCountBox.ToolTip = "终止热键在触发时间阈值内需要按下的次数";
        _startTriggerWindowBox.ToolTip = "启动热键的计数时间窗。超过该毫秒数后，按下次数会重新累计";
        _stopTriggerWindowBox.ToolTip = "终止热键的计数时间窗。超过该毫秒数后，按下次数会重新累计";

        panel.Children.Add(Section("运行设置",
            Row(_countRadio, _loopCountBox, Label("次")),
            Row(_untilStoppedRadio),
            Row(_durationRadio, _hoursBox, Label("小时"), _minutesBox, Label("分钟"), _secondsBox, Label("秒")),
            _preventDuplicateCheck));

        panel.Children.Add(Section("热键",
            HotkeyRow("启动热键", _settings.StartHotkey, _startHotkeyText, _startPressCountBox, _startTriggerWindowBox,
                () => CaptureHotkey(_settings.StartHotkey, _startHotkeyText)),
            HotkeyRow("终止热键", _settings.StopHotkey, _stopHotkeyText, _stopPressCountBox, _stopTriggerWindowBox,
                () => CaptureHotkey(_settings.StopHotkey, _stopHotkeyText))));

        _errorText.SetResourceReference(TextBlock.ForegroundProperty, "LogErrorBrush");
        _errorText.Margin = new Thickness(0, 6, 0, 0);
        _errorText.TextWrapping = TextWrapping.Wrap;
        DockPanel.SetDock(_errorText, Dock.Bottom);
        root.Children.Insert(root.Children.Count - 1, _errorText);
        return shell;
    }

    private void SaveAndClose()
    {
        if (_form.Read().Validate(_settings, out var proposed) is { } error)
        {
            _errorText.Text = error;
            return;
        }

        if (_apply is not null && !_apply(proposed)) return;
        _settings = proposed;
        DialogResult = true;
    }

    private void CaptureHotkey(ScriptHotkeySettings target, TextBlock label)
    {
        var result = _hotkeyCaptureCoordinator.Capture(this);
        if (result is null)
            return;

        target.InputKind = result.InputKind;
        target.Key = result.Key;
        RefreshHotkeyText(target, label);
        _form.NotifyChanged();
    }

    private static void RefreshHotkeyText(ScriptHotkeySettings settings, TextBlock label)
    {
        if (!settings.IsConfigured)
        {
            label.Text = "无";
            return;
        }
        label.Text = settings.Key;
    }

    private static TextBox CreateTextBox(string text, double width) => new()
    {
        Text = text,
        Width = width,
        MinHeight = 30,
        Margin = new Thickness(5, 0, 6, 0),
        Padding = new Thickness(8, 5, 8, 5),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Label(string text, bool bold = false, double? width = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, 3, 4, 3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        if (width.HasValue) tb.Width = width.Value;
        return tb;
    }

    private static Border Section(string text, params UIElement[] children)
    {
        var body = new StackPanel();
        foreach (var child in children)
            body.Children.Add(child);

        var title = new TextBlock
        {
            Text = text, FontWeight = FontWeights.Bold, FontSize = 14,
            Margin = new Thickness(0, 0, 0, 12),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        var card = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 10), Margin = new Thickness(0, 0, 0, 10),
            Child = new StackPanel { Children = { title, body } }
        };
        card.SetResourceReference(Border.BackgroundProperty, "EditorPanelCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "EditorPanelBorderBrush");
        return card;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var child in children)
            row.Children.Add(child);
        return row;
    }

    private UIElement HotkeyRow(
        string title,
        ScriptHotkeySettings settings,
        TextBlock label,
        TextBox pressCountBox,
        TextBox triggerWindowBox,
        Action capture)
    {
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrush");
        var keyBadge = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 5, 0),
            Child = label,
            ToolTip = "当前绑定的键盘键或鼠标键。未设置时显示“无”。",
        };

        keyBadge.SetResourceReference(Border.BackgroundProperty, "InputBackgroundBrush");
        keyBadge.SetResourceReference(Border.BorderBrushProperty, "InputBorderBrush");
        var change = CreateButton("修改", 60);
        change.ToolTip = "重新捕获启动/终止热键。支持键盘、鼠标按键、滚轮前滚/后滚。";
        change.Click += (_, _) => capture();
        var clear = CreateButton("清空", 60);
        clear.ToolTip = "清空当前热键，并恢复按下次数和触发时间阈值为默认值。";
        clear.Click += (_, _) =>
        {
            settings.Key = string.Empty;
            settings.PressCount = 1;
            settings.TriggerWindowMs = 1000;
            label.Text = "无";
            pressCountBox.Text = "1";
            triggerWindowBox.Text = "1000";
            _form.NotifyChanged();
        };

        var titleLabel = Label(title, true);
        titleLabel.ToolTip = title == "启动热键"
            ? "按下该热键后启动脚本。"
            : "按下该热键后终止当前脚本运行。";
        var keyLabel = Label("按键", width: 38);
        keyLabel.ToolTip = "热键主体，只显示按键名称。";
        var pressLabel = Label("按下次数", width: 72);
        pressLabel.ToolTip = "需要在触发时间阈值内连续按下多少次。";

        var headerRow = CreateHotkeyGrid();
        AddToGrid(headerRow, titleLabel, 0);
        AddToGrid(headerRow, keyLabel, 1);
        AddToGrid(headerRow, keyBadge, 2);
        AddToGrid(headerRow, change, 3);
        AddToGrid(headerRow, pressLabel, 4);
        AddToGrid(headerRow, pressCountBox, 5);
        AddToGrid(headerRow, clear, 6);

        var thresholdRow = new Grid
        {
            Margin = new Thickness(0, 2, 0, 6),
        };
        AddHotkeyColumns(thresholdRow);
        var thresholdLabel = Label("触发时间阈值");
        thresholdLabel.ToolTip = "热键计数时间窗。例：1000ms 内按下 3 次才触发。";
        var msLabel = Label("ms");
        triggerWindowBox.ToolTip = "毫秒值，默认 1000。有效范围 100～10000。";
        AddToGrid(thresholdRow, thresholdLabel, 1, 2);
        AddToGrid(thresholdRow, triggerWindowBox, 3);
        AddToGrid(thresholdRow, msLabel, 4);

        var wrapper = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 10),
        };
        wrapper.Children.Add(headerRow);
        wrapper.Children.Add(thresholdRow);
        wrapper.Margin = new Thickness(0);
        var hotkey = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 4),
            Margin = new Thickness(0, 0, 0, 10),
            Child = wrapper,
        };
        hotkey.SetResourceReference(Border.BackgroundProperty, "EditorFieldCardBrush");
        hotkey.SetResourceReference(Border.BorderBrushProperty, "InputBorderBrush");
        return hotkey;
    }

    private static Grid CreateHotkeyGrid()
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        AddHotkeyColumns(grid);
        return grid;
    }

    private static void AddHotkeyColumns(Grid grid)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 78 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
    }

    private static void AddToGrid(Grid grid, UIElement child, int column, int columnSpan = 1)
    {
        Grid.SetColumn(child, column);
        if (columnSpan > 1)
            Grid.SetColumnSpan(child, columnSpan);
        grid.Children.Add(child);
    }

    private static Button CreateButton(string text, double width, bool primary = false)
    {
        var button = new Button
        {
            Content = text, Width = width, MinHeight = 32,
            Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 4, 8, 4),
        };
        if (primary) button.SetResourceReference(StyleProperty, "PrimaryAction");
        return button;
    }
}

internal sealed class ScriptHotkeyCaptureWindow : Window
{
    public ScriptHotkeySettings? Result { get; private set; }
    private bool _captured;

    public ScriptHotkeyCaptureWindow(Window owner)
    {
        Owner = owner;
        Title = "修改热键";
        Width = 340;
        Height = 160;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "EditorPanelBackgroundBrush");
        SetResourceReference(ForegroundProperty, "EditorTextBrush");
        Content = new TextBlock
        {
            Text = "按下键盘键或鼠标键作为热键。\n支持鼠标滚轮前滚/后滚。\nEsc 取消。",
            Margin = new Thickness(18),
            TextWrapping = TextWrapping.Wrap,
        };
        PreviewKeyDown += CaptureKeyDown;
        PreviewMouseDown += CaptureMouseDown;
        PreviewMouseWheel += CaptureMouseWheel;
    }

    private void CaptureKeyDown(object sender, KeyEventArgs e)
    {
        if (_captured) return;
        _captured = true;
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Result = new ScriptHotkeySettings
        {
            InputKind = ScriptHotkeyInputKind.Keyboard,
            Key = key.ToString(),
            PressCount = 1,
        };
        DialogResult = true;
    }

    private void CaptureMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_captured) return;
        _captured = true;
        Result = new ScriptHotkeySettings
        {
            InputKind = ScriptHotkeyInputKind.Mouse,
            Key = e.ChangedButton.ToString(),
            PressCount = 1,
        };
        DialogResult = true;
    }

    private void CaptureMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_captured) return;
        _captured = true;
        Result = new ScriptHotkeySettings
        {
            InputKind = ScriptHotkeyInputKind.Mouse,
            Key = e.Delta > 0 ? "WheelForward" : "WheelBackward",
            PressCount = 1,
        };
        DialogResult = true;
    }
}
