using System.Windows;
using DragEventArgs = System.Windows.DragEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void RefreshLogList()
    {
        EachBank(() => _logPanelController.Refresh());
    }

    private void FilterRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_left is null || _right is null || _logPanelController is null)
            return;

        using var scope = InBank(SourceBank(sender) ?? Bank(Services.Drawer.Log));
        _logPanelController.ApplyFilterFromUi();
        if (IsLoaded) QueueLayoutSave();
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Services.Drawer.Log));
        _logPanelController.ClearView();
        SetStatus("已清空当前日志视图。另一栏、文件及运行记录不受影响。");
    }

    private void ClearAllLogs_Click(object sender, RoutedEventArgs e)
    {
        _logPanelController.Clear();
        SetStatus("已清空全部日志视图。文件与运行记录已保留。");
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
