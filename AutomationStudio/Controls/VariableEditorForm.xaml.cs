using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Controls;

/// <summary>A private draft. Opening, navigating and cancelling never writes
/// to the graph. The caller publishes the complete result in one command.</summary>
public partial class VariableEditorForm : System.Windows.Controls.UserControl
{
    private sealed record Choice(PinKind Kind, string Label)
    {
        public SolidColorBrush Color => PinBrushes.ForKind(Kind);
    }
    private sealed class Row : ObservableObject
    {
        public bool IsColor { get; init; }
        private int _index;
        public int Index { get => _index; set => SetProperty(ref _index, value); }
        public string Text { get; set; } = "";
    }
    private sealed record Draft(int Mode, string Text, string[]? Rows);
    private readonly Dictionary<PinKind, Draft> _drafts = [];
    private readonly ObservableCollection<Row> _rows = [];
    private readonly bool _literalOnly;
    private readonly Func<VariableBinding, string?>? _check;
    private PinKind _kind;
    private int _mode;
    private bool _sync = true;
    private bool _scheduled;
    public bool Inline { get; }
    private readonly VariableBinding? _baseline;
    internal event Action<VariableBinding>? Accepted;
    internal event Action? Canceled;
    internal event Action? DialogSizeChanged;
    internal double DialogHeight { get; private set; }
    internal bool HasChanges { get; private set; }
    internal bool Pending => Inline && (HasChanges || _scheduled);
    internal bool Choosing => TypeBox.IsDropDownOpen || ScopeBox.IsDropDownOpen || BoolBox.IsDropDownOpen;

    private static string TypeName(PinKind kind) => kind switch
    {
        PinKind.Integer => "整数  ·  Int",
        PinKind.Float => "浮点数  ·  Float",
        PinKind.String => "文本  ·  String",
        PinKind.Boolean => "布尔  ·  Bool",
        PinKind.Vector2D => "坐标  ·  X, Y",
        PinKind.Color => "颜色  ·  RGB",
        PinKind.Array => "通用数组  ·  JSON",
        _ => VariableBinding.TypeLabel(kind)
    };

    internal VariableEditorForm(VariableBinding initial, string heading,
        Func<VariableBinding, string?>? check = null, bool literalOnly = false, bool allowScript = true,
        bool lockType = false, bool creating = false, bool inline = false)
    {
        Inline = inline;
        _literalOnly = literalOnly;
        _check = check;
        InitializeComponent();
        _kind = initial.Type;
        Heading.Text = heading;
        Confirm.Content = creating ? "创建变量" : "保存";
        DefinitionFields.Visibility = literalOnly ? Visibility.Collapsed : Visibility.Visible;
        ItemHeading.Text = literalOnly ? VariableBinding.TypeLabel(_kind) : "初始元素";
        Elements.ItemsSource = _rows;
        NameBox.Text = initial.Name;
        ScopeBox.SelectedIndex = (int)initial.Scope;
        ScopeBox.IsEnabled = allowScript;
        if (!allowScript) ScopeBox.ToolTip = "脚本变量请在主事件图创建。";
        PinKind[] kinds = [PinKind.Integer, PinKind.Float, PinKind.String, PinKind.Boolean,
            PinKind.Vector2D, PinKind.Color, PinKind.Rect, PinKind.DateTime, PinKind.Window, PinKind.Image, PinKind.Array];
        TypeBox.ItemsSource = kinds.Select(k => new Choice(k, TypeName(k))).ToArray();
        var scalar = ArrayKinds.IsTyped(_kind) ? ArrayKinds.Element(_kind) : _kind;
        TypeBox.SelectedItem = TypeBox.Items.OfType<Choice>().Single(c => c.Kind == scalar);
        TypeBox.IsEnabled = !lockType;
        if (lockType) TypeBox.ToolTip = "已有节点引用该类型。请先移除相关读写节点。";
        AsArray.IsChecked = ArrayKinds.IsArray(_kind);
        _drafts[_kind] = new(_kind == PinKind.Array ? 2 : 0, initial.Literal, null);
        if (inline) ConfigureInline();
        LoadDraft();
        _sync = false;
        _baseline = ValidateDraft(initializing: true);
        if (inline) return;

        Loaded += (_, _) =>
        {
            if (!_literalOnly) { NameBox.Focus(); NameBox.SelectAll(); }
            else if (_mode == 0 && _rows.Count > 0) FocusRow(0);
            else if (_mode != 0) Raw.Focus();
            else AddRow.Focus();
        };
    }

    // Keep the same controls and draft in the dialog and compact sidebar. Resizing
    // changes grid placement only, so focus, edits and array selection survive.
    private void ConfigureInline()
    {
        Shell.Background = System.Windows.Media.Brushes.Transparent;
        Shell.BorderThickness = new Thickness(0);
        Header.Visibility = Footer.Visibility = TypeLabel.Visibility = NameLabel.Visibility = Visibility.Collapsed;
        NameBox.Style = (Style)FindResource("CompactTitle");
        NameBox.MinHeight = 36;
        EditName.Visibility = TypeMarker.Visibility = TypeDivider.Visibility = ScopeNote.Visibility = Visibility.Visible;
        InitialBack.Visibility = Visibility.Visible;
        DefinitionFields.Margin = new Thickness(12, 9, 12, 0);
        Grid.SetColumnSpan(NameRow, 2);
        NameRow.Margin = new Thickness(0, 0, 0, 7);
        Grid.SetColumnSpan(TypeRow, 2);
        Grid.SetColumn(ArraySlot, 0);
        Grid.SetColumnSpan(ArraySlot, 2);
        Grid.SetRow(ScopeRow, 3);
        Grid.SetColumn(ScopeRow, 0);
        Grid.SetColumnSpan(ScopeRow, 2);
        ScopeRow.Margin = new Thickness(0, 9, 0, 8);
        ScopeBox.TabIndex = 3;
        NameBox.TabIndex = 0;
        TypeBox.TabIndex = 1;
        AsArray.TabIndex = 2;
        ((ComboBoxItem)ScopeBox.Items[0]).Content = "局部变量";
        ((ComboBoxItem)ScopeBox.Items[1]).Content = "脚本变量";
        TypeBox.DisplayMemberPath = "";
        TypeBox.ItemTemplate = (DataTemplate)FindResource("CompactTypeItem");
        TypeBox.Style = ScopeBox.Style = BoolBox.Style = (Style)FindResource("CompactSelect");
        TypeCaption.Text = "类型";
        foreach (var label in new[] { TypeCaption, ScopeLabel, InitialLabel })
        {
            label.SetResourceReference(ForegroundProperty, "EditorTextBrush");
            label.FontSize = 15;
            label.Margin = new Thickness(0);
            label.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(label, Dock.Left);
        }
        AsArray.Style = (Style)FindResource("CompactArray");
        AsArray.Height = 36;
        AsArray.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        ArraySlot.LastChildFill = false;
        ToolTipService.SetShowOnDisabled(TypeBox, true);
        ToolTipService.SetShowOnDisabled(AsArray, true);
        ToolTipService.SetShowOnDisabled(ScopeBox, true);
        if (!TypeBox.IsEnabled) AsArray.ToolTip = TypeBox.ToolTip;
        ValueArea.Margin = new Thickness(0);
        ScalarEditor.Margin = new Thickness(12, 9, 12, 9);
        ArrayEditor.Margin = new Thickness(12, 11, 12, 9);
        ScalarHint.FontSize = ArrayHint.FontSize = 14;
        ItemHeading.FontSize = CountLabel.FontSize = 14;
        Raw.FontSize = 15;
        InitialLabel.SetResourceReference(ForegroundProperty, "EditorTextBrightBrush");
        InitialLabel.FontWeight = FontWeights.SemiBold;
        ScalarBox.MinHeight = BoolBox.MinHeight = 36;
        ScalarBox.Style = (Style)FindResource("CompactInput");
        ScalarBox.VerticalContentAlignment = VerticalAlignment.Center;
        ScalarBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        ModeButtons.SetValue(DockPanel.DockProperty, Dock.Top);
        ModeButtons.Margin = new Thickness(0, 0, 0, 8);
        Message.Margin = new Thickness(12, 7, 12, 6);
        Message.FontSize = 14;
        Message.MaxHeight = double.PositiveInfinity;
        Actions.Padding = new Thickness(12, 7, 12, 8);
        Cancel.Content = "还原";
        Cancel.ToolTip = "放弃本次输入 · Esc";
        Confirm.Content = "应用修改";
        SizeChanged += (_, e) => { if (e.WidthChanged) ArrangeInline(e.NewSize.Width); };
    }

    private void ArrangeInline(double width)
    {
        bool narrow = width < 344;
        double label = Math.Clamp((width - 24) * .22, 64, 106);
        TypeCaption.Width = ScopeLabel.Width = label;
        TypeRow.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 88, 10);
        Grid.SetRow(ArraySlot, narrow ? 2 : 1);
        Grid.SetRow(TypeDivider, narrow ? 2 : 1);
        ArraySlot.Margin = narrow ? new Thickness(label, 7, 0, 10) : new Thickness(0, 0, 0, 10);
        ArraySlot.HorizontalAlignment = narrow ? System.Windows.HorizontalAlignment.Stretch : System.Windows.HorizontalAlignment.Right;
        AsArray.Width = narrow ? Math.Max(78, width - 24 - label) : 80;
        bool stackValue = _kind == PinKind.String || (_kind == PinKind.Color && width < 380);
        DockPanel.SetDock(InitialLabel, stackValue ? Dock.Top : Dock.Left);
        InitialLabel.Width = stackValue ? double.NaN : label;
        InitialLabel.Margin = new Thickness(0, 0, 0, stackValue ? 7 : 0);
        ScalarBox.VerticalContentAlignment = _kind == PinKind.String ? VerticalAlignment.Top : VerticalAlignment.Center;
    }

    private void EditName_Click(object sender, RoutedEventArgs e)
    {
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void TypeChanged(object sender, RoutedEventArgs args)
    {
        if (_sync || TypeBox.SelectedItem is not Choice type) return;
        _sync = true;
        try
        {
            _drafts[_kind] = _mode == 0 && ArrayKinds.IsTyped(_kind)
                ? new Draft(0, "", _rows.Select(row => row.Text).ToArray())
                : new Draft(_mode, ArrayKinds.IsArray(_kind) ? Raw.Text : ScalarText(), null);
            bool supports = ArrayKinds.IsTyped(ArrayKinds.FromElement(type.Kind));
            if (!supports) AsArray.IsChecked = type.Kind == PinKind.Array;
            _kind = supports && AsArray.IsChecked == true ? ArrayKinds.FromElement(type.Kind) : type.Kind;
            LoadDraft();
        }
        finally { _sync = false; }
        ValidateDraft();
    }

    private void LoadDraft()
    {
        bool array = ArrayKinds.IsArray(_kind);
        bool typed = ArrayKinds.IsTyped(_kind);
        var choice = (Choice)TypeBox.SelectedItem;
        AsArray.IsEnabled = TypeBox.IsEnabled && ArrayKinds.IsTyped(ArrayKinds.FromElement(choice.Kind));
        TypeLabel.Text = VariableBinding.TypeLabel(_kind);
        ScalarEditor.Visibility = array ? Visibility.Collapsed : Visibility.Visible;
        ArrayEditor.Visibility = array ? Visibility.Visible : Visibility.Collapsed;
        if (Inline)
        {
            ValueArea.Height = array ? 350 : _kind == PinKind.String ? 148 : double.NaN;
            TypeMarker.Fill = PinBrushes.ForKind(_kind);
            ArrangeInline(ActualWidth);
            if (TypeBox.IsEnabled) TypeBox.ToolTip = TypeLabel.Text;
            ScalarHint.Visibility = _kind is PinKind.Float or PinKind.Integer or PinKind.Boolean or PinKind.Color
                ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            double available = SystemParameters.WorkArea.Height - 36;
            MinHeight = Math.Min(Math.Max(356, available), array ? _literalOnly ? 360 : 498 : 365);
            DialogHeight = Math.Clamp(array ? _literalOnly ? 512 : 650 : 400, MinHeight, Math.Max(MinHeight, available));
            DialogSizeChanged?.Invoke();
        }
        var draft = _drafts.GetValueOrDefault(_kind) ?? new Draft(typed ? 0 : 2, VariableBinding.Default(_kind), null);
        if (array)
        {
            RowsMode.Visibility = LinesMode.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
            _mode = draft.Mode;
            if (draft.Rows is not null) LoadRows(draft.Rows);
            else if (_mode == 0)
            {
                try { LoadRows(AsRows(ArrayValue.Parse(_kind, draft.Text))); }
                catch (FormatException) { _mode = 2; Raw.Text = draft.Text; }
            }
            else Raw.Text = draft.Text;
            ShowMode();
        }
        else
        {
            bool boolean = _kind == PinKind.Boolean;
            bool text = _kind == PinKind.String;
            BoolBox.Visibility = boolean ? Visibility.Visible : Visibility.Collapsed;
            ScalarField.Active = _kind == PinKind.Color;
            ScalarField.Visibility = boolean ? Visibility.Collapsed : Visibility.Visible;
            ScalarBox.Visibility = boolean ? Visibility.Collapsed : Visibility.Visible;
            ScalarBox.AcceptsReturn = text;
            ScalarBox.TextWrapping = text ? TextWrapping.Wrap : TextWrapping.NoWrap;
            ScalarBox.VerticalAlignment = text ? VerticalAlignment.Stretch : VerticalAlignment.Top;
            ScalarBox.Text = _kind == PinKind.Float && double.TryParse(draft.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
                ? NumberText.Float(d) : draft.Text;
            BoolBox.SelectedIndex = draft.Text == "1" || bool.TryParse(draft.Text, out var flag) && flag ? 1 : 0;
            ScalarHint.Text = _kind switch
            {
                PinKind.Integer => "32 位整数（−2147483648 至 2147483647）。可接索引、次数或整数运算。",
                PinKind.Float => "使用小数点，例如 0.75。连到整数引脚时可选择取整方式。",
                PinKind.Vector2D => "输入 X, Y，如 320, 180。支持负坐标。",
                PinKind.Rect => "X, Y, 宽, 高，宽高须为正数。",
                PinKind.Color => "十六进制颜色，例如 #4FA3FF。",
                PinKind.Image => "填写本地图片路径；打包项目时会收录有效的图片。",
                PinKind.Window => "填写窗口进程名称，例如 notepad.exe。",
                PinKind.DateTime => "填写日期时间，例如 2026-01-02T12:30:00Z。",
                PinKind.String => "支持多行。花括号按原文保存。",
                _ => "读取变量时，在首次赋值前使用此值。"
            };
        }
    }

    private static IEnumerable<string> AsRows(ArrayValue data) =>
        Enumerable.Range(0, data.Count).Select(i => ArrayValue.RowText(data[i]));

    private void LoadRows(IEnumerable<string> values)
    {
        _rows.Clear();
        foreach (var value in values) _rows.Add(new Row { IsColor = _kind == PinKind.ColorArray, Index = _rows.Count, Text = value });
    }

    private void ShowMode()
    {
        bool rows = _mode == 0;
        RowsMode.IsChecked = rows;
        LinesMode.IsChecked = _mode == 1;
        JsonMode.IsChecked = _mode == 2;
        Elements.Visibility = AddRow.Visibility = rows ? Visibility.Visible : Visibility.Collapsed;
        Raw.Visibility = rows ? Visibility.Collapsed : Visibility.Visible;
        string example = ArrayKinds.Sample(_kind);
        ArrayHint.Text = _mode switch
        {
            1 => "每行一项，可直接粘贴多行。坐标使用 X, Y；布尔值使用 true 或 false。",
            2 => "JSON 数组，例如 " + example,
            _ when Inline => "按 Enter 插入下一项，Alt + ↑ / ↓ 调整顺序。",
            _ => "索引从 0 开始。按 Enter 插入下一项。示例：" + example
        };
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (_sync || sender is not System.Windows.Controls.RadioButton { Tag: string tag }) return;
        int mode = int.Parse(tag);
        if (mode == _mode) return;
        _sync = true;
        try
        {
            var data = ReadArray();
            var rows = AsRows(data).ToArray();
            if (mode == 1 && rows.Any(s => s.Length == 0 || s.IndexOfAny(['\r', '\n']) >= 0))
                throw new FormatException("包含空文本或换行的元素，请使用逐项或 JSON 方式，以免内容改变。");
            if (mode == 0) LoadRows(rows);
            else Raw.Text = mode == 1 ? string.Join("\n", rows) : data.ToString();
            _mode = mode;
            ShowMode();
        }
        catch (FormatException error)
        {
            ShowMode();
            Notice(error.Message, true);
            return;
        }
        finally { _sync = false; }
        ValidateDraft();
    }

    private ArrayValue ReadArray()
    {
        if (_mode == 2) return ArrayValue.Parse(_kind, Raw.Text);
        if (_mode == 0) return ArrayValue.FromRows(_kind, _rows.Select(r => r.Text));
        var lines = Raw.Text.ReplaceLineEndings("\n");
        if (lines.EndsWith('\n')) lines = lines[..^1]; // newline from spreadsheet copy
        return ArrayValue.FromRows(_kind, lines.Length == 0 ? [] : lines.Split('\n'));
    }
    private string ScalarText() => _kind == PinKind.Boolean ? (BoolBox.SelectedIndex == 1).ToString() : ScalarBox.Text;

    internal VariableBinding? ValidateDraft(bool initializing = false)
    {
        if (_sync) return null;
        bool array = ArrayKinds.IsArray(_kind);
        bool typed = ArrayKinds.IsTyped(_kind);
        bool empty = _mode == 0 ? _rows.Count == 0 : Raw.Text.Trim() is "" or "[]";
        Empty.Visibility = _mode == 0 && empty ? Visibility.Visible : Visibility.Collapsed;
        Clear.IsEnabled = !empty;
        Sample.IsEnabled = empty;
        AddRow.IsEnabled = _rows.Count < ArrayValue.MaxCount;
        Footer.Text = _literalOnly ? "仅修改此输入" : ScopeBox.SelectedIndex == 1 ? "脚本变量 · 本次运行共享" : "局部变量 · 每次调用独立";
        string description = _literalOnly ? "保存后可用 Ctrl+Z 撤销。" :
            "变量保留在左侧列表。点「读」「写」或拖入画布使用。";
        CountLabel.Text = _mode == 0 ? $"{_rows.Count} 项" : "";
        try
        {
            string literal;
            if (typed)
            {
                var parsed = ReadArray();
                literal = parsed.ToString();
                CountLabel.Text = parsed.Count == 0 ? "0 项" : $"{parsed.Count} 项  ·  0～{parsed.Count - 1}";
            }
            else literal = array ? Raw.Text : ScalarText();
            var value = new VariableBinding(NameBox.Text.Trim(), (VariableScope)ScopeBox.SelectedIndex, _kind, literal);
            if (!_literalOnly) RuntimeVariables.ValidateName(value);
            if (!typed)
            {
                var parsed = RuntimeVariables.Parse(value);
                if (parsed is System.Text.Json.JsonElement json) CountLabel.Text = $"{json.GetArrayLength()} 项";
            }
            if (_check?.Invoke(value) is { } problem) throw new FormatException(problem);
            HasChanges = !initializing && value != _baseline;
            Confirm.IsEnabled = Cancel.IsEnabled = !Inline || HasChanges;
            Notice(Inline ? "切换选择时自动应用 · Esc 还原" : description, false);
            return value;
        }
        catch (FormatException error)
        {
            HasChanges = !initializing;
            Cancel.IsEnabled = !Inline || HasChanges;
            Confirm.IsEnabled = false;
            Notice(error.Message, true);
            return null;
        }
    }

    private void Notice(string message, bool error)
    {
        if (Inline)
        {
            ScopeDescription.Text = ScopeBox.SelectedIndex == 1
                ? "本次运行中，所有图表共享此变量。"
                : "仅当前图表可用，每次调用重新初始化。";
            Message.Visibility = error || HasChanges ? Visibility.Visible : Visibility.Collapsed;
            Actions.Visibility = HasChanges ? Visibility.Visible : Visibility.Collapsed;
        }
        Message.Text = message;
        Message.ToolTip = message;
        Message.SetResourceReference(ForegroundProperty, error ? "ValidationErrorBrush" : "EditorMutedTextBrush");
    }

    private void ValueChanged(object sender, RoutedEventArgs e)
    {
        if (_sync || _scheduled) return;
        _scheduled = true;
        Dispatcher.InvokeAsync(() => { _scheduled = false; ValidateDraft(); }, DispatcherPriority.DataBind);
    }

    private void Sample_Click(object sender, RoutedEventArgs e)
    {
        if (!Sample.IsEnabled) return;
        string text = ArrayKinds.Sample(_kind);
        if (_mode == 2) Raw.Text = text;
        else
        {
            var rows = AsRows(ArrayValue.Parse(_kind, text));
            if (_mode == 1) Raw.Text = string.Join("\n", rows);
            else LoadRows(rows);
        }
        ValidateDraft();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == 0) _rows.Clear();
        else Raw.Text = _mode == 2 ? "[]" : "";
        ValidateDraft();
    }

    private void Add_Click(object sender, RoutedEventArgs e) => Insert(_rows.Count);
    private void Insert(int index, string? value = null)
    {
        if (_rows.Count >= ArrayValue.MaxCount) { Notice($"数组最多 {ArrayValue.MaxCount} 项。", true); return; }
        _rows.Insert(index, new Row { IsColor = _kind == PinKind.ColorArray, Text = value ?? VariableBinding.Default(ArrayKinds.Element(_kind)) });
        UpdateRows(index);
    }

    private void UpdateRows(int focus)
    {
        for (int i = 0; i < _rows.Count; i++) _rows[i].Index = i;
        ValidateDraft();
        if (_rows.Count > 0) FocusRow(Math.Clamp(focus, 0, _rows.Count - 1));
        else AddRow.Focus();
    }

    private void FocusRow(int i)
    {
        var row = _rows[i];
        Elements.ScrollIntoView(row);
        Dispatcher.InvokeAsync(() =>
        {
            if (Elements.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item) return;
            static TextBox? Find(DependencyObject root)
            {
                if (root is TextBox box) return box;
                for (int j = 0; j < VisualTreeHelper.GetChildrenCount(root); j++)
                    if (Find(VisualTreeHelper.GetChild(root, j)) is { } child) return child;
                return null;
            }
            if (Find(item) is not { } cell) return;
            cell.Focus();
            cell.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void MoveRow(Row row, string action)
    {
        var i = _rows.IndexOf(row);
        if (i < 0) return;
        switch (action)
        {
            case "Up" when i > 0: _rows.Move(i, i - 1); i--; break;
            case "Down" when i < _rows.Count - 1: _rows.Move(i, i + 1); i++; break;
            case "Duplicate": Insert(i + 1, row.Text); return;
            case "Delete": _rows.RemoveAt(i); break;
            default: return;
        }
        UpdateRows(i);
    }

    private void RowAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Row row, Tag: string action }) MoveRow(row, action);
    }
    private void Row_Focus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Row row }) Elements.SelectedItem = row;
    }
    private void Row_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) Insert(row.Index + 1);
        else if (e.Key == Key.System && e.SystemKey is Key.Down or Key.Up && Keyboard.Modifiers == ModifierKeys.Alt)
            MoveRow(row, e.SystemKey == Key.Up ? "Up" : "Down");
        else return;
        e.Handled = true;
    }
    private void Editor_KeyDown(object sender, KeyEventArgs e)
    {
        if (Choosing) return;
        if (e.Key == Key.Escape) Canceled?.Invoke();
        else if (e.Key == Key.Enter && (Keyboard.Modifiers == ModifierKeys.Control ||
                 Inline && Keyboard.Modifiers == ModifierKeys.None && e.OriginalSource is TextBox { AcceptsReturn: false } box &&
                 (box == ScalarBox || box == NameBox))) Save_Click(sender, e);
        else return;
        e.Handled = true;
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ValidateDraft() is not { } result) return;
        Accepted?.Invoke(result);
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Canceled?.Invoke();
    private void Title_Down(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) Window.GetWindow(this)?.DragMove();
    }
}
