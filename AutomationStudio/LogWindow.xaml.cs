using System.Collections.Specialized;
using System.Windows;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class LogWindow : Window
{
    private readonly LogPanelController _controller;

    public LogWindow()
    {
        InitializeComponent();
        LogEntryDocumentRenderer.TrackDpi(this, LogRichTextBox);
        LogDirText.Text = $"日志目录：{Logger.GetLogDirectory()}";
        LogHistory.HasExternalCopy = true;
        _controller = new(LogRichTextBox, FilterAllRadio, FilterInfoRadio, FilterWarnRadio, FilterErrorRadio, LogHistory);
        Logger.Entries.CollectionChanged += OnEntriesChanged;
        AppThemeService.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            Logger.Entries.CollectionChanged -= OnEntriesChanged;
            AppThemeService.ThemeChanged -= OnThemeChanged;
        };
    }

    private void OnThemeChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(_controller.Refresh);

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        _controller.HandleEntriesChanged(e);

    private void FilterRadio_Checked(object sender, RoutedEventArgs e) => _controller?.ApplyFilterFromUi();

    private void CopyAll_Click(object sender, RoutedEventArgs e) => _controller.CopyAll();

    private void Clear_Click(object sender, RoutedEventArgs e) => _controller.Clear();
}
