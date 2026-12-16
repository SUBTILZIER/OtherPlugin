using System.IO;
using System.Windows;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfDragDropEffects = System.Windows.DragDropEffects;

namespace AutomationStudioWpf.Interaction;

/// <summary>Both launcher and canvas accept one file. Non-file drags are left
/// untouched so variable and asset drag sources keep their normal routing.</summary>
public sealed class GraphImportDropController(Window owner, Action<string> import)
{
    internal static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".json" or ".aspack";

    private static string? SupportedPath(WpfDragEventArgs e) =>
        e.Data.GetData(WpfDataFormats.FileDrop, autoConvert: false) is string[] { Length: 1 } files && IsSupported(files[0])
            ? files[0] : null;

    public void HandleDragEnter(WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(WpfDataFormats.FileDrop, autoConvert: false)) return;
        e.Effects = SupportedPath(e) is not null && e.AllowedEffects.HasFlag(WpfDragDropEffects.Copy)
            ? WpfDragDropEffects.Copy : WpfDragDropEffects.None;
        e.Handled = true;
    }

    public void HandleDrop(WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(WpfDataFormats.FileDrop, autoConvert: false)) return;
        e.Handled = true;
        e.Effects = WpfDragDropEffects.None;
        if (!e.AllowedEffects.HasFlag(WpfDragDropEffects.Copy) || SupportedPath(e) is not { } filePath) return;
        // A project package has its own manifest review, and must never
        // launch a script or register its triggers as a side effect of a drop.
        if (Path.GetExtension(filePath).Equals(".json", StringComparison.OrdinalIgnoreCase) &&
            ThemedDialog.Show(owner, $"是否导入图表？\n\n{Path.GetFileName(filePath)}",
                "导入图表", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        e.Effects = WpfDragDropEffects.Copy;
        import(filePath);
    }
}
