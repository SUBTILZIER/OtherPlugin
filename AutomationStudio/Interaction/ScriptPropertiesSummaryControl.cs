using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Services;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfControl = System.Windows.Controls.Control;
using WpfRadioButton = System.Windows.Controls.RadioButton;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AutomationStudioWpf.Interaction;

public sealed class ScriptPropertiesSummaryControl : WpfUserControl
{
    private static WpfBrush CardBrush => ResourceBrush("EditorPanelCardBrush");
    private static WpfBrush SectionBrush => ResourceBrush("EditorFieldCardBrush");
    private static WpfBrush InputBrush => ResourceBrush("InputBackgroundBrush");
    private static WpfBrush ChromeBorderBrush => ResourceBrush("EditorPanelBorderBrush");
    private static WpfBrush AccentBrush => ResourceBrush("AccentBrush");
    private static WpfBrush TextBrush => ResourceBrush("EditorTextBrightBrush");
    private static WpfBrush MutedBrush => ResourceBrush("EditorMutedTextBrush");
    private static WpfBrush ErrorBrush => ResourceBrush("LogErrorBrush");

    private readonly ContentAssetViewModel _asset;
    private readonly Func<ContentAssetViewModel, ScriptRunSettings, bool> _saveAction;
    private readonly Func<bool, bool> _setEnabledAction;
    private readonly HotkeyCaptureCoordinator _hotkeyCaptureCoordinator;
    private readonly Action? _openMainGraphAction;
    private readonly Action? _compileAction;
    private readonly Action? _runAction;
    private readonly ScriptRunSettings _draft;
    private readonly WpfRadioButton _countRadio = new() { Content = "重复执行" };
    private readonly WpfRadioButton _untilStoppedRadio = new() { Content = "持续运行至终止热键" };
    private readonly WpfRadioButton _durationRadio = new() { Content = "按时长运行" };
    private readonly WpfTextBox _loopCountBox = TextBox("1", 56);
    private readonly WpfTextBox _hoursBox = TextBox("0", 42);
    private readonly WpfTextBox _minutesBox = TextBox("0", 42);
    private readonly WpfTextBox _secondsBox = TextBox("0", 42);
    private readonly WpfCheckBox _preventDuplicateCheck = new() { Content = "禁止重复运行" };
    private readonly TextBlock _startHotkeyText = new();
    private readonly TextBlock _stopHotkeyText = new();
    private readonly WpfTextBox _startPressCountBox = TextBox("1", 52);
    private readonly WpfTextBox _stopPressCountBox = TextBox("1", 52);
    private readonly WpfTextBox _startTriggerWindowBox = TextBox("1000", 70);
    private readonly WpfTextBox _stopTriggerWindowBox = TextBox("1000", 70);
    private readonly TextBlock _statusText = new();
    private readonly WpfCheckBox _enabledCheckBox = new();
    private readonly Border _enabledBadge = new();
    private readonly TextBlock _enabledBadgeText = new();
    private bool _updatingEnabledState;
    private bool _assetPropertySubscribed;

    internal ScriptPropertiesSummaryControl(
        ContentAssetViewModel asset,
        Func<ContentAssetViewModel, ScriptRunSettings, bool> saveAction,
        HotkeyCaptureCoordinator hotkeyCaptureCoordinator,
        Func<bool, bool> setEnabledAction,
        Action? openMainGraphAction = null,
        Action? compileAction = null,
        Action? runAction = null)
    {
        _asset = asset;
        _saveAction = saveAction;
        _hotkeyCaptureCoordinator = hotkeyCaptureCoordinator;
        _setEnabledAction = setEnabledAction;
        _openMainGraphAction = openMainGraphAction;
        _compileAction = compileAction;
        _runAction = runAction;
        _draft = asset.RunSettings.Clone();
        _draft.Normalize();
        HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Content = Build();
        Refresh();
        Loaded += (_, _) =>
        {
            SubscribeAssetPropertyChanged();
            RefreshEnabledState();
        };
        Unloaded += (_, _) => UnsubscribeAssetPropertyChanged();
    }

    public ContentAssetViewModel Asset => _asset;

    public void Refresh()
    {
        CopySettings(_asset.RunSettings, _draft);
        LoadDraftToUi();
        RefreshEnabledState();
    }

    private void SubscribeAssetPropertyChanged()
    {
        if (_assetPropertySubscribed)
            return;

        _asset.PropertyChanged += Asset_PropertyChanged;
        _assetPropertySubscribed = true;
    }

    private void UnsubscribeAssetPropertyChanged()
    {
        if (!_assetPropertySubscribed)
            return;

        _asset.PropertyChanged -= Asset_PropertyChanged;
        _assetPropertySubscribed = false;
    }

    private void Asset_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ContentAssetViewModel.IsScriptEnabled) or nameof(ContentAssetViewModel.ScriptEnabledToolTip)) &&
            !string.IsNullOrEmpty(e.PropertyName))
        {
            return;
        }

        if (Dispatcher.CheckAccess())
            RefreshEnabledState();
        else
            Dispatcher.BeginInvoke(RefreshEnabledState);
    }

    private void SetEnabledFromWorkbench(bool enabled)
    {
        if (_updatingEnabledState)
            return;

        try
        {
            _setEnabledAction(enabled);
        }
        finally
        {
            // A rejected change must restore the model state without resetting the draft.
            RefreshEnabledState();
        }
    }

    private void RefreshEnabledState()
    {
        _updatingEnabledState = true;
        try
        {
            bool enabled = _asset.IsScriptEnabled;
            _enabledCheckBox.IsChecked = enabled;
            _enabledCheckBox.ToolTip = _asset.ScriptEnabledToolTip;
            _enabledBadgeText.Text = enabled ? "已启用" : "已停用";
            _enabledBadge.ToolTip = _asset.ScriptEnabledToolTip;
            SetResource(_enabledBadge, Border.BackgroundProperty, enabled ? "EditorSectionHeaderAccentBrush" : "EditorDisabledChipBrush");
            SetResource(_enabledBadgeText, TextBlock.ForegroundProperty, enabled ? "NodeEntryBrush" : "DisabledForegroundBrush");
        }
        finally
        {
            _updatingEnabledState = false;
        }
    }

    private UIElement Build()
    {
        var root = new Border
        {
            BorderThickness = new Thickness(0),
            Padding = _openMainGraphAction is null ? new Thickness(0, 0, 0, 6) : new Thickness(24, 20, 24, 22),
            MaxWidth = 1020,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
        };
        root.Background = WpfBrushes.Transparent;

        var body = new StackPanel();
        root.Child = body;
        _enabledBadge.Padding = new Thickness(8, 3, 8, 3);
        _enabledBadge.CornerRadius = new CornerRadius(5);
        _enabledBadge.Margin = new Thickness(10, 0, 0, 0);
        _enabledBadge.Child = _enabledBadgeText;
        _enabledBadgeText.FontSize = 11;
        _enabledBadgeText.VerticalAlignment = VerticalAlignment.Center;
        SetResource(_enabledBadge, Border.BackgroundProperty, "EditorDisabledChipBrush");
        SetResource(_enabledBadgeText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");

        _enabledCheckBox.Content = "启用脚本";
        _enabledCheckBox.MinHeight = 26;
        _enabledCheckBox.VerticalAlignment = VerticalAlignment.Center;
        _enabledCheckBox.ToolTip = _asset.ScriptEnabledToolTip;
        SetResource(_enabledCheckBox, WpfControl.ForegroundProperty, "EditorTextBrush");
        _enabledCheckBox.Checked += (_, _) => SetEnabledFromWorkbench(true);
        _enabledCheckBox.Unchecked += (_, _) => SetEnabledFromWorkbench(false);

        var enabledControls = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        enabledControls.Children.Add(_enabledCheckBox);
        enabledControls.Children.Add(_enabledBadge);

        var title = new TextBlock
        {
            Text = _openMainGraphAction is null ? "脚本设置" : _asset.Name,
            FontSize = _openMainGraphAction is null ? 16 : 21,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = FontWeights.SemiBold,
        };
        SetResource(title, TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        if (_openMainGraphAction is not null)
            title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ContentAssetViewModel.Name)) { Source = _asset });
        var titleRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(enabledControls, Dock.Right);
        titleRow.Children.Add(enabledControls);
        titleRow.Children.Add(title);
        body.Children.Add(titleRow);

        var assetName = new TextBlock
        {
            Text = _openMainGraphAction is null ? "循环设置仅用于按配置运行和热键启动。" : "脚本工作台  /  运行设置与热键",
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            Margin = new Thickness(0, 5, 0, 14),
        };
        SetResource(assetName, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        body.Children.Add(assetName);

        if (_openMainGraphAction is not null || _compileAction is not null || _runAction is not null)
        {
            var quickActions = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 16),
            };
            if (_openMainGraphAction is not null)
                quickActions.Children.Add(ActionButton("打开主图", _openMainGraphAction, primary: true));
            if (_compileAction is not null)
                quickActions.Children.Add(ActionButton("编译", _compileAction));
            if (_runAction is not null)
                quickActions.Children.Add(ActionButton("试跑一次", _runAction));
            body.Children.Add(quickActions);
        }

        _countRadio.ToolTip = "按设定次数重复执行脚本。";
        _untilStoppedRadio.ToolTip = "持续运行直到按下终止热键。";
        _durationRadio.ToolTip = "运行指定时长后自动停止。";
        _preventDuplicateCheck.ToolTip = "运行中再次触发启动热键时，将忽略重复触发。";

        var settingsGrid = new Grid();
        settingsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        settingsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var duration = Row(_hoursBox, Label("时"), _minutesBox, Label("分"), _secondsBox, Label("秒"));
        duration.Visibility = Visibility.Collapsed;
        _durationRadio.Checked += (_, _) => duration.Visibility = Visibility.Visible;
        _durationRadio.Unchecked += (_, _) => duration.Visibility = Visibility.Collapsed;
        _countRadio.Checked += (_, _) => _loopCountBox.IsEnabled = true;
        _countRadio.Unchecked += (_, _) => _loopCountBox.IsEnabled = false;
        _loopCountBox.IsEnabled = false;
        var runSection = Section("循环设置",
            Row(_countRadio, _loopCountBox, Label("次")),
            Row(_untilStoppedRadio),
            Row(_durationRadio), duration,
            _preventDuplicateCheck);

        var hotkeySection = Section("全局热键",
            HotkeyRow("启动热键", _draft.StartHotkey, _startHotkeyText, _startPressCountBox, _startTriggerWindowBox),
            HotkeyRow("终止热键", _draft.StopHotkey, _stopHotkeyText, _stopPressCountBox, _stopTriggerWindowBox));
        Grid.SetColumn(runSection, 0);
        Grid.SetColumn(hotkeySection, 1);
        settingsGrid.Children.Add(runSection);
        settingsGrid.Children.Add(hotkeySection);
        settingsGrid.SizeChanged += (_, _) => UpdateResponsiveLayout(settingsGrid, runSection, hotkeySection);
        body.Children.Add(settingsGrid);

        SetResource(_statusText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        _statusText.Margin = new Thickness(4, 0, 0, 8);
        _statusText.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(_statusText);

        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
        };
        var save = Button("保存设置", 94, primary: true);
        save.Click += (_, _) => Save();
        var reset = Button("还原", 72);
        SetResource(reset, WpfControl.BackgroundProperty, "InputBackgroundBrush");
        reset.Click += (_, _) => Refresh();
        buttons.Children.Add(save);
        buttons.Children.Add(reset);
        body.Children.Add(buttons);
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root,
        };
    }

    private static void UpdateResponsiveLayout(Grid grid, UIElement first, UIElement second)
    {
        var compact = grid.ActualWidth > 0 && grid.ActualWidth < 720;
        if (compact)
        {
            if (grid.RowDefinitions.Count == 2)
                return;
            grid.ColumnDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Clear();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(first, 0);
            Grid.SetColumn(second, 0);
            Grid.SetRow(first, 0);
            Grid.SetRow(second, 1);
            return;
        }

        if (grid.RowDefinitions.Count == 0)
            return;
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(first, 0);
        Grid.SetColumn(second, 1);
        Grid.SetRow(first, 0);
        Grid.SetRow(second, 0);
    }

    private void Save()
    {
        SetResource(_statusText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        _statusText.Text = string.Empty;
        ReadUiToDraft();
        if (_draft.LoopMode == ScriptLoopMode.Duration &&
            _draft.DurationHours == 0 &&
            _draft.DurationMinutes == 0 &&
            _draft.DurationSeconds == 0)
        {
            SetResource(_statusText, TextBlock.ForegroundProperty, "LogErrorBrush");
            _statusText.Text = "循环时长不能为 0。";
            return;
        }

        if (_draft.RequiresStopHotkey)
        {
            SetResource(_statusText, TextBlock.ForegroundProperty, "LogErrorBrush");
            _statusText.Text = "循环到终止键模式必须配置终止热键。";
            return;
        }

        if (_draft.StartHotkey.IsConfigured &&
            _draft.StopHotkey.IsConfigured &&
            ScriptHotkeyService.SameHotkey(_draft.StartHotkey, _draft.StopHotkey))
        {
            SetResource(_statusText, TextBlock.ForegroundProperty, "LogErrorBrush");
            _statusText.Text = "启动热键与终止热键不能相同。";
            return;
        }

        if (_saveAction(_asset, _draft.Clone()))
        {
            SetResource(_statusText, TextBlock.ForegroundProperty, "AccentBrush");
            _statusText.Text = "已保存。";
            CopySettings(_asset.RunSettings, _draft);
            LoadDraftToUi();
        }
    }

    private void LoadDraftToUi()
    {
        _draft.Normalize();
        _countRadio.IsChecked = _draft.LoopMode == ScriptLoopMode.Count;
        _untilStoppedRadio.IsChecked = _draft.LoopMode == ScriptLoopMode.UntilStopped;
        _durationRadio.IsChecked = _draft.LoopMode == ScriptLoopMode.Duration;
        _loopCountBox.Text = _draft.LoopCount.ToString();
        _hoursBox.Text = _draft.DurationHours.ToString();
        _minutesBox.Text = _draft.DurationMinutes.ToString();
        _secondsBox.Text = _draft.DurationSeconds.ToString();
        _preventDuplicateCheck.IsChecked = _draft.PreventDuplicateRun;
        _startPressCountBox.Text = Math.Max(1, _draft.StartHotkey.PressCount).ToString();
        _stopPressCountBox.Text = Math.Max(1, _draft.StopHotkey.PressCount).ToString();
        _startTriggerWindowBox.Text = _draft.StartHotkey.TriggerWindowMs.ToString();
        _stopTriggerWindowBox.Text = _draft.StopHotkey.TriggerWindowMs.ToString();
        RefreshHotkeyText(_draft.StartHotkey, _startHotkeyText);
        RefreshHotkeyText(_draft.StopHotkey, _stopHotkeyText);
    }

    private void ReadUiToDraft()
    {
        _draft.LoopMode = _untilStoppedRadio.IsChecked == true
            ? ScriptLoopMode.UntilStopped
            : _durationRadio.IsChecked == true
                ? ScriptLoopMode.Duration
                : ScriptLoopMode.Count;
        _draft.LoopCount = ParseInt(_loopCountBox.Text, 1);
        _draft.DurationHours = ParseInt(_hoursBox.Text, 0);
        _draft.DurationMinutes = ParseInt(_minutesBox.Text, 0);
        _draft.DurationSeconds = ParseInt(_secondsBox.Text, 0);
        _draft.PreventDuplicateRun = _preventDuplicateCheck.IsChecked == true;
        _draft.StartHotkey.PressCount = ParseInt(_startPressCountBox.Text, 1);
        _draft.StopHotkey.PressCount = ParseInt(_stopPressCountBox.Text, 1);
        _draft.StartHotkey.TriggerWindowMs = ParseInt(_startTriggerWindowBox.Text, 1000);
        _draft.StopHotkey.TriggerWindowMs = ParseInt(_stopTriggerWindowBox.Text, 1000);
        _draft.Normalize();
    }

    private UIElement HotkeyRow(string title, ScriptHotkeySettings settings, TextBlock keyText, WpfTextBox pressCount, WpfTextBox triggerWindow)
    {
        keyText.Text = settings.IsConfigured ? settings.Key : "无";
        SetResource(keyText, TextBlock.ForegroundProperty, "EditorTextBrush");
        keyText.VerticalAlignment = VerticalAlignment.Center;
        keyText.TextTrimming = TextTrimming.CharacterEllipsis;

        var keyBadge = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            MinWidth = 54,
            Child = keyText,
        };
        SetResource(keyBadge, Border.BackgroundProperty, "InputBackgroundBrush");
        SetResource(keyBadge, Border.BorderBrushProperty, "EditorPanelBorderBrush");

        var change = Button("设置", 52);
        change.Click += (_, _) => CaptureHotkey(settings, keyText);
        var clear = Button("清空", 52);
        SetResource(clear, WpfControl.BackgroundProperty, "InputBackgroundBrush");
        clear.Click += (_, _) =>
        {
            settings.Key = string.Empty;
            settings.PressCount = 1;
            settings.TriggerWindowMs = 1000;
            keyText.Text = "无";
            pressCount.Text = "1";
            triggerWindow.Text = "1000";
        };

        var stack = new StackPanel();
        stack.Children.Add(Label(title, null, true));

        var keyRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        AddToGrid(keyRow, keyBadge, 1);
        AddToGrid(keyRow, change, 2);
        AddToGrid(keyRow, clear, 3);
        stack.Children.Add(keyRow);

        var advanced = new StackPanel();
        advanced.Children.Add(Row(Label("按下次数", 86), pressCount, Label("次")));
        advanced.Children.Add(Row(Label("触发时间窗", 86), triggerWindow, Label("ms")));
        var expander = new Expander
        {
            Header = "连续按键设置",
            Content = advanced,
            IsExpanded = settings.PressCount > 1,
        };
        SetResource(expander, WpfControl.ForegroundProperty, "EditorMutedTextBrush");
        stack.Children.Add(expander);

        var hotkeyCard = new Border
        {
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 2, 0, 8),
            Child = stack,
        };
        hotkeyCard.Background = WpfBrushes.Transparent;
        return hotkeyCard;
    }

    private void CaptureHotkey(ScriptHotkeySettings target, TextBlock label)
    {
        var owner = Window.GetWindow(this);
        var result = _hotkeyCaptureCoordinator.Capture(owner);
        if (result is null)
            return;

        target.InputKind = result.InputKind;
        target.Key = result.Key;
        label.Text = target.Key;
    }

    private static Border Section(string title, params UIElement[] fields)
    {
        var stack = new StackPanel();
        var header = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8),
        };
        SetResource(header, TextBlock.ForegroundProperty, "EditorTextBrush");
        stack.Children.Add(header);

        foreach (var field in fields)
            stack.Children.Add(field);

        var section = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 6, 12),
            Child = stack,
        };
        SetResource(section, Border.BackgroundProperty, "EditorPanelCardBrush");
        SetResource(section, Border.BorderBrushProperty, "EditorPanelBorderBrush");
        return section;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var child in children)
            row.Children.Add(child);
        return row;
    }

    private static TextBlock Label(string text, double? width = null, bool bold = false)
    {
        var label = new TextBlock
        {
            Text = text,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, 6, 6, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetResource(label, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        if (width.HasValue)
            label.Width = width.Value;
        return label;
    }

    private static void AddToGrid(Grid grid, UIElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static WpfTextBox TextBox(string text, double width)
    {
        var textBox = new WpfTextBox
        {
            Text = text,
            Width = width,
            MinHeight = 30,
            Margin = new Thickness(2, 0, 5, 0),
            Padding = new Thickness(5, 3, 5, 3),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        SetResource(textBox, WpfControl.BackgroundProperty, "InputBackgroundBrush");
        SetResource(textBox, WpfControl.ForegroundProperty, "EditorTextBrush");
        SetResource(textBox, WpfControl.BorderBrushProperty, "EditorPanelBorderBrush");
        return textBox;
    }

    private static WpfButton Button(string text, double width, bool primary = false)
    {
        var button = new WpfButton
        {
            Content = text,
            Width = width,
            MinHeight = 32,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(7, 4, 7, 4),
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        button.SetResourceReference(WpfButton.ContentTemplateProperty, "ActionCaption");
        SetResource(button, WpfControl.BackgroundProperty, primary ? "AccentBrush" : "EditorFieldCardBrush");
        SetResource(button, WpfControl.ForegroundProperty, primary ? "AccentForegroundBrush" : "EditorTextBrush");
        SetResource(button, WpfControl.BorderBrushProperty, primary ? "AccentBrush" : "EditorPanelStrongBorderBrush");
        return button;
    }

    private static WpfButton ActionButton(string text, Action action, bool primary = false)
    {
        var button = Button(text, 92, primary);
        button.Click += (_, _) => action();
        return button;
    }

    private static void RefreshHotkeyText(ScriptHotkeySettings settings, TextBlock label)
    {
        label.Text = settings.IsConfigured ? settings.Key : "无";
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text, out var value) ? value : fallback;

    private static void CopySettings(ScriptRunSettings source, ScriptRunSettings target)
    {
        var clone = source.Clone();
        clone.Normalize();
        target.LoopMode = clone.LoopMode;
        target.LoopCount = clone.LoopCount;
        target.DurationHours = clone.DurationHours;
        target.DurationMinutes = clone.DurationMinutes;
        target.DurationSeconds = clone.DurationSeconds;
        target.PreventDuplicateRun = clone.PreventDuplicateRun;
        target.StartHotkey = clone.StartHotkey.Clone();
        target.StopHotkey = clone.StopHotkey.Clone();
    }

    private static void SetResource(DependencyObject target, DependencyProperty property, string key)
    {
        if (target is FrameworkElement element)
            element.SetResourceReference(property, key);
        else if (target is FrameworkContentElement contentElement)
            contentElement.SetResourceReference(property, key);
    }

    private static WpfBrush ResourceBrush(string key)
    {
        var resources = WpfApplication.Current?.Resources;
        if (resources is not null && resources.Contains(key) && resources[key] is WpfBrush brush)
            return brush;
        return WpfBrushes.Transparent;
    }
}
