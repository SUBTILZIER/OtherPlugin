using System.Windows;
using System.Windows.Documents;
using AutomationStudioWpf;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;

internal static partial class Program
{
    private static void CheckLogs(MainWindow w)
    {
        var log = w.LogRichTextBox;
        var nav = w.LogHistory;
        string Shown() => new TextRange(log.Document.ContentStart, log.Document.ContentEnd).Text;
        Idle(w);
        Logger.ClearUiEntries();
        Idle(w);
        Require(log.IsVisible && w.LeftDockRail.IsVisible, "Expected pinned log on the right");
        Click(w.CloseAssetsButton);
        Click(w.TraceTab);
        Idle(w);
        Require(!log.IsVisible, "Test needs a hidden log first.");
        var initial = log.Document.Blocks.Count;
        for (int i = 1; i <= 6400; i++)
            Logger.Print($"记录 {i:D4}\n坐标：({i}, 20)");
        Until(w, () => Logger.Entries.Count == Logger.MaxUiEntries, "Log history did not settle.");
        Require(Logger.Entries[0].Message.StartsWith("记录 1401") && Logger.Entries.Last().Message.StartsWith("记录 6400"),
            "Retained history is not the newest 5000 messages.");
        Require(log.Document.Blocks.Count == initial, "A hidden log built a document.");
        Click(w.LogTab);
        Until(w, () => log.IsVisible && Shown().Contains("记录 6400"), "Opening hidden log lost the latest entry.");
        Require(log.Document.Blocks.Count == LogPanelController.PageSize &&
            nav.RangeLabel.Text == "4901–5000 / 5000" && nav.Older.IsEnabled && !nav.Newer.IsEnabled,
            "Latest page boundary is wrong: " + nav.RangeLabel.Text);
        Click(nav.Older);
        Idle(w);
        Require(nav.RangeLabel.Text == "4801–4900 / 5000" && Shown().Contains("记录 6201") &&
            Shown().Contains("记录 6300") && !Shown().Contains("记录 6301"), "Older page mismatch.");
        var stable = Shown();
        foreach (var theme in new[] {AppThemeMode.Light, AppThemeMode.Dark})
        {
            w.Width = theme == AppThemeMode.Light ? 1500 : 840;
            w.Height = theme == AppThemeMode.Light ? 900 : 540;
            AppThemeService.Apply(new AppSettings { ThemeMode = theme });
            Idle(w);
            Logger.Print("翻页后追加 " + theme);
            Until(w, () => nav.Jump.IsVisible, "No jump affordance");
            Require(Shown() == stable, "Theme or new output dislodged an older page.");
            Capture(w, "LogHistory" + theme);
        }
        Click(nav.Jump);
        Until(w, () => Shown().Contains("翻页后追加 Dark"), "Jump did not refresh.");
        log.SelectAll();
        stable = Shown();
        Logger.Warn("保留选中范围");
        Until(w, () => nav.Jump.IsVisible, "New output did not mark unread during selection");
        Require(!log.Selection.IsEmpty && Shown() == stable, "New output changed the selection.");
        Click(nav.Jump);
        Idle(w);
        Require(Shown().Contains("保留选中范围"), "Latest warning missing.");
        w.FilterWarnRadio.IsChecked = true;
        Idle(w);
        Require(Shown().Contains("保留选中范围") && !Shown().Contains("坐标") && !nav.IsVisible,
            "Warning filter must apply to the retained history, not one page.");
        Logger.Print("这条应被过滤");
        Logger.Warn("多行文本\n第二行");
        Until(w, () => Shown().Contains("第二行"), "New filtered line missing.");
        Require(!Shown().Contains("这条应被过滤"), "Filtering did not survive new logs.");
        w.FilterAllRadio.IsChecked = true;
        Idle(w);
        Require(nav.IsVisible && Shown().Contains("这条应被过滤"), "Clear filter lost hidden entries.");
        var copy = LogPanelController.CopyText(Logger.Entries);
        Require(copy.Contains("记录 1406") && copy.Contains("多行文本" + Environment.NewLine + "第二行"),
            "Full-copy formatting dropped a page or a line.");
        Click(w.ClearLogButton);
        Idle(w);
        Require(Logger.Entries.Count > 0 && !nav.IsVisible && !Shown().Contains("第二行"), "Clear left stale text.");
        for (int i = 0; i < 103; i++) Logger.Print($"连续日志 {i:D3}");
        Until(w, () => Shown().Contains("连续日志 102"), "Small burst not rendered.");
        Logger.Print("连续日志 103");
        Until(w, () => Shown().Contains("连续日志 103"), "Incremental tail stuck.");
        Require(!Shown().Contains("连续日志 003") && Shown().Contains("连续日志 004"), "Incremental trim changed page size.");
        Capture(w, "LogTail");
        // The narrowest supported split must keep its close, page and jump affordances.
        if (!w.LeftDockRail.IsVisible) Click(w.SplitTab);
        Idle(w);
        Require(log.IsVisible && w.LeftDockRail.IsVisible, "Expected Assets / Log in compact split.");
        Click(nav.Older);
        Idle(w);
        Logger.Print("等待回到最新");
        Until(w, () => nav.Jump.IsVisible && nav.Jump.Content.ToString()!.Contains('1'), "No unread count on the older page.");
        Require(nav.Jump.TranslatePoint(new Point(nav.Jump.ActualWidth,0), nav).X <= nav.ActualWidth + 1 &&
            nav.Newer.TranslatePoint(new Point(nav.Newer.ActualWidth,0), nav).X <= nav.CopyAll.TranslatePoint(new Point(0,0), nav).X + 1,
            "Compact history navigation clipped.");
        Capture(w, "LogCompact");
        Click(nav.Jump);
        Idle(w);
        Require(Shown().Contains("等待回到最新"), "Jump in narrow layout missed entries");
        Console.WriteLine("PASS 6400 writes -> last 5000 retained; deferred hidden log, pages, scroll, selection, new arrivals, filters, theme and clear");
    }
}
