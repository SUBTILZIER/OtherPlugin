using System.Windows;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Controls;

public partial class VariableEditorWindow : Window
{
    private readonly VariableEditorForm _form;
    internal System.Windows.Controls.TextBox NameBox => _form.NameBox;
    internal System.Windows.Controls.Button Confirm => _form.Confirm;
    internal VariableBinding? Result { get; private set; }

    internal VariableEditorWindow(VariableBinding initial, string heading,
        Func<VariableBinding, string?>? check = null, bool literalOnly = false, bool allowScript = true,
        bool lockType = false, bool creating = false)
    {
        InitializeComponent();
        Title = heading;
        Content = _form = new VariableEditorForm(initial, heading, check, literalOnly, allowScript, lockType, creating);
        _form.Accepted += result => { Result = result; Close(); };
        _form.Canceled += Close;
        _form.DialogSizeChanged += ResizeDialog;
        ResizeDialog();
    }

    private void ResizeDialog()
    {
        MinHeight = _form.MinHeight;
        Height = _form.DialogHeight;
    }
}
