using System.Windows;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Controls;

public partial class LogHistoryBar : System.Windows.Controls.UserControl
{
    public LogHistoryBar() => InitializeComponent();
    internal bool HasExternalCopy { get; set; }

    internal void Update(int first, int end, int count, int unread)
    {
        bool paged = count > LogPanelController.PageSize;
        Visibility = paged || unread != 0 ? Visibility.Visible : Visibility.Collapsed;
        Pages.Visibility = paged ? Visibility.Visible : Visibility.Collapsed;
        CopyAll.Visibility = paged && !HasExternalCopy ? Visibility.Visible : Visibility.Collapsed;
        RangeLabel.Text = $"{first + 1}–{end} / {count}";
        Older.IsEnabled = first > 0;
        Newer.IsEnabled = end < count;
        Jump.Visibility = end < count || unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        Jump.Content = unread == 0 ? "↓ 最新" : unread > 999 ? "↓ 999+" : $"↓ {unread}";
        Jump.ToolTip = unread == 0 ? "回到最新日志 · Ctrl+End" : $"有 {unread} 条新日志，跳到底部 · Ctrl+End";
    }
}
