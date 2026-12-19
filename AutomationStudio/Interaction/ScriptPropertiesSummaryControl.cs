using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Services;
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
    private readonly ScriptRunForm _form;
    private readonly Action<ScriptRunEdit?>? _remember;
    private readonly Func<bool>? _publish;
    private readonly Func<ScriptRunEdit, string>? _shortcutHint;
    private readonly HotkeyFeedback? _feedback;
    private readonly Dictionary<ScriptHotkeyAction, WpfButton> _changeKeys = [];
    private readonly WpfButton _resetButton = Button("还原参数", 86);

    private readonly ContentAssetViewModel _asset;
    private readonly Func<bool, bool> _setEnabledAction;
    private readonly HotkeyCaptureCoordinator _hotkeyCaptureCoordinator;
    private readonly Action? _openMainGraphAction;
    private readonly Action? _compileAction;
    private readonly Action? _runAction;
    private readonly ScriptRunSettings _draft;
    private readonly WpfRadioButton _countRadio = new() { Content = "重复执行" };
    private readonly WpfRadioButton _untilStoppedRadio = new() { Content = "持续运行至停止" };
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
    private readonly TextBlock _versionText = new();
    private readonly TextBlock _currentKeys = new();
    private readonly TextBlock _nextKeys = new();
    private readonly Func<string>? _publishedStatus;
    private readonly Func<bool>? _savedEnabled;
    private readonly WpfCheckBox _enabledCheckBox = new();
    private readonly Border _enabledBadge = new();
    private readonly TextBlock _enabledBadgeText = new();
    private bool _updatingEnabledState;
    private bool _assetPropertySubscribed;

    internal ScriptPropertiesSummaryControl(
        ContentAssetViewModel asset,
        HotkeyCaptureCoordinator hotkeyCaptureCoordinator,
        Func<bool, bool> setEnabledAction,
        Action? openMainGraphAction = null,
        Action? compileAction = null,
        Action? runAction = null,
        Action<ScriptRunEdit?>? remember = null, Func<string>? publishedStatus = null, Func<bool>? savedEnabled = null,
        Func<bool>? publish = null, Func<ScriptRunEdit, string>? shortcutHint = null,
        HotkeyFeedback? feedback = null)
    {
        _asset = asset;
        _hotkeyCaptureCoordinator = hotkeyCaptureCoordinator;
        _setEnabledAction = setEnabledAction;
        _openMainGraphAction = openMainGraphAction;
        _compileAction = compileAction;
        _runAction = runAction;
        _draft = asset.RunSettings.Clone();
        _draft.Normalize();
        HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        _remember = remember;
        _publishedStatus = publishedStatus;
        _savedEnabled = savedEnabled;
        _publish = publish;
        _shortcutHint = shortcutHint;
        _feedback = feedback;
        Content = Build();
        _form = new(_draft, _countRadio, _untilStoppedRadio, _durationRadio, _preventDuplicateCheck,
            _startHotkeyText, _stopHotkeyText, _loopCountBox, _hoursBox, _minutesBox, _secondsBox,
            _startPressCountBox, _startTriggerWindowBox, _stopPressCountBox, _stopTriggerWindowBox);
        _form.Edited += RememberEdit;
        Refresh();
        Loaded += (_, _) =>
        {
            SubscribeAssetPropertyChanged();
            RefreshEnabledState();
        };
        Unloaded += (_, _) => UnsubscribeAssetPropertyChanged();
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshConflicts(); };
    }

    public ContentAssetViewModel Asset => _asset;

    internal void RefreshConflicts() => _feedback?.Refresh(_form.Read());

    public void Refresh()
    {
        _form.Load(_asset.PendingRunEdit ?? ScriptRunEdit.From(_asset.RunSettings));
        RefreshEnabledState();
        UpdateEditState(_asset.PendingRunEdit);
    }

    private void RememberEdit(ScriptRunEdit edit)
    {
        var pending = edit == ScriptRunEdit.From(_asset.RunSettings) ? null : edit;
        _remember?.Invoke(pending);
        UpdateEditState(pending);
    }

    private void UpdateEditState(ScriptRunEdit? edit)
    {
        var current = edit ?? ScriptRunEdit.From(_asset.RunSettings);
        _feedback?.Refresh(current);
        _resetButton.IsEnabled = edit is not null;
        var problem = current.Inspect(_asset.RunSettings, out _, _asset.IsScriptEnabled);
        _form.Highlight(problem);
        if (edit is null && problem == null) { _statusText.Text = ""; return; }
        var error = problem?.Message;
        SetResource(_statusText, TextBlock.ForegroundProperty, error is null ? "CompileDirtyBorderBrush" : "LogErrorBrush");
        _statusText.Text = error ?? "工作区已暂存，保存全部后更新正式版本。" +
            (_asset.IsScriptEnabled ? _shortcutHint?.Invoke(current) : "");
    }

    internal void ShowInputError(string error)
    {
        SetResource(_statusText, TextBlock.ForegroundProperty, "LogErrorBrush");
        _statusText.Text = error;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || _statusText.Text != error) return;
            _statusText.BringIntoView();
            _form.Highlight(_form.Read().Inspect(_asset.RunSettings, out _, _asset.IsScriptEnabled), reveal: true);
        });
    }

    internal void LocateHotkey(ScriptHotkeyAction action)
    {
        Refresh();
        var button = _changeKeys[action];
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (!button.IsVisible) return;
            button.BringIntoView();
            button.Focus();
        });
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
            UpdateEditState(_asset.PendingRunEdit);
        }
    }

    private void RefreshEnabledState()
    {
        _updatingEnabledState = true;
        try
        {
            bool enabled = _asset.IsScriptEnabled;
            _versionText.Text = _publishedStatus?.Invoke() ?? "";
            _versionText.Visibility = _versionText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _currentKeys.Text = _asset.LiveLine;
            _nextKeys.Text = _asset.PendingLine ?? "";
            if (_currentKeys.Parent is DockPanel live)
                live.Visibility = _currentKeys.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_nextKeys.Parent is DockPanel pending)
                pending.Visibility = _nextKeys.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _enabledCheckBox.IsChecked = enabled;
            _enabledCheckBox.ToolTip = _asset.ScriptEnabledToolTip;
            bool changed = _savedEnabled != null && enabled != _savedEnabled();
            _enabledBadgeText.Text = _savedEnabled == null ? (enabled ? "已启用" : "禁止响应") : _asset.ResponseLabel;
            _enabledBadge.ToolTip = _asset.ScriptEnabledToolTip;
            SetResource(_enabledBadge, Border.BackgroundProperty, enabled || changed ? "EditorSectionHeaderAccentBrush" : "EditorDisabledChipBrush");
            SetResource(_enabledBadgeText, TextBlock.ForegroundProperty, _enabledBadgeText.Text switch
            {
                "响应中" or "已启用" => "NodeEntryBrush",
                "热键无效" or "缺终止键" or "热键冲突" or "监听失败" => "LogErrorBrush",
                _ => "CompileDirtyBorderBrush"
            });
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
        _enabledBadge.Margin = new Thickness(6, 0, 0, 0);
        _enabledBadge.VerticalAlignment = VerticalAlignment.Center;
        _enabledBadge.Height = 24;
        _enabledBadge.Child = _enabledBadgeText;
        _enabledBadgeText.FontSize = 11;
        _enabledBadgeText.VerticalAlignment = VerticalAlignment.Center;
        SetResource(_enabledBadge, Border.BackgroundProperty, "EditorDisabledChipBrush");
        SetResource(_enabledBadgeText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");

        _enabledCheckBox.Content = "全局快捷键响应";
        _enabledCheckBox.SetResourceReference(StyleProperty, "ResponseSwitch");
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
        titleRow.Children.Add(title);
        body.Children.Add(titleRow);
        enabledControls.Margin = new Thickness(0, 6, 0, 4);
        body.Children.Add(enabledControls);

        var assetName = new TextBlock
        {
            Text = _openMainGraphAction is null ? "试跑只执行一次，不受以下循环设置影响。" : "运行设置与全局热键  ·  试跑仅执行一次",
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            Margin = new Thickness(0, 5, 0, 14),
        };
        SetResource(assetName, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        body.Children.Add(assetName);
        if (_publishedStatus is not null)
        {
            var state = new StackPanel { Margin = new Thickness(0, -8, 0, 12) };
            void KeyLine(string name, TextBlock value, string role)
            {
                var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var caption = new TextBlock { Text = name, FontSize = 12, Width = 72 };
                SetResource(caption, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
                value.FontWeight = FontWeights.SemiBold;
                value.TextWrapping = TextWrapping.Wrap;
                SetResource(value, TextBlock.ForegroundProperty, role);
                line.Children.Add(caption);
                line.Children.Add(value);
                state.Children.Add(line);
            }
            KeyLine("当前生效", _currentKeys, "NodeEntryBrush");
            KeyLine("待保存", _nextKeys, "CompileDirtyBorderBrush");
            _versionText.TextWrapping = TextWrapping.Wrap;
            _versionText.FontSize = 12;
            _versionText.Margin = new Thickness(0, 4, 0, 0);
            SetResource(_versionText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
            state.Children.Add(_versionText);
            body.Children.Add(state);
        }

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
        _untilStoppedRadio.ToolTip = "使用工具栏停止。若绑定了启动热键，须同时设置终止热键。";
        _durationRadio.ToolTip = "运行指定时长后自动停止。";
        _preventDuplicateCheck.ToolTip = "运行中再次触发启动热键时，将忽略重复触发。";

        var settingsGrid = new Grid();
        settingsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        settingsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var duration = Row(_hoursBox, Label("时"), _minutesBox, Label("分"), _secondsBox, Label("秒"));
        duration.Visibility = Visibility.Collapsed;
        _durationRadio.Checked += (_, _) => duration.Visibility = Visibility.Visible;
        _durationRadio.Unchecked += (_, _) => duration.Visibility = Visibility.Collapsed;
        var runSection = Section("运行方式", null,
            Row(_countRadio, _loopCountBox, Label("次")),
            Row(_untilStoppedRadio),
            Row(_durationRadio), duration,
            _preventDuplicateCheck);

        var hotkeySection = Section("全局热键", TestHotkeys,
            HotkeyRow("启动热键", _draft.StartHotkey, _startHotkeyText, _startPressCountBox, _startTriggerWindowBox),
            HotkeyRow("终止热键", _draft.StopHotkey, _stopHotkeyText, _stopPressCountBox, _stopTriggerWindowBox));
        Grid.SetColumn(runSection, 0);
        Grid.SetColumn(hotkeySection, 1);
        settingsGrid.Children.Add(runSection);
        settingsGrid.Children.Add(hotkeySection);
        settingsGrid.SizeChanged += (_, _) => UpdateResponsiveLayout(settingsGrid, runSection, hotkeySection);
        body.Children.Add(settingsGrid);

        SetResource(_statusText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        _statusText.Margin = new Thickness(0, 0, 0, 7);
        _statusText.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(_statusText);

        var buttons = new WrapPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
        };
        _resetButton.ToolTip = "还原本次修改的运行方式和热键参数，不影响响应开关。";
        _resetButton.Click += (_, _) => { _remember?.Invoke(null); Refresh(); };
        buttons.Children.Add(_resetButton);
        if (_publish != null)
        {
            var publish = Button("保存全部并生效", 126, primary: true);
            publish.ToolTip = "保存工作区全部修改并更新已开启的快捷键，不会立即执行脚本。";
            publish.Click += (_, _) =>
            {
                var edit = _form.Read();
                if (edit.Validate(_asset.RunSettings, out _, _asset.IsScriptEnabled) is { } error) { ShowInputError(error); return; }
                // Save All and this button must publish the same validated batch, including other pending edits.
                RememberEdit(edit);
                if (_publish()) Refresh();
            };
            buttons.Children.Add(publish);
        }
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

    private UIElement HotkeyRow(string title, ScriptHotkeySettings settings, TextBlock keyText, WpfTextBox pressCount, WpfTextBox triggerWindow)
    {
        keyText.Text = settings.DisplayKey();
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
        var role = keyText == _startHotkeyText ? ScriptHotkeyAction.Start : ScriptHotkeyAction.Stop;
        _changeKeys[role] = change;
        change.GotKeyboardFocus += (_, _) => SetResource(keyBadge, Border.BorderBrushProperty, "AccentBrush");
        change.LostKeyboardFocus += (_, _) => SetResource(keyBadge, Border.BorderBrushProperty, "EditorPanelBorderBrush");
        change.ToolTip = $"设置{title}，可录入键盘按键、鼠标按键或滚轮方向。";
        change.Click += (_, _) => CaptureHotkey(settings, keyText);
        var clear = Button("清空", 52);
        clear.ToolTip = $"清除{title}及连续按键设置。";
        SetResource(clear, WpfControl.BackgroundProperty, "InputBackgroundBrush");
        clear.Click += (_, _) =>
        {
            settings.Key = string.Empty;
            settings.PressCount = 1;
            settings.TriggerWindowMs = 1000;
            keyText.Text = "无";
            pressCount.Text = "1";
            triggerWindow.Text = "1000";
            _form.NotifyChanged();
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
        if (_feedback != null) stack.Children.Add(role == ScriptHotkeyAction.Start ? _feedback.Start : _feedback.Stop);

        var advanced = new StackPanel();
        pressCount.ToolTip = $"按下次数：1～{ScriptHotkeySettings.MaximumPressCount} 次。";
        triggerWindow.ToolTip = "时间窗：100～10000 毫秒。";
        advanced.Children.Add(Row(Label("按下次数", 86), pressCount, Label("次")));
        advanced.Children.Add(Row(Label("触发时间窗", 86), triggerWindow, Label("ms")));
        var expander = new Expander
        {
            Header = "连续按键设置",
            Content = advanced,
            IsExpanded = settings.PressCount != 1 || !settings.ValidWindow,
            ToolTip = "在时间窗内连续按下指定次数才触发。时间窗为 100～10000 毫秒。",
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
        label.Text = target.DisplayKey();
        _form.NotifyChanged();
        _feedback?.Reveal(label == _startHotkeyText);
    }

    private void TestHotkeys()
    {
        if (_hotkeyCaptureCoordinator.Test(Window.GetWindow(this), _form.Read()) is { } error) ShowInputError(error);
    }

    private static Border Section(string title, Action? test, params UIElement[] fields)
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
        stack.Children.Add(ScriptRunForm.KeyHeader(header, test));

        foreach (var field in fields)
            stack.Children.Add(field);

        var section = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 10, 12, 8),
            Margin = new Thickness(0, 0, 5, 10),
            Child = stack,
        };
        SetResource(section, Border.BackgroundProperty, "EditorPanelCardBrush");
        SetResource(section, Border.BorderBrushProperty, "EditorPanelBorderBrush");
        return section;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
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
        if (primary) button.SetResourceReference(StyleProperty, "PrimaryAction");
        else
        {
            button.SetResourceReference(WpfButton.ContentTemplateProperty, "ActionCaption");
            SetResource(button, WpfControl.BackgroundProperty, "EditorFieldCardBrush");
            SetResource(button, WpfControl.BorderBrushProperty, "EditorPanelStrongBorderBrush");
        }
        return button;
    }

    private static WpfButton ActionButton(string text, Action action, bool primary = false)
    {
        var button = Button(text, 92, primary);
        button.Click += (_, _) => action();
        return button;
    }

    private static void SetResource(DependencyObject target, DependencyProperty property, string key)
    {
        if (target is FrameworkElement element)
            element.SetResourceReference(property, key);
        else if (target is FrameworkContentElement contentElement)
            contentElement.SetResourceReference(property, key);
    }
}
