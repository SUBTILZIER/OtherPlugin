using System.Windows;
using DragEventArgs = System.Windows.DragEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void JumpToLogEnd_Click(object sender, RoutedEventArgs e) => _logPanelController.JumpToEnd();
    private void RefreshLogList()
    {
        _logPanelController.Refresh();
    }

    private void FilterRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_logPanelController is null)
            return;

        _logPanelController.ApplyFilterFromUi();
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        _logPanelController.Clear();
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (!IsExecuting && !_projectBusy) _graphImportDropController.HandleDragEnter(e);
        else if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!IsExecuting && !_projectBusy) _graphImportDropController.HandleDrop(e);
        else if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; }
    }
}
