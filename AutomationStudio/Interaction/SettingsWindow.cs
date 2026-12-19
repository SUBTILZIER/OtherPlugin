using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Automation;
using System.Windows.Shapes;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.Controls;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfCursors = System.Windows.Input.Cursors;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfPanel = System.Windows.Controls.Panel;
using WpfRadioButton = System.Windows.Controls.RadioButton;
using WpfRectangle = System.Windows.Shapes.Rectangle;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf.Interaction;

public sealed class SettingsWindow : Window
{
    private readonly Func<AppSettings, bool> _apply;
    private readonly AppSettings _draft;
    private readonly AppSettings _baselineSettings;
    private readonly WpfRadioButton _darkThemeRadio;
    private readonly WpfRadioButton _lightThemeRadio;
    private readonly WpfTextBox _accentTextBox;
    private readonly WpfRectangle _accentPreview;
    private readonly WpfTextBox _accentOpacityTextBox;
    private readonly System.Windows.Controls.Slider _intensity;
    private readonly System.Windows.Controls.CheckBox _followAccent;
    private readonly WorkflowPreview _darkSample = new() { Scene = PreviewScene.Appearance, Height = 102 };
    private readonly WorkflowPreview _lightSample = new() { Scene = PreviewScene.Appearance, Height = 102 };
    private readonly List<(WpfButton Button, string Color)> _presets = [];
    private bool _changingColor;
    private bool _syncStrength;
    private readonly Border _darkThemeCard;
    private readonly Border _lightThemeCard;
    private readonly WpfRadioButton _closeMinimizeRadio;
    private readonly WpfRadioButton _closeExitRadio;
    private readonly TextBlock _accentValidationText;
    private TextBlock? _settingsStatusText;
    private WpfButton? _applyButton;
    private readonly Dictionary<string, WpfTextBox> _shortcutInputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _shortcutErrors = new(StringComparer.OrdinalIgnoreCase);
    private string? _capturingShortcut;
    private bool _applied;
    private bool _previewed;
    private readonly System.Windows.Threading.DispatcherTimer _previewTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(100),
    };

    public SettingsWindow(Window owner, AppSettings currentSettings, Func<AppSettings, bool> apply)
    {
        _apply = apply;
        _draft = currentSettings.Clone();
        _draft.Normalize();
        _baselineSettings = _draft.Clone();
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            if (IsVisible && !_applied) AppThemeService.Apply(_draft);
        };
        Closed += (_, _) =>
        {
            _previewTimer.Stop();
            if (_previewed && !_applied) AppThemeService.Apply(_baselineSettings);
        };

        Owner = owner;
        Title = "设置";
        Width = Math.Min(916, SystemParameters.WorkArea.Width - 28);
        Height = Math.Min(692, SystemParameters.WorkArea.Height - 28);
        MinWidth = 728;
        MinHeight = 458;
        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = WpfBrushes.Transparent;
        SetResourceReference(ForegroundProperty, "EditorTextBrush");
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        Icon = WindowIconHelper.AppIcon;

        var root = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0),
            Effect = new DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 8,
                Opacity = 0.34,
                Color = Colors.Black,
            },
        };
        SetResource(root, Border.BackgroundProperty, "EditorPanelElevatedBrush");
        SetResource(root, Border.BorderBrushProperty, "EditorPanelBorderBrush");

        var layout = new DockPanel { LastChildFill = true };
        root.Child = layout;

        var titleBar = BuildTitleBar();
        DockPanel.SetDock(titleBar, Dock.Top);
        layout.Children.Add(titleBar);

        var buttonBar = BuildButtonBar();
        DockPanel.SetDock(buttonBar, Dock.Bottom);
        layout.Children.Add(buttonBar);

        var contentLayout = new Grid();
        contentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(186) });
        contentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        contentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var interfacePage = new StackPanel();
        interfacePage.Children.Add(BuildPageHeader("外观", "选择亮暗风格，直接预览画布、连线和属性面板。"));
        var windowPage = new StackPanel();
        windowPage.Children.Add(BuildPageHeader("运行与窗口", "设置记录保留的步数和关闭窗口后的行为。"));
        var shortcutPage = BuildShortcutPage();

        var pageHost = new Border
        {
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 0, 0, 0),
        };
        SetResource(pageHost, Border.BackgroundProperty, "EditorPanelElevatedBrush");
        var pageScroll = new ScrollViewer
        {
            Padding = new Thickness(26, 19, 24, 20),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        pageHost.Child = pageScroll;

        var categoryNavigation = BuildCategoryNavigation();
        Grid.SetColumn(categoryNavigation, 0);
        contentLayout.Children.Add(categoryNavigation);
        Grid.SetColumn(pageHost, 2);
        contentLayout.Children.Add(pageHost);
        layout.Children.Add(contentLayout);

        var themeRows = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        themeRows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeRows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        themeRows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _darkThemeRadio = new WpfRadioButton { GroupName = "Appearance", IsChecked = _draft.ThemeMode == AppThemeMode.Dark };
        _lightThemeRadio = new WpfRadioButton { GroupName = "Appearance", IsChecked = _draft.ThemeMode == AppThemeMode.Light };
        _darkThemeCard = BuildThemeChoiceCard("暗色", "深石墨", _darkSample, _darkThemeRadio);
        _lightThemeCard = BuildThemeChoiceCard("亮色", "浅石墨", _lightSample, _lightThemeRadio);
        Grid.SetColumn(_lightThemeCard, 2);
        themeRows.Children.Add(_darkThemeCard);
        themeRows.Children.Add(_lightThemeCard);
        interfacePage.Children.Add(themeRows);

        var accentHead = new DockPanel();
        _followAccent = new System.Windows.Controls.CheckBox
        {
            Content = "跟随主题", IsChecked = _draft.FollowThemeAccent, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "暗色与亮色各用独立的默认强调色。输入颜色或点选色样可自定义。"
        };
        DockPanel.SetDock(_followAccent, Dock.Right);
        accentHead.Children.Add(_followAccent);
        accentHead.Children.Add(new TextBlock { Text = "强调色", FontWeight = FontWeights.SemiBold, FontSize = 15 });
        interfacePage.Children.Add(accentHead);
        var accentCardBody = new StackPanel();
        interfacePage.Children.Add(accentCardBody);

        var accentGrid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        accentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        accentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        accentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        accentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        accentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        accentGrid.Children.Add(BuildLabel("颜色"));
        _accentTextBox = new WpfTextBox
        {
            Text = _draft.AccentColor,
            MinWidth = 96,
            Margin = new Thickness(0, 0, 10, 0),
        };
        AutomationProperties.SetName(_accentTextBox, "强调色颜色值");
        AutomationProperties.SetHelpText(_accentTextBox, "输入 #RRGGBB 格式的颜色");
        Grid.SetColumn(_accentTextBox, 1);
        accentGrid.Children.Add(_accentTextBox);

        _accentPreview = new WpfRectangle
        {
            Width = 34,
            Height = 26,
            RadiusX = 7,
            RadiusY = 7,
            StrokeThickness = 1,
            Margin = new Thickness(0, 0, 10, 0),
            Cursor = WpfCursors.Hand,
            ToolTip = "点击打开自定义颜色选择器",
        };
        SetResource(_accentPreview, Shape.StrokeProperty, "EditorPanelBorderBrush");
        _accentPreview.MouseLeftButtonDown += (_, _) => OpenAccentColorPicker();
        Grid.SetColumn(_accentPreview, 2);
        accentGrid.Children.Add(_accentPreview);

        var pickButton = new WpfButton
        {
            Content = "选择颜色",
            Padding = new Thickness(12, 4, 12, 4),
            MinHeight = 30,
            MinWidth = 84,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "打开自定义颜色选择器",
        };
        AutomationProperties.SetName(pickButton, "选择强调色");
        AutomationProperties.SetHelpText(pickButton, "打开颜色选择器");
        pickButton.Click += (_, _) => OpenAccentColorPicker();
        Grid.SetColumn(pickButton, 3);
        accentGrid.Children.Add(pickButton);

        var resetButton = new WpfButton
        {
            Content = "恢复默认",
            Padding = new Thickness(12, 4, 12, 4),
            MinHeight = 30,
            MinWidth = 84,
        };
        AutomationProperties.SetName(resetButton, "恢复默认强调色");
        AutomationProperties.SetHelpText(resetButton, "恢复默认颜色和透明度");
        resetButton.Click += (_, _) =>
        {
            SetFollowAccent(true);
            SetOpacityPercent(62);
            ApplyLivePreviewIfValid();
        };
        Grid.SetColumn(resetButton, 4);
        accentGrid.Children.Add(resetButton);

        _accentTextBox.TextChanged += (_, _) =>
        {
            if (_changingColor) return;
            SetFollowAccent(false);
            ApplyLivePreviewIfValid();
        };
        _followAccent.Click += (_, _) =>
        {
            SetFollowAccent(_followAccent.IsChecked == true);
            ApplyLivePreviewIfValid();
        };
        accentCardBody.Children.Add(accentGrid);

        _accentValidationText = new TextBlock
        {
            Text = "请输入 #RRGGBB 格式的颜色",
            FontSize = 11,
            Margin = new Thickness(72, 6, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        SetResource(_accentValidationText, TextBlock.ForegroundProperty, "ValidationErrorBrush");
        accentCardBody.Children.Add(_accentValidationText);

        var opacityGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        opacityGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        opacityGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        opacityGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        opacityGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        opacityGrid.Children.Add(BuildLabel("选中强度"));

        _accentOpacityTextBox = new WpfTextBox
        {
            Text = Math.Round(_draft.AccentOpacity * 100).ToString("0"),
            Width = 72,
            MinHeight = 30,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "强调色透明度百分比，范围 18-100。按 Enter 或移开焦点后应用。",
        };
        AutomationProperties.SetName(_accentOpacityTextBox, "强调色透明度");
        AutomationProperties.SetHelpText(_accentOpacityTextBox, "输入 18 到 100 之间的百分比");
        Grid.SetColumn(_accentOpacityTextBox, 1);
        opacityGrid.Children.Add(_accentOpacityTextBox);

        var percentText = new TextBlock
        {
            Text = "%",
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetResource(percentText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        Grid.SetColumn(percentText, 2);
        opacityGrid.Children.Add(percentText);

        _intensity = new System.Windows.Controls.Slider
        {
            Minimum = 18, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
            Value = _draft.AccentOpacity * 100, Margin = new Thickness(16, 0, 0, 0),
            Style = (Style)FindResource("WorkbenchSlider"),
            VerticalAlignment = WpfVerticalAlignment.Center,
        };
        AutomationProperties.SetName(_intensity, "选中背景与光晕强度");
        _intensity.ValueChanged += (_, _) =>
        {
            if (_syncStrength) return;
            SetOpacityPercent(_intensity.Value);
            // Update the miniatures immediately; coalesce expensive repaints
            // of any large graphs behind this window while dragging.
            ApplyLivePreviewIfValid(deferCanvas: true);
        };
        Grid.SetColumn(_intensity, 3);
        opacityGrid.Children.Add(_intensity);
        accentCardBody.Children.Add(opacityGrid);

        var presetRow = new WrapPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
        };
        AddPresetButton(presetRow, "石墨", "#383D43");
        AddPresetButton(presetRow, "海蓝", "#226392");
        AddPresetButton(presetRow, "松石", "#087B72");
        AddPresetButton(presetRow, "松绿", "#28754E");
        AddPresetButton(presetRow, "苔青", "#6A793E");
        AddPresetButton(presetRow, "赭金", "#AC7326");
        AddPresetButton(presetRow, "豆沙", "#9D5B67");
        accentCardBody.Children.Insert(0, presetRow);
        var accentHelp = new TextBlock
        {
            Text = "强调色用于主操作、选中区域和焦点。过浅或过深的颜色会自动调整显示对比度。",
            Margin = new Thickness(0, 14, 0, 0), FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        SetResource(accentHelp, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        accentCardBody.Children.Add(accentHelp);

        var canvas = new WrapPanel { Margin = new Thickness(0, 17, 0, 0) };
        canvas.Children.Add(AppearanceChoice("画布背景", _draft.CanvasPattern,
            selected => _draft.CanvasPattern = selected, "点阵", "细网格", "纯色"));
        canvas.Children.Add(AppearanceChoice("节点色彩", _draft.NodeTint,
            selected => _draft.NodeTint = selected, "柔和", "标准", "鲜明"));
        interfacePage.Children.Add(canvas);
        var trace = AppearanceChoice("记录上限", (TraceCapacity)_draft.TraceLimit,
            selected => _draft.TraceLimit = (int)selected, "500", "2,000", "5,000", "10,000");
        trace.ToolTip = "全部运行共享上限（步）。超出后移除最旧步骤，固定的快照不受影响。";
        var retention = BuildFlatSection("运行记录", "全部批次共享上限。达到上限后，移出最早的步骤；固定快照不受影响。", out var retentionBody);
        retentionBody.Children.Add(trace);
        windowPage.Children.Add(retention);
        var hideExamples = new System.Windows.Controls.CheckBox
        {
            Content = "在资产浏览器隐藏内置案例入口（不影响帮助中心）",
            IsChecked = _draft.HideDemoFolder, Margin = new Thickness(0, 16, 0, 0)
        };
        hideExamples.Click += (_, _) =>
        {
            _draft.HideDemoFolder = hideExamples.IsChecked == true;
            UpdateApplyButtonState();
        };
        interfacePage.Children.Add(hideExamples);

        var closeSection = BuildFlatSection("关闭窗口时", "选择点击右上角关闭按钮后的行为。", out var closeSectionBody);
        _closeMinimizeRadio = BuildOptionRadio(
            "最小化到托盘",
            "窗口隐藏到托盘，程序继续运行，脚本热键仍然有效。",
            _draft.WindowCloseAction == AppWindowCloseAction.MinimizeToTray);
        _closeExitRadio = BuildOptionRadio(
            "退出应用",
            "退出程序；如果存在未保存内容，关闭前仍会提示保存。",
            _draft.WindowCloseAction == AppWindowCloseAction.ExitApplication);
        closeSectionBody.Children.Add(_closeMinimizeRadio);
        closeSectionBody.Children.Add(_closeExitRadio);
        windowPage.Children.Add(closeSection);

        var pageContent = new Grid();
        pageContent.Children.Add(interfacePage);
        pageContent.Children.Add(windowPage);
        pageContent.Children.Add(shortcutPage);
        pageScroll.Content = pageContent;
        windowPage.Visibility = Visibility.Collapsed;
        shortcutPage.Visibility = Visibility.Collapsed;
        SelectCategory(0, categoryNavigation, interfacePage, windowPage, shortcutPage);
        var categoryButtons = (categoryNavigation.Child as StackPanel)?.Children.OfType<WpfButton>().ToList() ?? [];
        if (categoryButtons.Count >= 3)
        {
            for (var index = 0; index < categoryButtons.Count; index++)
                KeyboardNavigation.SetTabIndex(categoryButtons[index], index + 1);
            foreach (var (button, index) in categoryButtons.Select((item, i) => (item, i)))
                button.Click += (_, _) =>
                {
                    SelectCategory(index, categoryNavigation, interfacePage, windowPage, shortcutPage);
                    pageScroll.ScrollToTop();
                };
        }

        PreviewKeyDown += SettingsWindow_PreviewKeyDown;

        Content = root;
        _darkThemeRadio.Checked += (_, _) => SelectTheme();
        _lightThemeRadio.Checked += (_, _) => SelectTheme();
        _closeMinimizeRadio.Checked += (_, _) => ApplyLivePreviewIfValid();
        _closeExitRadio.Checked += (_, _) => ApplyLivePreviewIfValid();
        _accentOpacityTextBox.LostFocus += (_, _) => CommitOpacityText();
        _accentOpacityTextBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;

            CommitOpacityText();
            e.Handled = true;
        };
        RefreshAccentPreview();
        UpdateThemeCards();
        UpdateApplyButtonState();
    }

    private StackPanel BuildShortcutPage()
    {
        var page = new StackPanel();
        page.Children.Add(BuildPageHeader("快捷键", "配置编辑器全局快捷键；脚本启动和停止热键仍在脚本设置中管理。"));
        var card = BuildCard("编辑器快捷键", "点击修改后按下组合键。Backspace 清空，Esc 取消。", out var body);
        var restore = new WpfButton
        {
            Content = "恢复默认快捷键",
            HorizontalAlignment = WpfHorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        restore.Click += (_, _) =>
        {
            _capturingShortcut = null;
            _draft.EditorShortcuts = ShortcutBindingService.CreateDefaults();
            foreach (var pair in _shortcutInputs) pair.Value.Text = _draft.EditorShortcuts[pair.Key];
            ValidateShortcutDraft();
        };
        body.Children.Add(restore);
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(134) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddShortcutHeader(grid, "功能", 0); AddShortcutHeader(grid, "当前快捷键", 1); AddShortcutHeader(grid, "操作", 2); AddShortcutHeader(grid, "状态", 3);
        int row = 1;
        foreach (var definition in ShortcutBindingService.Definitions)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var key = definition.Action.ToString();
            var name = new TextBlock
            {
                Text = definition.DisplayName,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = WpfHorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 5, 8, 5),
            };
            SetResource(name, TextBlock.ForegroundProperty, "EditorTextBrush"); Grid.SetRow(name, row); grid.Children.Add(name);
            var input = new WpfTextBox { Text = _draft.EditorShortcuts.TryGetValue(key, out var value) ? value : definition.DefaultGesture, IsReadOnly = true, MinHeight = 28, Margin = new Thickness(0, 3, 8, 3), ToolTip = "点击修改后按下快捷键；留空表示取消绑定" };
            InputMethod.SetIsInputMethodEnabled(input, false);
            AutomationProperties.SetName(input, $"{definition.DisplayName}快捷键");
            AutomationProperties.SetHelpText(input, "点击设置并按下组合键，Backspace 清空");
            input.PreviewMouseDown += (_, _) => BeginShortcutCapture(key, input);
            input.LostKeyboardFocus += (_, _) =>
            {
                if (_capturingShortcut != key) return;
                _capturingShortcut = null;
                ValidateShortcutDraft();
            };
            Grid.SetColumn(input, 1); Grid.SetRow(input, row); grid.Children.Add(input); _shortcutInputs[key] = input;
            var set = new WpfButton { Content = "修改", MinWidth = 58, Margin = new Thickness(0, 3, 6, 3), ToolTip = "按键后自动完成设置" };
            set.Click += (_, _) => BeginShortcutCapture(key, input); Grid.SetColumn(set, 2); Grid.SetRow(set, row); grid.Children.Add(set);
            var error = new TextBlock
            {
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = WpfHorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Left,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 3, 0, 3),
            };
            SetResource(error, TextBlock.ForegroundProperty, "ValidationErrorBrush"); Grid.SetColumn(error, 3); Grid.SetRow(error, row); grid.Children.Add(error); _shortcutErrors[key] = error;
            row++;
        }
        body.Children.Add(grid); page.Children.Add(card); ValidateShortcutDraft(); return page;
    }

    private static void AddShortcutHeader(Grid grid, string text, int column)
    {
        var header = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
            Margin = new Thickness(0, 0, 0, 4),
        };
        Grid.SetColumn(header, column); Grid.SetRow(header, 0); grid.Children.Add(header);
    }

    private void BeginShortcutCapture(string key, WpfTextBox input)
    {
        if (Owner is MainWindow { IsExecuting: true })
        {
            _capturingShortcut = null;
            if (_shortcutErrors.TryGetValue(key, out var message)) message.Text = "请先停止运行再修改快捷键";
            return;
        }
        input.Focus();
        input.SelectAll();
        _capturingShortcut = key;
        if (_shortcutErrors.TryGetValue(key, out var error)) error.Text = "请按下组合键，Esc 取消，Backspace 清空";
    }

    private void SettingsWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_capturingShortcut is null)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            return;
        }
        if (!_shortcutInputs.TryGetValue(_capturingShortcut, out var input)) return;
        var key = CommandInput.ForCapture(e);
        if (key == Key.None) { e.Handled = true; return; }
        if (key == Key.Escape) { _capturingShortcut = null; ValidateShortcutDraft(); e.Handled = true; return; }
        if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            input.Text = string.Empty;
            _draft.EditorShortcuts[_capturingShortcut] = string.Empty;
            _capturingShortcut = null;
            ValidateShortcutDraft();
            e.Handled = true;
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var gesture = new ShortcutGesture(key, Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows));
        var text = ShortcutBindingService.Format(gesture);
        input.Text = text; _draft.EditorShortcuts[_capturingShortcut] = text; _capturingShortcut = null; ValidateShortcutDraft(); e.Handled = true;
    }

    private void ValidateShortcutDraft()
    {
        if (_shortcutErrors.Count == 0) return;
        var conflicts = ShortcutBindingService.FindConflicts(_draft.EditorShortcuts);
        foreach (var definition in ShortcutBindingService.Definitions)
        {
            var key = definition.Action.ToString();
            _shortcutErrors[key].Text = conflicts.TryGetValue(key, out var message) ? message : string.Empty;
        }
        UpdateApplyButtonState();
    }

    private Border BuildThemeChoiceCard(string title, string subtitle, WorkflowPreview preview, WpfRadioButton option)
    {
        var content = new StackPanel();
        var card = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5),
            Padding = new Thickness(8), Cursor = WpfCursors.Hand, Child = content,
            ToolTip = $"切换到{title}主题",
        };
        content.Children.Add(preview);
        option.Content = $"{title}   ·   {subtitle}";
        option.FontSize = 13;
        option.FontWeight = FontWeights.SemiBold;
        option.Margin = new Thickness(0, 9, 0, 2);
        AutomationProperties.SetName(option, title + "主题");
        content.Children.Add(option);
        card.MouseLeftButtonUp += (_, e) =>
        {
            option.Focus();
            option.IsChecked = true;
            e.Handled = true;
        };
        return card;
    }

    private enum TraceCapacity { Small = 500, Standard = 2000, Large = 5000, Extended = 10000 }

    private FrameworkElement AppearanceChoice<T>(string title, T current, Action<T> change, params string[] labels)
        where T : struct, Enum
    {
        var group = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            Margin = new Thickness(0, 0, 22, 8),
        };
        var label = BuildLabel(title);
        label.Width = 72;
        group.Children.Add(label);
        var options = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var shell = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(3), Child = options };
        SetResource(shell, Border.BackgroundProperty, "InputBackgroundBrush");
        group.Children.Add(shell);
        int index = 0;
        foreach (var item in Enum.GetValues<T>())
        {
            var option = new WpfRadioButton
            {
                Style = (Style)FindResource("AppearanceSegment"), GroupName = typeof(T).Name, Tag = item,
                Content = labels[index++], IsChecked = current.Equals(item),
            };
            AutomationProperties.SetName(option, $"{title}：{option.Content}");
            option.Checked += (_, _) => { change(item); ApplyLivePreviewIfValid(); };
            options.Children.Add(option);
        }
        return group;
    }

    private void SelectTheme()
    {
        _draft.ThemeMode = _lightThemeRadio.IsChecked == true ? AppThemeMode.Light : AppThemeMode.Dark;
        if (_draft.FollowThemeAccent == true) SetFollowAccent(true);
        ApplyLivePreviewIfValid();
    }

    private void SetFollowAccent(bool follow)
    {
        _draft.FollowThemeAccent = follow;
        _followAccent.IsChecked = follow;
        if (!follow) return;
        _changingColor = true;
        try { _accentTextBox.Text = AppThemeService.DefaultAccent(_draft.ThemeMode); }
        finally { _changingColor = false; }
    }

    private Border BuildTitleBar()
    {
        var titleBar = new Border
        {
            Padding = new Thickness(20, 10, 12, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(14, 14, 0, 0),
        };
        SetResource(titleBar, Border.BackgroundProperty, "EditorPanelElevatedBrush");
        SetResource(titleBar, Border.BorderBrushProperty, "EditorPanelBorderBrush");
        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "工作台设置", FontSize = 16, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetResource(title, TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        grid.Children.Add(title);

        var closeButton = new WpfButton
        {
            Content = "×",
            Style = (Style)FindResource("PlainAction"),
            Width = 34,
            Height = 30,
            Padding = new Thickness(0),
            FontSize = 18,
            ToolTip = "关闭设置",
        };
        AutomationProperties.SetName(closeButton, "关闭设置");
        AutomationProperties.SetHelpText(closeButton, "关闭设置窗口");
        closeButton.Click += (_, _) => Close();
        Grid.SetColumn(closeButton, 1);
        grid.Children.Add(closeButton);

        titleBar.Child = grid;
        return titleBar;
    }

    private Border BuildButtonBar()
    {
        var bar = new Border
        {
            Padding = new Thickness(18, 10, 18, 14),
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        SetResource(bar, Border.BackgroundProperty, "EditorPanelElevatedBrush");
        SetResource(bar, Border.BorderBrushProperty, "EditorPanelBorderBrush");

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _settingsStatusText = new TextBlock
        {
            Text = "主题即时预览。应用后保存，直接关闭则还原。",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetResource(_settingsStatusText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        layout.Children.Add(_settingsStatusText);

        var applyButton = new WpfButton
        {
            Content = "应用并关闭",
            Style = (Style)FindResource("PrimaryAction"),
            MinWidth = 112,
            Height = 32,
            Margin = new Thickness(16, 0, 0, 0),
        };
        AutomationProperties.SetName(applyButton, "应用并关闭");
        AutomationProperties.SetHelpText(applyButton, "应用当前设置并关闭窗口");
        applyButton.Click += (_, _) =>
        {
            if (ApplyDraft())
            {
                Close();
            }
        };
        _applyButton = applyButton;
        Grid.SetColumn(applyButton, 1);
        layout.Children.Add(applyButton);

        bar.Child = layout;
        return bar;
    }

    private StackPanel BuildCard(string title, string description, out StackPanel body)
    {
        body = new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Child = body,
        };
        SetResource(border, Border.BackgroundProperty, "EditorPanelCardBrush");
        SetResource(border, Border.BorderBrushProperty, "EditorPanelBorderBrush");

        var wrapper = new StackPanel();
        wrapper.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
        });
        SetResource(wrapper.Children[0], TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        wrapper.Children.Add(new TextBlock
        {
            Text = description,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 5, 0, 0),
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
        });
        SetResource(wrapper.Children[1], TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        wrapper.Children.Add(border);

        var outer = new StackPanel();
        outer.Children.Add(wrapper);
        return outer;
    }

    private StackPanel BuildFlatSection(string title, string description, out StackPanel body)
    {
        body = new StackPanel
        {
            Margin = new Thickness(0, 10, 0, 0),
        };

        var section = new StackPanel();
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
        };
        SetResource(titleText, TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        section.Children.Add(titleText);

        var descriptionText = new TextBlock
        {
            Text = description,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
        };
        SetResource(descriptionText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        section.Children.Add(descriptionText);
        section.Children.Add(body);
        return section;
    }

    private StackPanel BuildPageHeader(string title, string description)
    {
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 17) };
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
        };
        SetResource(titleText, TextBlock.ForegroundProperty, "EditorTextBrightBrush");
        header.Children.Add(titleText);

        var descriptionText = new TextBlock
        {
            Text = description,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left,
        };
        SetResource(descriptionText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        header.Children.Add(descriptionText);
        return header;
    }

    private Border BuildCategoryNavigation()
    {
        var border = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12, 19, 12, 8) };
        SetResource(border, Border.BackgroundProperty, "EditorPanelBackgroundBrush");
        SetResource(border, Border.BorderBrushProperty, "EditorPanelBorderBrush");
        var navigation = new StackPanel();
        navigation.Children.Add(CreateCategoryButton("界面", "主题与颜色", "Sun"));
        navigation.Children.Add(CreateCategoryButton("运行与窗口", "运行记录与后台运行", "Window"));
        navigation.Children.Add(CreateCategoryButton("快捷键", "编辑和检查组合键", "Keys"));
        border.Child = navigation;
        return border;
    }

    private WpfButton CreateCategoryButton(string title, string description, string icon)
    {
        var content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var button = new WpfButton
        {
            Content = content, Tag = title, ToolTip = description, HorizontalContentAlignment = WpfHorizontalAlignment.Left,
            Padding = new Thickness(13, 8, 13, 8), Margin = new Thickness(0, 0, 0, 5),
            FontSize = 13, MinHeight = 39, BorderThickness = new Thickness(0),
        };
        var art = new System.Windows.Shapes.Path { Data = (Geometry)FindResource("Glyph." + icon),
            Style = (Style)FindResource("OutlineGlyph"), Width = 15, Height = 15 };
        var caption = new TextBlock { Text = title == "界面" ? "外观" : title, Margin = new Thickness(10,0,0,0),
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        art.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = button });
        caption.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = button });
        content.Children.Add(art);
        content.Children.Add(caption);
        AutomationProperties.SetName(button, title);
        return button;
    }

    private void SelectCategory(int index, Border navigation, UIElement interfacePage, UIElement windowPage, UIElement shortcutPage)
    {
        var buttons = (navigation.Child as StackPanel)?.Children.OfType<WpfButton>().ToList() ?? [];
        for (int i = 0; i < buttons.Count; i++)
        {
            bool selected = i == index;
            System.Windows.Controls.Primitives.Selector.SetIsSelected(buttons[i], selected);
            SetResource(buttons[i], WpfButton.BackgroundProperty, selected ? "EditorListSelectedBrush" : "EditorPanelBackgroundBrush");
            SetResource(buttons[i], WpfButton.BorderBrushProperty, selected ? "EditorSelectedBorderBrush" : "EditorPanelBorderBrush");
            SetResource(buttons[i], WpfButton.ForegroundProperty, selected ? "EditorSelectedAccentBrush" : "EditorTextBrush");
            buttons[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;

        }

        interfacePage.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        windowPage.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        shortcutPage.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

    }

    private void UpdateThemeCards()
    {
        SetResource(_darkThemeCard, Border.BorderBrushProperty, _darkThemeRadio.IsChecked == true ? "EditorSelectedAccentBrush" : "EditorPanelBorderBrush");
        SetResource(_lightThemeCard, Border.BorderBrushProperty, _lightThemeRadio.IsChecked == true ? "EditorSelectedAccentBrush" : "EditorPanelBorderBrush");
        SetResource(_darkThemeCard, Border.BackgroundProperty, _darkThemeRadio.IsChecked == true ? "EditorSectionHeaderAccentBrush" : "EditorFieldCardBrush");
        SetResource(_lightThemeCard, Border.BackgroundProperty, _lightThemeRadio.IsChecked == true ? "EditorSectionHeaderAccentBrush" : "EditorFieldCardBrush");
    }

    private TextBlock BuildLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = WpfHorizontalAlignment.Left,
        };
        SetResource(label, TextBlock.ForegroundProperty, "EditorTextBrush");
        return label;
    }

    private WpfRadioButton BuildOptionRadio(string title, string description, bool isChecked)
    {
        var indicator = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = WpfBrushes.Transparent,
        };
        var stack = new StackPanel();
        var titleText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Left,
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        SetResource(titleText, TextBlock.ForegroundProperty, "EditorTextBrush");
        var descriptionText = new TextBlock
        {
            Text = description,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            TextAlignment = TextAlignment.Left,
            HorizontalAlignment = WpfHorizontalAlignment.Stretch,
        };
        SetResource(descriptionText, TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        stack.Children.Add(titleText);
        stack.Children.Add(descriptionText);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(indicator, 0);
        Grid.SetColumn(stack, 2);
        content.Children.Add(indicator);
        content.Children.Add(stack);

        var radio = new WpfRadioButton
        {
            Content = content,
            IsChecked = isChecked,
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(8, 8, 8, 8),
            MinHeight = 56,
            ToolTip = description,
            HorizontalContentAlignment = WpfHorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Tag = indicator,
        };
        AutomationProperties.SetName(radio, title);
        AutomationProperties.SetHelpText(radio, description);
        SetResource(radio, WpfRadioButton.BackgroundProperty, "EditorPanelBackgroundBrush");
        SetResource(radio, WpfRadioButton.BorderBrushProperty, "EditorPanelBackgroundBrush");
        SetResource(radio, System.Windows.Controls.Control.ForegroundProperty, "EditorTextBrush");
        radio.Checked += (_, _) => UpdateOptionRadioVisual(radio);
        radio.Unchecked += (_, _) => UpdateOptionRadioVisual(radio);
        UpdateOptionRadioVisual(radio);
        return radio;
    }

    private void UpdateOptionRadioVisual(WpfRadioButton radio)
    {
        bool selected = radio.IsChecked == true;
        SetResource(radio, WpfRadioButton.BackgroundProperty, selected ? "EditorListSelectedBrush" : "EditorPanelBackgroundBrush");
        SetResource(radio, WpfRadioButton.BorderBrushProperty, selected ? "EditorSelectedBorderBrush" : "EditorPanelBackgroundBrush");
        if (radio.Tag is Border indicator)
            SetResource(indicator, Border.BackgroundProperty, selected ? "EditorSelectedBorderBrush" : "EditorPanelBackgroundBrush");

        if (radio.Content is Grid content && content.Children.OfType<StackPanel>().FirstOrDefault() is { } text
            && text.Children.Count >= 2)
        {
            SetResource(text.Children[0], TextBlock.ForegroundProperty, selected ? "EditorSelectionTextBrush" : "EditorTextBrush");
            SetResource(text.Children[1], TextBlock.ForegroundProperty, selected ? "EditorSelectionTextBrush" : "EditorMutedTextBrush");
        }
    }

    private void AddPresetButton(WpfPanel parent, string label, string color)
    {
        var dot = new Ellipse { Width = 21, Height = 21, Fill = BrushFrom(color) };
        var button = new WpfButton
        {
            Content = dot,
            Width = 36, Height = 36, Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 7, 0), Tag = color,
            ToolTip = $"{label}  {color}",
        };
        AutomationProperties.SetName(button, $"强调色：{label}");
        button.Click += (_, _) =>
        {
            SetFollowAccent(false);
            _accentTextBox.Text = color;
            ApplyLivePreviewIfValid();
        };
        _presets.Add((button, color));
        parent.Children.Add(button);
    }

    private bool ApplyDraft()
    {
        if (!AppThemeService.TryParseColor(_accentTextBox.Text, out var accent))
        {
            SetAccentValidation(true);
            _accentTextBox.Focus();
            return false;
        }

        SetAccentValidation(false);
        _draft.ThemeMode = _lightThemeRadio.IsChecked == true ? AppThemeMode.Light : AppThemeMode.Dark;
        _draft.AccentColor = AppThemeService.ToHex(accent);
        _draft.AccentOpacity = ReadAccentOpacity();
        _draft.WindowCloseAction = ReadWindowCloseAction();
        _draft.Normalize();
        var shortcutConflicts = ShortcutBindingService.FindConflicts(_draft.EditorShortcuts);
        if (shortcutConflicts.Count > 0)
        {
            ValidateShortcutDraft();
            return false;
        }
        _changingColor = true;
        try { _accentTextBox.Text = _draft.AccentColor; }
        finally { _changingColor = false; }
        SetOpacityPercent(_draft.AccentOpacity * 100);
        _applied = _apply(_draft.Clone());
        return _applied;
    }

    private void ApplyLivePreviewIfValid(bool deferCanvas = false)
    {
        _previewTimer.Stop();
        RefreshAccentPreview();
        UpdateThemeCards();
        if (!AppThemeService.TryParseColor(_accentTextBox.Text, out var accent))
        {
            SetAccentValidation(true);
            UpdateApplyButtonState();
            return;
        }

        SetAccentValidation(false);
        _draft.ThemeMode = _lightThemeRadio.IsChecked == true ? AppThemeMode.Light : AppThemeMode.Dark;
        _draft.AccentColor = AppThemeService.ToHex(accent);
        _draft.AccentOpacity = ReadAccentOpacity();
        _draft.WindowCloseAction = ReadWindowCloseAction();
        _draft.Normalize();
        _previewed = true;
        if (deferCanvas) _previewTimer.Start();
        else AppThemeService.Apply(_draft);
        ValidateShortcutDraft();
        UpdateApplyButtonState();
    }

    private void UpdateApplyButtonState()
    {
        if (_applyButton is null || _accentTextBox is null)
            return;

        bool validColor = AppThemeService.TryParseColor(_accentTextBox.Text, out _);
        bool changed = validColor
            && (_draft.ThemeMode != _baselineSettings.ThemeMode
                || _draft.HideDemoFolder != _baselineSettings.HideDemoFolder
                || _draft.TraceLimit != _baselineSettings.TraceLimit
                || _draft.NodeTint != _baselineSettings.NodeTint
            || _draft.CanvasPattern != _baselineSettings.CanvasPattern
            || _draft.FollowThemeAccent != _baselineSettings.FollowThemeAccent
                || !string.Equals(_draft.AccentColor, _baselineSettings.AccentColor, StringComparison.OrdinalIgnoreCase)
                || Math.Abs(_draft.AccentOpacity - _baselineSettings.AccentOpacity) > 0.0001
            || _draft.WindowCloseAction != _baselineSettings.WindowCloseAction
            || !ShortcutMapsEqual(_draft.EditorShortcuts, _baselineSettings.EditorShortcuts));
        bool hasConflict = ShortcutBindingService.FindConflicts(_draft.EditorShortcuts).Count > 0;
        _applyButton.IsEnabled = changed && !hasConflict;
        _applyButton.ToolTip = !validColor
            ? "请先修正强调色格式"
            : hasConflict ? "请先解决快捷键冲突"
            : changed ? "应用设置并关闭" : "没有待应用的设置变更";
        if (_settingsStatusText is not null)
        {
            _settingsStatusText.Text = !validColor
                ? "强调色格式无效，请修正后应用。"
                : hasConflict ? "快捷键存在冲突，请修改后再应用。"
                : changed ? "主题即时预览。应用后保存，直接关闭则还原。" : "当前设置已保存。";
            SetResource(_settingsStatusText, TextBlock.ForegroundProperty, !validColor ? "ValidationErrorBrush" : "EditorMutedTextBrush");
        }
    }

    private static bool ShortcutMapsEqual(IReadOnlyDictionary<string, string>? left, IReadOnlyDictionary<string, string>? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && string.Equals(pair.Value, value, StringComparison.OrdinalIgnoreCase));
    }

    private void SetAccentValidation(bool invalid)
    {
        _accentValidationText.Visibility = invalid ? Visibility.Visible : Visibility.Collapsed;
        SetResource(_accentTextBox, System.Windows.Controls.Control.BorderBrushProperty, invalid ? "ValidationErrorBrush" : "InputBorderBrush");
    }

    private void RefreshAccentPreview()
    {
        if (AppThemeService.TryParseColor(_accentTextBox.Text, out var color))
        {
            string hex = AppThemeService.ToHex(color);
            _accentPreview.Fill = BrushFrom(hex);
            string? custom = _draft.FollowThemeAccent == true ? null : hex;
            _darkSample.ShowTheme(AppThemeMode.Dark, custom, ReadAccentOpacity(), _draft.CanvasPattern, _draft.NodeTint);
            _lightSample.ShowTheme(AppThemeMode.Light, custom, ReadAccentOpacity(), _draft.CanvasPattern, _draft.NodeTint);
            foreach (var item in _presets)
            {
                bool active = item.Color == custom;
                System.Windows.Controls.Primitives.Selector.SetIsSelected(item.Button, active);
                SetResource(item.Button, WpfButton.BorderBrushProperty, active ? "EditorSelectedAccentBrush" : "EditorPanelBorderBrush");
                SetResource(item.Button, WpfButton.BackgroundProperty, active ? "EditorListSelectedBrush" : "EditorPanelElevatedBrush");
            }
        }
        else
        {
            _accentPreview.Fill = WpfBrushes.Transparent;
        }
    }

    private void OpenAccentColorPicker()
    {
        var picker = new AccentColorPickerWindow(this, _accentTextBox.Text);
        if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedColorHex))
        {
            _accentTextBox.Text = picker.SelectedColorHex;
            ApplyLivePreviewIfValid();
        }
    }

    private static void SetResource(DependencyObject target, DependencyProperty property, string key)
    {
        if (target is FrameworkElement element)
        {
            element.SetResourceReference(property, key);
        }
        else if (target is FrameworkContentElement contentElement)
        {
            contentElement.SetResourceReference(property, key);
        }
    }

    private static SolidColorBrush BrushFrom(string value)
    {
        return AppThemeService.TryParseColor(value, out var color)
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);
    }

    private double ReadAccentOpacity()
    {
        if (double.TryParse(_accentOpacityTextBox.Text.Trim(), out var textPercent) && double.IsFinite(textPercent))
            return Math.Clamp(textPercent / 100.0, 0.18, 1.0);

        return Math.Clamp(_draft.AccentOpacity, 0.18, 1.0);
    }

    private AppWindowCloseAction ReadWindowCloseAction()
    {
        return _closeExitRadio.IsChecked == true
            ? AppWindowCloseAction.ExitApplication
            : AppWindowCloseAction.MinimizeToTray;
    }

    private void SetOpacityPercent(double percent)
    {
        var clamped = Math.Clamp(percent, 18, 100);
        _accentOpacityTextBox.Text = Math.Round(clamped).ToString("0");
        _syncStrength = true;
        try { _intensity.Value = clamped; }
        finally { _syncStrength = false; }
    }

    private void CommitOpacityText()
    {
        if (!double.TryParse(_accentOpacityTextBox.Text.Trim(), out var percent) || !double.IsFinite(percent))
        {
            SetOpacityPercent(_draft.AccentOpacity * 100);
            RefreshAccentPreview();
            return;
        }

        SetOpacityPercent(percent);
        ApplyLivePreviewIfValid();
    }
}
