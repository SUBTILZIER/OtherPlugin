using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Graph;
using WpfButton = System.Windows.Controls.Button;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfComboBoxItem = System.Windows.Controls.ComboBoxItem;
using WpfBorder = System.Windows.Controls.Border;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Interaction;

public sealed partial class InspectorController
{
    internal Func<ParameterNodeBaseViewModel, GraphParameterDefinition, bool>? AllowPinRemoval { get; set; }

    public void AddParameter()
    {
        if (_editorService.Nodes.FirstOrDefault(node => node.IsSelected) is not ParameterNodeBaseViewModel node)
            return;

        EditStructure("添加参数", () =>
        {
            node.AddParameter("NewParam");
            _editorService.RebindConnectionsToCurrentPins();
            LoadParameterNode(node);
            _markDirty();
        });
    }

    private void LoadParameterNode(ParameterNodeBaseViewModel node)
    {
        _addParameterButton.Visibility = Visibility.Visible;
        _parameterInspectorTitle.Text = node switch
        {
            FunctionEntryNodeViewModel => "输入",
            FunctionReturnNodeViewModel => "输出",
            CustomEventNodeViewModel => "输入",
            _ => "参数",
        };

        _parameterRowsPanel.Children.Clear();
        foreach (var parameter in node.Parameters.ToList())
            _parameterRowsPanel.Children.Add(CreateParameterRow(node, parameter));
    }

    private void LoadCallNodeInputs(NodeBaseViewModel node, IEnumerable<GraphParameterDefinition> parameters)
    {
        _addParameterButton.Visibility = Visibility.Collapsed;
        _parameterInspectorTitle.Text = "调用输入";
        _parameterRowsPanel.Children.Clear();
        foreach (var parameter in parameters.ToList())
            _parameterRowsPanel.Children.Add(CreateCallInputRow(node, parameter));
    }

    private UIElement CreateParameterRow(ParameterNodeBaseViewModel node, GraphParameterDefinition parameter)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        AddParameterColumns(row, includeActions: true);

        var nameEdit = new ParameterNameEditContext(node, parameter);
        var nameBox = new WpfTextBox
        {
            Text = parameter.Name,
            Margin = new Thickness(0, 0, 4, 4),
            Tag = nameEdit,
        };
        nameBox.TextChanged += (_, _) =>
        {
            if (_isLoading) return;
            node.PreviewParameterName(parameter, nameBox.Text);
        };
        nameBox.LostFocus += (_, _) => CommitParameterName(nameEdit, nameBox);
        nameBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitParameterName(nameEdit, nameBox);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                node.PreviewParameterName(parameter, nameEdit.CommittedName);
                nameBox.Text = nameEdit.CommittedName;
                nameBox.SelectAll();
                e.Handled = true;
            }
        };
        Grid.SetColumnSpan(nameBox, 2);
        row.Children.Add(nameBox);

        var typeBox = new WpfComboBox { Margin = new Thickness(0, 0, 4, 4) };
        foreach (var type in Enum.GetValues<GraphParameterType>())
            typeBox.Items.Add(new WpfComboBoxItem
            {
                Content = GraphParameterDefinition.Label(type), Tag = type,
                ToolTip = type == GraphParameterType.Float ? "兼容旧版浮点文本。连接数学节点请使用浮点数。" : GraphParameterDefinition.Label(type),
            });
        typeBox.SelectedItem = typeBox.Items.OfType<WpfComboBoxItem>().FirstOrDefault(item => item.Tag is GraphParameterType t && t == parameter.Type);
        typeBox.SelectionChanged += (_, _) =>
        {
            if (_isLoading || typeBox.SelectedItem is not WpfComboBoxItem { Tag: GraphParameterType type }) return;
            if (parameter.ToPinKind() != GraphParameterDefinition.PinFor(type) &&
                AllowPinRemoval?.Invoke(node, parameter) == false)
            {
                typeBox.SelectedItem = typeBox.Items.OfType<WpfComboBoxItem>().First(i => Equals(i.Tag, parameter.Type));
                return;
            }
            if (type == parameter.Type) return;
            EditStructure("修改参数类型", () =>
            {
                var oldType = parameter.Type;
                bool shouldResetDefault = GraphParameterDefinition.UsesVariableParser(GraphParameterDefinition.PinFor(type)) ||
                                          string.IsNullOrWhiteSpace(parameter.DefaultValue) ||
                                          parameter.DefaultValue == GraphParameterDefinition.DefaultValueForType(oldType) ||
                                          type is GraphParameterType.Integer or GraphParameterType.Real &&
                                          !GraphParameterDefinition.TryNumber(type, parameter.DefaultValue, out _);
                if (parameter.ToPinKind() != GraphParameterDefinition.PinFor(type))
                    ClearConnectionsForParameter(node, parameter.Id);
                parameter.Type = type;
                if (shouldResetDefault)
                    parameter.DefaultValue = GraphParameterDefinition.DefaultValueForType(type);
                node.SyncPins();
                _editorService.RebindConnectionsToCurrentPins();
                _markDirty();
                LoadParameterNode(node);
            });
        };
        Grid.SetRow(typeBox, 1);
        row.Children.Add(typeBox);

        bool valueLocked = node is FunctionReturnNodeViewModel &&
                           IsInputPinConnected(node, parameter.Id);
        var defaultEditor = CreateParameterValueEditor(node, parameter, valueLocked, () => LoadParameterNode(node));
        SetValueCell(defaultEditor);
        row.Children.Add(defaultEditor);

        AddSmallButton(row, 2, "▲", () =>
        {
            EditStructure("上移参数", () =>
            {
                node.MoveParameter(parameter, -1);
                _editorService.RebindConnectionsToCurrentPins();
                LoadParameterNode(node);
                _markDirty();
            });
        });
        AddSmallButton(row, 3, "▼", () =>
        {
            EditStructure("下移参数", () =>
            {
                node.MoveParameter(parameter, 1);
                _editorService.RebindConnectionsToCurrentPins();
                LoadParameterNode(node);
                _markDirty();
            });
        });
        AddSmallButton(row, 4, "×", () =>
        {
            if (AllowPinRemoval?.Invoke(node, parameter) == false) return;
            EditStructure("删除参数", () =>
            {
                ClearConnectionsForParameter(node, parameter.Id);
                node.RemoveParameter(parameter);
                _editorService.RebindConnectionsToCurrentPins();
                LoadParameterNode(node);
                _markDirty();
            });
        });

        return row;
    }

    private void CommitParameterName(ParameterNameEditContext edit, WpfTextBox nameBox)
    {
        if (_isLoading) return;
        string normalized = nameBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(normalized) && normalized != edit.Parameter.Name && ReferenceEquals(edit.Node, _displayedNode))
            EditValue(() => edit.Node.RenameParameter(edit.Parameter, normalized));

        edit.CommittedName = edit.Parameter.Name;
        edit.Node.PreviewParameterName(edit.Parameter, edit.CommittedName);

        if (!string.Equals(nameBox.Text, edit.CommittedName, StringComparison.Ordinal))
            nameBox.Text = edit.CommittedName;
    }

    private void CommitPendingParameterNames(ParameterNodeBaseViewModel node)
    {
        foreach (Grid row in _parameterRowsPanel.Children.OfType<Grid>().ToArray())
        {
            WpfTextBox? nameBox = row.Children
                .OfType<WpfTextBox>()
                .FirstOrDefault(textBox => textBox.Tag is ParameterNameEditContext);
            if (nameBox?.Tag is ParameterNameEditContext edit && ReferenceEquals(edit.Node, node))
                CommitParameterName(edit, nameBox);
        }
    }

    private sealed class ParameterNameEditContext(
        ParameterNodeBaseViewModel node,
        GraphParameterDefinition parameter)
    {
        public ParameterNodeBaseViewModel Node { get; } = node;
        public GraphParameterDefinition Parameter { get; } = parameter;
        public string CommittedName { get; set; } = parameter.Name;
    }

    private UIElement CreateCallInputRow(NodeBaseViewModel node, GraphParameterDefinition parameter)
    {
        var row = new Grid { MinHeight = 30, Margin = new Thickness(0, 0, 0, 6) };
        AddParameterColumns(row, includeActions: false);

        var nameText = new TextBlock
        {
            Text = parameter.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var nameField = CreateReadOnlyParameterField(nameText, "EditorTextBrush");
        Grid.SetColumnSpan(nameField, 2);
        row.Children.Add(nameField);

        var typeText = new TextBlock
        {
            Text = GraphParameterDefinition.Label(parameter.Type),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var typeField = CreateReadOnlyParameterField(typeText, "EditorMutedTextBrush");
        Grid.SetRow(typeField, 1);
        row.Children.Add(typeField);

        var editor = CreateParameterValueEditor(node, parameter, IsInputPinConnected(node, parameter.Id), null);
        SetValueCell(editor);
        row.Children.Add(editor);
        return row;
    }

    // Keep the parameter name editable even at 300 DIP. Put type + default
    // underneath; the definitions and call sites share the same two-row layout.
    private static void AddParameterColumns(Grid row, bool includeActions)
    {
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(94) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (includeActions)
            for (int i = 0; i < 3; i++)
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
    }

    private static void SetValueCell(UIElement element)
    {
        Grid.SetRow(element, 1);
        Grid.SetColumn(element, 1);
        Grid.SetColumnSpan(element, 4);
    }

    private static WpfBorder CreateReadOnlyParameterField(UIElement content, string foregroundKey)
    {
        var field = new WpfBorder
        {
            Background = null,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 0, 4, 4),
            Child = content,
        };
        ThemeResourceHelper.SetResource(field, WpfBorder.BackgroundProperty, "EditorFieldCardBrush");
        ThemeResourceHelper.SetResource(field, WpfBorder.BorderBrushProperty, "EditorPanelBorderBrush");
        if (content is TextBlock text)
            ThemeResourceHelper.SetResource(text, TextBlock.ForegroundProperty, foregroundKey);
        return field;
    }

    private UIElement CreateParameterValueEditor(
        NodeBaseViewModel node, GraphParameterDefinition parameter,
        bool locked,
        Action? reload)
    {
        if (parameter.ToPinKind() == PinKind.Color)
        {
            var field = new Controls.ColorField { Active = true, Pin = node.FindPin(parameter.Id) };
            if (!locked) field.Content = CreateTypedLiteral(parameter);
            return field;
        }
        if (locked)
        {
            var lockedBox = new WpfTextBox { Margin = new Thickness(0, 0, 4, 4), ToolTip = "前置输入" };
            LockTextBox(lockedBox, locked: true, restoreValue: parameter.DefaultValue);
            return lockedBox;
        }

        return parameter.Type switch
        {
            GraphParameterType.Boolean => CreateBooleanValueEditor(parameter),
            GraphParameterType.Vector2D => CreateVectorValueEditor(parameter, 2),
            GraphParameterType.Vector3D => CreateVectorValueEditor(parameter, 3),
            GraphParameterType.Vector4D => CreateVectorValueEditor(parameter, 4),
            GraphParameterType.Integer or GraphParameterType.Real => CreateNumberValueEditor(parameter),
            GraphParameterType.Float => CreateTextValueEditor(parameter, reload, multiline: false, numeric: true),
            _ when ArrayKinds.IsArray(parameter.ToPinKind()) => CreateArrayEditor(parameter),
            _ when GraphParameterDefinition.UsesVariableParser(parameter.ToPinKind()) => CreateTypedLiteral(parameter),
            _ => CreateTextValueEditor(parameter, reload, multiline: true, numeric: false),
        };
    }

    private UIElement CreateTypedLiteral(GraphParameterDefinition parameter)
    {
        var box = (WpfTextBox)CreateTextValueEditor(parameter, null, multiline: false, numeric: false);
        var type = parameter.ToPinKind();
        box.ToolTip = type switch
        {
            PinKind.Vector2D => GraphCore.PixelCoordinates.Error,
            PinKind.Rect => "X,Y,宽,高（宽高须为正数），例如 0,0,100,100",
            PinKind.Color => "六位十六进制颜色，例如 #4FA3FF",
            PinKind.DateTime => "建议使用 ISO 日期时间，例如 2026-01-02T12:30:00Z",
            PinKind.Image => "图片路径，可随项目包导出",
            _ => "窗口进程名，例如 notepad.exe",
        };
        void Validate()
        {
            try
            {
                _ = Runtime.RuntimeVariables.Parse(new(parameter.Name, Type: type, Literal: box.Text));
                box.ClearValue(WpfTextBox.BorderBrushProperty);
            }
            catch (FormatException) { box.SetResourceReference(WpfTextBox.BorderBrushProperty, "NodeNoticeBrush"); }
        }
        box.TextChanged += (_, _) => Validate();
        Validate();
        return box;
    }

    private UIElement CreateArrayEditor(GraphParameterDefinition parameter)
    {
        var panel = new StackPanel();
        var button = new WpfButton { Content = "编辑数组元素…", Margin = new Thickness(0,0,4,4) };
        var raw = (WpfTextBox)CreateTextValueEditor(parameter, null, multiline: true, numeric: false);
        raw.MaxHeight = 86;
        raw.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        raw.ToolTip = ArrayKinds.Sample(parameter.ToPinKind());
        button.Click += (_, _) =>
        {
            string? value = Controls.EditorSurfaceControl.EditArray(Window.GetWindow(panel), parameter.ToPinKind(),
                parameter.DefaultValue, $"编辑数组 · {parameter.Name}");
            if (value is not null) raw.Text = value;
        };
        panel.Children.Add(button);
        panel.Children.Add(raw);
        return panel;
    }

    private UIElement CreateNumberValueEditor(GraphParameterDefinition parameter)
    {
        bool integer = parameter.Type == GraphParameterType.Integer;
        var editor = new Controls.NumericUpDown
        {
            IntegerOnly = integer, Minimum = integer ? int.MinValue : double.MinValue,
            Format = integer ? "G" : "Float",
            Maximum = integer ? int.MaxValue : double.MaxValue, Step = integer ? 1 : .1,
            Margin = new Thickness(0, 0, 4, 4),
            ToolTip = $"默认{GraphParameterDefinition.Label(parameter.Type)}",
        };
        if (GraphParameterDefinition.TryNumber(parameter.Type, parameter.DefaultValue, out var value))
            editor.Value = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
        else editor.Input.Text = parameter.DefaultValue;
        editor.ValueCommitted += number => EditValue(() =>
            parameter.DefaultValue = NumberText.Literal(number, GraphParameterDefinition.PinFor(parameter.Type)));
        return editor;
    }

    private UIElement CreateBooleanValueEditor(GraphParameterDefinition parameter)
    {
        var comboBox = new WpfComboBox { Margin = new Thickness(0, 0, 4, 4) };
        comboBox.Items.Add(new WpfComboBoxItem { Content = "False", Tag = "False" });
        comboBox.Items.Add(new WpfComboBoxItem { Content = "True", Tag = "True" });
        comboBox.SelectedIndex = bool.TryParse(parameter.DefaultValue, out bool value) && value ? 1 : 0;
        comboBox.SelectionChanged += (_, _) =>
        {
            if (_isLoading) return;
            EditValue(() => parameter.DefaultValue = comboBox.SelectedIndex == 1 ? "True" : "False");
        };
        return comboBox;
    }

    private UIElement CreateTextValueEditor(
        GraphParameterDefinition parameter,
        Action? reload,
        bool multiline,
        bool numeric)
    {
        var textBox = new WpfTextBox
        {
            Text = parameter.DefaultValue,
            Margin = new Thickness(0, 0, 4, 4),
            ToolTip = numeric ? "数值默认值" : "默认值",
        };
        ConfigureFreeTextBox(textBox, multiline);
        textBox.TextChanged += (_, _) =>
        {
            if (_isLoading) return;
            EditValue(() => parameter.DefaultValue = textBox.Text);
        };
        textBox.LostFocus += (_, _) =>
        {
            if (!numeric || string.IsNullOrWhiteSpace(parameter.DefaultValue))
                return;

            var normalized = parameter.DefaultValue.Trim();
            if (normalized.EndsWith("f", StringComparison.OrdinalIgnoreCase))
                normalized = normalized[..^1];
            if (!TryFinite(normalized, out _))
                EditValue(() => parameter.DefaultValue = GraphParameterDefinition.DefaultValueForType(parameter.Type));
            reload?.Invoke();
        };
        return textBox;
    }

    private UIElement CreateVectorValueEditor(GraphParameterDefinition parameter, int componentCount)
    {
        // Preserve malformed imported text instead of hiding an extra field or
        // displaying a missing component as a valid zero.
        if (componentCount == 2 && !GraphCore.PixelCoordinates.TryParse(parameter.DefaultValue, out _))
            return CreateTypedLiteral(parameter);
        var values = SplitVectorDefault(parameter.DefaultValue, componentCount);
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 4) };
        for (int i = 0; i < componentCount; i++)
        {
            int index = i;
            var box = new WpfTextBox
            {
                Text = values[index],
                Width = componentCount > 3 ? 31 : 38,
                Padding = new Thickness(2, 2, 2, 2),
                Margin = new Thickness(index == 0 ? 0 : 3, 0, 0, 0),
                ToolTip = index switch
                {
                    0 => "X",
                    1 => "Y",
                    2 => "Z",
                    _ => "W",
                },
            };
            box.TextChanged += (_, _) =>
            {
                if (_isLoading) return;
                values[index] = box.Text.Trim();
                if (componentCount == 2)
                {
                    bool valid = GraphCore.PixelCoordinates.Read(values[index], out _);
                    if (valid) box.ClearValue(WpfTextBox.BorderBrushProperty);
                    else box.SetResourceReference(WpfTextBox.BorderBrushProperty, "NodeNoticeBrush");
                    box.ToolTip = valid ? (index == 0 ? "X" : "Y") : GraphCore.PixelCoordinates.Error;
                }
                EditValue(() => parameter.DefaultValue = string.Join(",", values));
            };
            panel.Children.Add(box);
        }

        return panel;
    }

    private static string[] SplitVectorDefault(string value, int componentCount)
    {
        var defaults = GraphParameterDefinition.DefaultValueForType(componentCount switch
        {
            2 => GraphParameterType.Vector2D,
            3 => GraphParameterType.Vector3D,
            _ => GraphParameterType.Vector4D,
        }).Split(',');
        var parts = value
            .Trim()
            .Trim('(', ')')
            .Split(',', StringSplitOptions.TrimEntries);
        var result = new string[componentCount];
        for (int i = 0; i < componentCount; i++)
            result[i] = i < parts.Length && !string.IsNullOrWhiteSpace(parts[i]) ? parts[i] : defaults[i];
        return result;
    }

    private static void AddSmallButton(Grid row, int column, string text, Action action)
    {
        var button = new WpfButton { Content = text, Width = 22, Height = 22, Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0) };
        button.Click += (_, _) => action();
        Grid.SetColumn(button, column);
        row.Children.Add(button);
    }

    private void ClearConnectionsForParameter(ParameterNodeBaseViewModel node, string parameterId)
    {
        foreach (var pin in node.InputPins.Concat(node.OutputPins).Where(pin => pin.Name == parameterId).ToList())
            _editorService.ClearConnectionsForPin(pin);
    }
}
