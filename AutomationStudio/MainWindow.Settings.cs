using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using System.Windows.Threading;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private readonly AppSettingsService _appSettingsService = new();
    private AppSettings _appSettings = new();
    private readonly DispatcherTimer _layoutSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _layoutLoaded;

    private bool? GetInspectorSectionState(string key) =>
        _appSettings.InspectorSectionStates.TryGetValue(key, out var value) ? value : null;

    private string GetInspectorSchemaKey(NodeBaseViewModel node) =>
        _nodeRegistry.TryGetDefinition(node.NodeKind, out var definition)
            ? definition.InspectorSchemaKey
            : node.NodeKind.ToString();

    private void SetInspectorSectionState(string key, bool value)
    {
        _appSettings.InspectorSectionStates[key] = value;
        QueueLayoutSave();
    }

    internal Controls.FrameColorPicker CreateFramePicker(System.Windows.Media.Color initial, int? opacity, FrameworkElement anchor) =>
        _scriptHotkeyService.TrackTool(new Controls.FrameColorPicker(initial, opacity, anchor,
            _appSettings.FramePicker, QueueLayoutSave, _mousePickController));

    private void QueueLayoutSave()
    {
        _layoutSaveTimer.Stop();
        _layoutSaveTimer.Tick -= LayoutSaveTimer_Tick;
        _layoutSaveTimer.Tick += LayoutSaveTimer_Tick;
        _layoutSaveTimer.Start();
    }

    private void LoadAppSettings()
    {
        _appSettings = _layoutStateService.Normalize(_appSettingsService.Load());
        _journal.Limit = _appSettings.TraceLimit;
        AppThemeService.Apply(_appSettings);
    }

    internal void ApplyLayoutSettings(Controls.EditorSurfaceControl surface)
    {
        _layoutStateService.ApplySnapshot(_appSettings, (sidebar, inspector, _, _) =>
            surface.ApplyLayout(sidebar, inspector));
        _layoutLoaded = true;
    }

    internal void ApplyMainLayoutSettings()
    {
        _layoutStateService.ApplySnapshot(_appSettings, (_, _, log, tree) =>
        {
            _preferredDrawerHeight = log;
            EachBank(() => ContentTreeColumn.Width = new GridLength(Preferences(_scope!)?.Tree is >= 120 and <= 420
                ? Preferences(_scope!)!.Tree : tree));
        });
        _layoutLoaded = true;
    }

    internal void NotifyLayoutChanged(Controls.EditorSurfaceControl? surface = null)
    {
        if (!_layoutLoaded) return;
        var current = surface?.ReadLayout() ?? (_appSettings.GraphSidebarWidth, _appSettings.InspectorWidth);
        double tree = ContentTreeColumn.Width.IsAbsolute ? ContentTreeColumn.Width.Value : _appSettings.ContentTreeWidth;
        _layoutStateService.UpdateSettings(_appSettings, _layoutStateService.ReadSnapshot(current.Sidebar, current.Inspector, _preferredDrawerHeight, tree));
        QueueLayoutSave();
    }

    private void LayoutSaveTimer_Tick(object? sender, EventArgs e)
    {
        _layoutSaveTimer.Stop();
        try { CaptureDockSettings(); _appSettingsService.Save(_appSettings); } catch (Exception ex) { Logging.Logger.Warn($"保存界面布局失败：{ex.Message}"); }
    }

    private void GridSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (ReferenceEquals(sender, ContentBrowserTreeSplitter)) LayoutAssetBrowser();
        if (ReferenceEquals(sender, LogPanelSplitter)) _preferredDrawerHeight = LogRow.ActualHeight;
        if (ReferenceEquals(sender, ContentLogSplitter))
            _appSettings.DrawerSplitFraction = LeftDockColumn.ActualWidth / Math.Max(1, LeftDockColumn.ActualWidth + RightDockColumn.ActualWidth);
        NotifyLayoutChanged(_activeEditorSession?.SurfaceContext?.Surface);
    }

    internal void ConfigurePalette(NodePaletteController palette, Controls.EditorSurfaceControl surface) =>
        palette.BindPresentation(surface, () => _appSettings, QueueLayoutSave);

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        CaptureDockSettings();
        var next = _appSettings.Clone();
        next.ThemeMode = next.ThemeMode == AppThemeMode.Dark ? AppThemeMode.Light : AppThemeMode.Dark;
        if (ApplyAndSaveAppSettings(next))
            SetStatus(next.ThemeMode == AppThemeMode.Light ? "已切换到浅石墨 · 亮色" : "已切换到深石墨 · 暗色");
    }

    private void RefreshThemeSwitch()
    {
        bool light = _appSettings.ThemeMode == AppThemeMode.Light;
        ThemeToggleButton.CommandParameter = FindResource(light ? "Glyph.Moon" : "Glyph.Sun");
        ThemeToggleButton.ToolTip = light ? "切换到暗色主题" : "切换到亮色主题";
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(this, _appSettings, ApplyAndSaveAppSettings);
        dialog.ShowDialog();
    }

    private bool ApplyAndSaveAppSettings(AppSettings settings)
    {
        try
        {
            settings.Normalize();
            AppThemeService.Apply(settings);
            _appSettingsService.Save(settings);
            bool libraryChanged = _appSettings.HideDemoFolder != settings.HideDemoFolder;
            _appSettings = _layoutStateService.Normalize(settings);
            _journal.Limit = _appSettings.TraceLimit;
            PumpJournal();
            if (libraryChanged) EachBank(RefreshShelfVisibility);
            foreach (var session in _editorSessions)
                if (session.SurfaceContext is { IsConfigured: true } context)
                    context.NodeDragSelectionController.Router = _editorCommandRouter;
            RefreshCommandHints();
            RefreshAssetUndo();
            RefreshThemeSwitch();
            SetStatus("设置已保存。");
            return true;
        }
        catch (Exception ex)
        {
            AppThemeService.Apply(_appSettings);
            ThemedDialog.Show(this, $"保存设置失败：{ex.Message}", "设置", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void OnAppThemeChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded)
            return;

        Dispatcher.InvokeAsync(() =>
        {
            // Menus already use dynamic resource references. Traversing the
            // entire canvas to set the same references stalls large documents.
            EachBank(() =>
            {
                if (Displayed(_scope!) == Drawer.Trace) RefreshDiagnostics();
                if (Displayed(_scope!) == Drawer.Issues) RefreshIssues();
                _logPanelController?.Refresh();
            });
            _finalCodePreviewWindow?.RefreshTheme();
            foreach (var session in _editorSessions)
                session.DetachedWindow?.RefreshTheme();
        });
    }
}
