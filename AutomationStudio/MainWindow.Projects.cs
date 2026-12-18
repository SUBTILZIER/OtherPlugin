using System.IO;
using System.Windows;
using System.Windows.Controls;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private bool _projectBusy;

    private async void CheckResources_Click(object sender, RoutedEventArgs e)
    {
        if (_projectBusy || IsExecuting) return;
        _projectBusy = true;
        try
        {
            CommitInspectorAndSnapshotAllSessions();
            var assets = DiagnosticAssets().Select(GraphLibraryMapper.ToContentAssetModel)
                .Select(GraphLibraryMapper.ToContentAssetViewModel).ToList();
            int count = assets.SelectMany(a => a.EventGraphs.Concat(a.Functions)).Sum(g => GraphResources.Images(g.Graph).Count());
            SetStatus($"正在检查 {count} 项图片引用与外部程序…");
            var issues = await Task.Run(() => GraphResources.Inspect(assets, Environment.CurrentDirectory));
            if (_isClosing) return;
            ShowIssues(issues, "资源检查");
            OpenDrawer(Drawer.Issues, peek: true);
            ResetIssueFilters();
            SetStatus($"资源检查完成 · {count} 项静态图片引用 · {issues.Count} 项异常");
        }
        catch (Exception ex) { SetStatus($"资源检查失败：{ex.Message}"); }
        finally { _projectBusy = false; }
    }

    private async void ExportProject_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _projectBusy || !CommitEditorInputs() || !ActivateBrowserTarget("打包")) return;
        if ((_activeContentAsset ?? PreviewScript) is not { Kind: ContentAssetKind.Script } script)
        {
            SetStatus("请先打开要导出的脚本。");
            return;
        }
        _projectBusy = true;
        try
        {
            CommitInspectorAndSnapshotAllSessions();
            var model = ProjectArchive.Create(script.IsPractice ? new[] { script } : ContentBrowserItems, script);
            var paths = model.References().Select(i => i.Path).Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var files = paths.Select(p => ImageAssetStore.TryGetName(p, out var name)
                ? $"图片库 · {name[..12]}{Path.GetExtension(name)}" : Path.GetFullPath(p)).ToList();
            if (!ReviewProject("导出项目包", model, files, export: true)) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = AppBrand.ProjectFilter, AddExtension = true,
                DefaultExt = ".aspack", FileName = string.Concat(script.Name.Split(Path.GetInvalidFileNameChars())),
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != true) return;
            SetStatus("正在打包并校验图片…");
            string path = dialog.FileName;
            int count = await Task.Run(() => ProjectArchive.Write(path, model, Environment.CurrentDirectory));
            if (!_isClosing) SetStatus($"已导出 {model.Assets.Count} 个资产 · {count} 张图片 · {path}");
        }
        catch (Exception ex)
        {
            if (!_isClosing) ThemedDialog.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _projectBusy = false; }
    }

    private async void ImportProject_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _projectBusy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = AppBrand.ProjectFilter };
        if (dialog.ShowDialog(this) != true) return;
        await ImportProjectAsync(dialog.FileName);
    }

    private async Task ImportProjectAsync(string path)
    {
        if (_projectBusy || IsExecuting || _isClosing) return;
        _projectBusy = true;
        try
        {
            var project = await Task.Run(() => ProjectArchive.Read(path));
            if (_isClosing || IsExecuting || !IsActive) { SetStatus("已取消导入。"); return; }
            var images = project.Images.Select(p => $"{Path.GetFileName(p.Key)[..12]}…   ·   {p.Value.Length:N0} 字节").ToList();
            if (!ReviewProject("导入项目包", project.Manifest, images, export: false) || IsExecuting) return;
            var result = ProjectArchive.Materialize(project, ContentBrowserItems, _currentContentFolderId);
            foreach (var asset in result.AllClones) ContentBrowserItems.Add(asset);
            RememberAdded(result.AllClones, "导入项目包");
            RefreshContentBrowserViews();
            OpenContentAsset(result.RootClones[0]);
            if (TryCheckpointWorkspace(showPrompt: true))
                SetStatus($"已导入 {result.AllClones.Count} 个资产 · {images.Count} 张图片 · 脚本默认不响应热键，请检查后保存");
        }
        catch (Exception ex)
        {
            if (!_isClosing) ThemedDialog.Show(this, ex.Message, "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _projectBusy = false; }
    }

    private bool ReviewProject(string title, ProjectManifest project, List<string> files, bool export)
    {
        using var suspend = _scriptHotkeyService.SuspendTriggers();
        var dialog = new Window
        {
            Owner = this, Title = title, Icon = Icon, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 560, Height = 426, MinWidth = 406, MinHeight = 300, ShowInTaskbar = false,
        };
        dialog.SetResourceReference(BackgroundProperty, "EditorRootBackgroundBrush");
        dialog.SetResourceReference(ForegroundProperty, "EditorTextBrush");
        var root = new DockPanel { Margin = new Thickness(20) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var confirm = new Button { Content = export ? "选择保存位置…" : "导入为副本", Padding = new Thickness(16, 6, 16, 6) };
        confirm.SetResourceReference(StyleProperty, "PrimaryAction");
        confirm.Click += (_, _) => dialog.DialogResult = true;
        footer.Children.Add(new Button { IsCancel = true, Content = "取消", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) });
        footer.Children.Add(confirm);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var heading = new TextBlock
        {
            Text = $"{project.Assets[0].Name}  ·  {project.Graphs.Count()} 个图表  ·  {files.Count} 项图片",
            TextWrapping = TextWrapping.Wrap, FontSize = 17, FontWeight = FontWeights.SemiBold,
        };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var caption = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12),
            Text = export ? "仅打包此脚本、引用的函数和下列静态图片。运行中生成的路径、外部程序需要在目标电脑另行配置。"
                : "将创建新资产，不覆盖已有脚本。导入后脚本默认不响应热键，请先检查外部程序、窗口和输入动作。",
        };
        caption.SetResourceReference(ForegroundProperty, "EditorMutedTextBrush");
        DockPanel.SetDock(caption, Dock.Top);
        root.Children.Add(caption);
        var list = new StackPanel();
        foreach (string line in project.Assets.Select(a => $"• {a.Name}").Concat(files))
            list.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 4, 4) });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Margin = new Thickness(0, 0, 0, 14) };
        scroll.SetResourceReference(BackgroundProperty, "EditorPanelElevatedBrush");
        root.Children.Add(scroll);
        dialog.Content = root;
        return dialog.ShowDialog() == true;
    }

    private void OpenRunner_Click(object sender, RoutedEventArgs e) => ShowSavedRunner();

    internal void ShowSavedRunner()
    {
        if (_isClosing) return;
        if (OwnedWindows.OfType<RunnerWindow>().FirstOrDefault() is { } active)
        {
            if (active.WindowState == WindowState.Minimized) active.WindowState = WindowState.Normal;
            active.Activate();
            return;
        }
        if (!IsVisible || WindowState == WindowState.Minimized) ActivateFromSecondInstance();
        if (IsExecuting || _restoredWorkspace || _recoveryPending || _projectBusy || _mousePickController.IsActive ||
            !IsEnabled || OwnedWindows.OfType<Window>().Any(w => w.IsVisible && w.IsActive && w is not Help.HelpCenter))
        {
            SetStatus("请先停止运行、结束当前操作并保存工作区。");
            return;
        }
        var savedIds = ContentBrowserItems.Where(a => SavedFor(a) != null).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var current = AssetsMaximized
            ? ContentBrowserListBox.SelectedItems.Count == 1 && PersonalAssets.IsVisible
                ? ContentBrowserListBox.SelectedItem as ContentAssetViewModel : null
            : _activeContentAsset ?? PreviewScript;
        using var suspension = _scriptHotkeyService.SuspendTriggers();
        try
        {
            new RunnerWindow(savedIds, current is { Kind: ContentAssetKind.Script } ? current.Id : null) { Owner = this, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();
        }
        catch (Exception ex) { SetStatus($"打开运行器失败：{ex.Message}"); }
    }
}
