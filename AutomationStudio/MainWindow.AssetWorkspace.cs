using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.Interaction;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    // A temporary view over the SAME list and drawer. Never persist maximization,
    // change the split fraction, or reparent controls with pending edits.
    public bool AssetsMaximized { get; private set; }

    public bool CompactAssetTiles { get => Bank(Drawer.Assets).CompactAssetTiles; private set => Bank(Drawer.Assets).CompactAssetTiles = value; }

    private void ExpandAssets_Click(object sender, RoutedEventArgs e) =>
        SetAssetsMaximized(!AssetsMaximized);

    private void AssetPage_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting) return;
        if (_focusMode) ToggleFocusMode();
        if (!AssetsMaximized) ShowPersonalAssets();
        SetAssetsMaximized(!AssetsMaximized);
    }

    private void WorkspacePanel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name } && Enum.TryParse<Drawer>(name, out var next)) OpenDrawer(next);
    }

    private void SetAssetsMaximized(bool expand)
    {
        if (expand == AssetsMaximized || expand && IsExecuting) return;
        CancelDockDrag();
        if (expand)
        {
            _expanded = Bank(Drawer.Assets);
            ActivateBank(_expanded);
        }
        using var scope = InBank(_expanded ?? Bank(Drawer.Assets));
        AssetsMaximized = expand;
        if (!expand) _expanded = null;
        OnPropertyChanged(nameof(AssetsMaximized));
        Grid.SetRow(DrawerBody, expand ? 0 : 2);
        Grid.SetRowSpan(DrawerBody, expand ? 3 : 1);
        Selector.SetIsSelected(AssetPageTab, expand);
        EditorWindowBar.Opacity = expand ? .73 : 1;
        RestoreAssetPage.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        DockedBrowserTitle.Visibility = BrowserPin.Visibility = CloseAssetsButton.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
        EditorArea.Visibility = expand ? Visibility.Hidden : Visibility.Visible;
        AssetDetails.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        ExpandAssetsButton.CommandParameter = FindResource(expand ? "Glyph.RestoreAssets" : "Glyph.MaxAssets");
        string label = expand ? "还原资产浏览器 · Esc" : "最大化资产浏览器";
        ExpandAssetsButton.ToolTip = label;
        AutomationProperties.SetName(ExpandAssetsButton, label);
        RenderDrawer();
        UpdateEditorToolbarVisibility();
        LayoutAssetBrowser();
        RefreshAssetDetails();
        if (!expand && !Showing(Drawer.Assets))
        {
            TryGetActiveEditorSurface()?.GraphViewport.Focus();
            return;
        }
        ContentBrowserListBox.Focus();
        if (ContentBrowserListBox.SelectedItem is ContentAssetViewModel selected)
            ContentBrowserListBox.ScrollIntoView(selected);
    }

    private void AssetLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        LayoutAssetBrowser();
    }
    private void TreeWidth_DragDelta(object sender, DragDeltaEventArgs e) => LayoutAssetBrowser();

    private void LayoutAssetBrowser()
    {
        double width = ContentBrowserBodyGrid.ActualWidth;
        if (width <= 0) return;
        bool large = AssetsMaximized;
        double details = large ? Math.Clamp(width * .228, 204, 342) : 0;
        if (large) AssetDetails.Width = details;
        ContentTreeColumn.MaxWidth = Math.Clamp(width - details - (large ? 408 : 231), 120, 420);
        double remaining = width - details - Math.Min(ContentTreeColumn.Width.Value, ContentTreeColumn.MaxWidth) - 7;
        bool shortPane = ContentBrowserBodyGrid.ActualHeight < 165;
        bool compact = !large && ContentBrowserBodyGrid.ActualHeight < 207;
        if (compact != CompactAssetTiles)
        {
            CompactAssetTiles = compact;
            OnPropertyChanged(nameof(CompactAssetTiles));
        }
        BrowserActions.Visibility = shortPane ? Visibility.Collapsed : Visibility.Visible;
        bool facets = large || remaining >= 590 && !shortPane;
        AssetFacets.BorderThickness = large ? new Thickness(0, 0, 0, 2) : new Thickness(0, 0, 2, 0);
        AssetFacets.Visibility = facets ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(AssetFacets, large ? Dock.Top : Dock.Left);
        FacetButtons.Orientation = large ? Orientation.Horizontal : Orientation.Vertical;
        FacetButtons.Width = large ? double.NaN : Math.Clamp(remaining * .17, 108, 164);
        foreach (var button in FacetButtons.Children.OfType<Button>())
            button.Margin = large ? new Thickness(0, 0, 5, 0) : new Thickness(0, 0, 0, 1);
        FacetTitle.Visibility = large ? Visibility.Collapsed : Visibility.Visible;
        FolderHeading.Visibility = shortPane ? Visibility.Collapsed : Visibility.Visible;
        BrowserTraceTab.Visibility = BrowserLogTab.Visibility = width >= 615 ? Visibility.Visible : Visibility.Collapsed;
        ContentMatchCount.Visibility = width >= 450 ? Visibility.Visible : Visibility.Collapsed;
        SyncAssetFacets();
    }

    private void BrowserQueryRow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        double width = e.NewSize.Width;

        ContentTypeFilter.Width = width < 315 ? 82 : 98;
        UndoAssetButton.Visibility = RedoAssetButton.Visibility = width < 250 ? Visibility.Collapsed : Visibility.Visible;
        BrowserSave.Visibility = width < 490 ? Visibility.Collapsed : Visibility.Visible;
        _scope!.Part<Button>("SaveSelection").Style = (Style)FindResource(width < 395 ? "WorkbenchIcon" : "WorkbenchTool");
        _scope.Part<Button>("DirtyFilter").Padding = new Thickness(width < 310 ? 1 : 6, 1, width < 310 ? 1 : 6, 1);
        BrowserImport.Visibility = width < 330 ? Visibility.Collapsed : Visibility.Visible;
        BreadcrumbBox.Visibility = width >= 390 ? Visibility.Visible : Visibility.Collapsed;
        BreadcrumbBox.Width = Math.Clamp(width * .44, 124, 535);
        UpdateContentBreadcrumb();
    }

    private void AssetFacet_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value } && int.TryParse(value, out int index))
            ContentTypeFilter.SelectedIndex = index;
    }

    private void SyncAssetFacets()
    {
        foreach (var button in FacetButtons.Children.OfType<Button>())
            Selector.SetIsSelected(button, Equals(button.Tag, ContentTypeFilter.SelectedIndex.ToString()));
        ContentTypeFilter.Visibility = AssetFacets.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    // The maximized browser covers the editor, but it does not change the active session.
    // Never use a hidden tab as a fallback for an ambiguous selection.
    private bool ActivateBrowserTarget(string command, bool allowLibrary = false)
    {
        if (!AssetsMaximized) return true;
        if (IsExecuting || _isClosing || _projectBusy || _recoveryPending) return false;
        if (!PersonalAssets.IsVisible || !ContentBrowserListBox.IsVisible)
        {
            SetStatus($"请先打开要{command}的资产，当前页面不执行后台脚本。");
            return false;
        }
        string expected = allowLibrary ? "脚本或函数库" : "脚本";
        if (ContentFolderListBox.IsKeyboardFocusWithin || _contentFolderSelectionActive ||
            ContentBrowserListBox.SelectedItems.Count != 1 ||
            ContentBrowserListBox.SelectedItem is not ContentAssetViewModel target ||
            target.IsFolder || !allowLibrary && target.Kind != ContentAssetKind.Script ||
            !ContentBrowserItems.Contains(target) || !ContentVisibleItems.Contains(target))
        {
            SetStatus($"请只选择一个{expected}再{command}。");
            return false;
        }
        if (target.IsEditing)
        {
            SetStatus($"请先结束重命名，再{command}。");
            return false;
        }

        var detached = _editorSessions.FirstOrDefault(s => s.ContentAsset == target && s.DockMode == EditorDockMode.Detached);
        if (detached?.DetachedWindow is { } host)
        {
            SetAssetsMaximized(false);
            if (host.WindowState == WindowState.Minimized) host.WindowState = WindowState.Normal;
            host.Activate();
            if (!ActivateEditorSessionForSurfaceInteraction(detached)) return false;
        }
        else OpenOrActivateAsset(target);
        if (_activeEditorSession?.ContentAsset == target && _activeContentAsset == target && !AssetsMaximized) return true;
        SetStatus($"未能打开「{target.Name}」，已取消{command}。");
        return false;
    }

    private void AssetSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        if (ReferenceEquals(e.OriginalSource, ContentBrowserListBox))
        {
            RefreshAssetDetails();
            if (IsLoaded) QueueLayoutSave();
        }
    }

    private void RefreshAssetDetails()
    {
        UpdateSaveSelection();
        int count = ContentBrowserListBox.SelectedItems.Count;
        ContentMatchCount.Text = count == 0 ? $"{ContentVisibleItems.Count} 项" : $"{ContentVisibleItems.Count} 项 · 已选 {count}";
        if (!AssetsMaximized)
        {
            AssetPreview.Asset = null;
            return;
        }
        var asset = count == 1 ? ContentBrowserListBox.SelectedItem as ContentAssetViewModel : null;
        AssetPreview.Asset = asset;
        AssetDetailOpen.Visibility = AssetPreview.Visibility = asset is null ? Visibility.Collapsed : Visibility.Visible;
        AssetDetailRows.Children.Clear();
        if (asset == null)
        {
            AssetDetailName.Text = count > 0 ? $"已选择 {count} 项" : "未选择资产";
            AssetDetailPath.Text = count > 0 ? "选择单个资产查看详情。" : "选择脚本或函数库查看详情。";
            return;
        }
        AssetDetailName.Text = asset.Name;
        AssetDetailPath.Text = "内容 / " + GetContentAssetPath(asset).Replace("/", " / ");
        AssetDetailOpen.Content = asset.IsFolder ? "进入文件夹" : "打开编辑";
        Detail("类型", asset.KindLabel);
        if (asset.IsFolder)
            Detail("直接包含", $"{ContentBrowserItems.Count(x => x.ParentFolderId == asset.Id)} 项");
        else
        {
            if (asset.ShowScriptEnableToggle)
            {
                Detail("事件图表", asset.EventGraphs.Count.ToString());
                Detail("已保存", asset.SavedRunSummary);
                Detail("快捷键响应", asset.ResponseLabel);
                Detail("当前热键", asset.TriggerSummary);
                if (asset.PendingLine is { } pending) Detail("待保存", pending);
                if (asset.RunEditError is { } issue) Detail("设置有误", issue);
            }
            Detail("函数", asset.Functions.Count.ToString());
            var shortcuts = new List<string>();
            void Hint(EditorShortcutAction action, string name)
            {
                var key = ShortcutText(action);
                if (!string.IsNullOrWhiteSpace(key)) shortcuts.Add($"{key} {name}");
            }
            if (asset.Kind == ContentAssetKind.Script)
            {
                Hint(EditorShortcutAction.TrialRun, "试跑");
                Hint(EditorShortcutAction.StepDebug, "单步");
            }
            Hint(EditorShortcutAction.Compile, "编译");
            if (shortcuts.Count > 0)
                Detail("当前选择", string.Join("   ", shortcuts));
        }
        AssetPreview.InvalidateVisual();
    }

    private void Detail(string title, string value)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
        var key = new TextBlock { Text = title, Width = 72 };
        key.SetResourceReference(TextBlock.ForegroundProperty, "EditorMutedTextBrush");
        panel.Children.Add(key);
        panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right });
        var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = panel };
        border.SetResourceReference(Border.BorderBrushProperty, "EditorToolbarSeparatorBrush");
        AssetDetailRows.Children.Add(border);
    }

    private void AssetDetailOpen_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || ContentBrowserListBox.SelectedItems.Count != 1 ||
            ContentBrowserListBox.SelectedItem is not ContentAssetViewModel asset) return;
        if (asset.IsFolder) EnterContentFolder(asset);
        else OpenContentAsset(asset);
    }
}
