using System.Windows.Controls;

namespace AutomationStudioWpf.Interaction;

public partial class InspectorController
{
    private static TextBlock CreateInputLabel(string text)
    {
        var label = new TextBlock { Text = text };
        label.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrush");
        return label;
    }
}
