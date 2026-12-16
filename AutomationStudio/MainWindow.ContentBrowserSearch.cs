using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private bool _updatingContentSearch;

    private void InstallContentBrowserSearchBox()
    {
        // 兼容 1.2 选类型时自动写入文本框的 type: 语法，恢复后只显示一次。
        var saved = ContentBrowserQuery.Parse(_appSettings.ContentBrowserFilter, _appSettings.ContentBrowserTypeFilter);
        ContentSearchInput.Text = string.Join(" ", saved.Terms);
        ContentTypeFilter.SelectedIndex = ContentTypeIndex(saved.Kind);
        RememberContentSearch();
        ContentSearchInput.TextChanged += ContentSearchInput_TextChanged;
        ContentTypeFilter.SelectionChanged += ContentTypeFilter_SelectionChanged;
        ContentBrowserHeaderBar.SizeChanged += ContentBrowserHeaderBar_SizeChanged;
        RefreshContentVisibleItemsForCurrentFolder();
    }

    private void RememberContentSearch()
    {
        _appSettings.ContentBrowserFilter = ContentSearchInput.Text;
        _appSettings.ContentBrowserTypeFilter = ContentTypeFilter.SelectedIndex switch
        {
            1 => "script", 2 => "function", 3 => "folder", _ => null,
        };
    }

    private static int ContentTypeIndex(ContentAssetKind? kind) => kind switch
    {
        ContentAssetKind.Script => 1, ContentAssetKind.FunctionLibrary => 2, ContentAssetKind.Folder => 3, _ => 0
    };

    private void ContentSearchInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingContentSearch) return;
        _appSettings.ContentBrowserFilter = ContentSearchInput.Text;
        var query = CurrentContentQuery();
        _updatingContentSearch = true;
        try { ContentTypeFilter.SelectedIndex = ContentTypeIndex(query.Kind); }
        finally { _updatingContentSearch = false; }
        QueueLayoutSave();
        RefreshContentResults(query);
    }

    private void ContentTypeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingContentSearch) return;
        var current = CurrentContentQuery();
        SetContentSearch(current.HasInlineType ? string.Join(" ", current.Terms) : ContentSearchInput.Text,
            ContentTypeFilter.SelectedIndex);
    }

    private ContentBrowserQuery CurrentContentQuery() =>
        ContentBrowserQuery.Parse(_appSettings.ContentBrowserFilter, _appSettings.ContentBrowserTypeFilter);

    private void SetContentSearch(string text = "", int index = 0)
    {
        _updatingContentSearch = true;
        try
        {
            if (ContentSearchInput.Text != text) ContentSearchInput.Text = text;
            ContentTypeFilter.SelectedIndex = index;
            RememberContentSearch();
        }
        finally { _updatingContentSearch = false; }
        QueueLayoutSave();
        RefreshContentResults(CurrentContentQuery());
    }

    private void ClearContentSearch_Click(object sender, RoutedEventArgs e)
    {
        SetContentSearch();
        ContentSearchInput.Focus();
    }

    private void ContentEmptyButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentContentQuery().IsFiltered) ClearContentSearch_Click(sender, e);
        else NewScriptAsset_Click(sender, e);
    }

    private void ContentSearchInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ClearContentSearch_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Enter && ContentVisibleItems.FirstOrDefault() is { } result)
        {
            e.Handled = true;
            _contentFolderSelectionActive = false;
            ContentBrowserListBox.SelectedItem = result;
            ContentBrowserListBox.ScrollIntoView(result);
            if (e.Key == Key.Enter && !IsExecuting)
            {
                if (result.IsFolder)
                {
                    SetContentSearch();
                    EnterContentFolder(result);
                }
                else OpenContentAsset(result);
            }
            else
            {
                ContentBrowserListBox.UpdateLayout();
                if (ContentBrowserListBox.ItemContainerGenerator.ContainerFromItem(result) is ListBoxItem item)
                    item.Focus();
            }
        }
    }

    private void RefreshContentResults(ContentBrowserQuery query)
    {
        var index = GetContentBrowserIndex();
        var previous = ContentBrowserListBox.SelectedItems.Cast<ContentAssetViewModel>().ToArray();
        ContentVisibleItems.ReplaceAll(query.Find(index, _currentContentFolderId).Where(a => !HiddenLesson(a)));
        if (previous.Length > 0 && ContentBrowserListBox.SelectionMode != System.Windows.Controls.SelectionMode.Single)
        {
            var visible = ContentVisibleItems.ToHashSet();
            foreach (var item in previous)
                if (visible.Contains(item) && !ContentBrowserListBox.SelectedItems.Contains(item))
                    ContentBrowserListBox.SelectedItems.Add(item);
        }
        ContentMatchCount.Text = $"{ContentVisibleItems.Count} 项";
        ContentSearchHint.Visibility = ContentSearchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearContentSearch.Visibility = query.IsFiltered || ContentSearchInput.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ContentEmptyPanel.Visibility = ContentVisibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ContentEmptyText.Text = query.IsFiltered ? "当前目录没有匹配的资产" : "当前目录为空";
        ContentEmptyButton.Content = query.IsFiltered ? "清除筛选" : "新建脚本";
    }

    private void Asset_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: ContentAssetViewModel asset } item ||
            !ReferenceEquals(e.OriginalSource, item)) return;
        var text = $"内容 / {GetContentAssetPath(asset).Replace("/", " / ")}";
        if (asset.ShowScriptEnableToggle)
            text += $"\n{(asset.IsScriptEnabled ? "已启用" : "已禁用")}  ·  {asset.TriggerSummary}  ·  {asset.RunSummary}";
        item.SetCurrentValue(FrameworkElement.ToolTipProperty, text);
    }

    private void ContentBrowserHeaderBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        BrowserTitle.Visibility = width < 430 ? Visibility.Collapsed : Visibility.Visible;
        ContentMatchCount.Visibility = width < 540 ? Visibility.Collapsed : Visibility.Visible;
        ContentSearchField.Width = Math.Clamp(width - 248, 92, width < 700 ? 170 : 244);
        ContentBreadcrumbBar.Visibility = BreadcrumbSeparator.Visibility =
            width < 620 ? Visibility.Collapsed : Visibility.Visible;
        UpdateContentBreadcrumb();
    }

    private void UpdateContentBreadcrumb()
    {
        ContentBreadcrumbBar.Children.Clear();
        var path = new List<ContentAssetViewModel>();
        var id = _currentContentFolderId;
        var visited = new HashSet<string>();
        var map = GetContentBrowserIndex().AssetById;
        while (id is not null && visited.Add(id) && map.TryGetValue(id, out var folder) && folder.IsFolder)
        {
            path.Add(folder);
            id = folder.ParentFolderId;
        }
        path.Reverse();

        double width = ContentBrowserHeaderBar.ActualWidth;
        int max = width < 830 ? 1 : width < 1040 ? 2 : 4;
        if (path.Count == 0 || width >= 810)
            AddBreadcrumb("内容", null, path.Count == 0);
        if (path.Count > max)
        {
            var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenuStyle") };
            if (width < 810)
            {
                var root = new MenuItem { Header = "内容" };
                root.Click += (_, _) => EnterContentFolder(null);
                menu.Items.Add(root);
            }
            foreach (var ancestor in path.Take(path.Count - max))
            {
                var item = new MenuItem { Header = ancestor.Name };
                item.Click += (_, _) => EnterContentFolder(ancestor);
                menu.Items.Add(item);
            }
            AddBreadcrumb("…", null, false, menu);
        }
        for (int i = Math.Max(0, path.Count - max); i < path.Count; i++)
            AddBreadcrumb(path[i].Name, path[i], i == path.Count - 1);
    }

    private void AddBreadcrumb(string name, ContentAssetViewModel? folder, bool current, ContextMenu? menu = null)
    {
        if (ContentBreadcrumbBar.Children.Count > 0)
        {
            var separator = new TextBlock
            {
                Text = "/", Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            separator.SetResourceReference(TextBlock.ForegroundProperty, "StatusMutedBrush");
            ContentBreadcrumbBar.Children.Add(separator);
        }
        var label = new TextBlock
        {
            Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 90,
            ToolTip = folder is null ? name : GetContentAssetPath(folder),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (current)
        {
            label.SetResourceReference(TextBlock.ForegroundProperty, "EditorTextBrightBrush");
            ContentBreadcrumbBar.Children.Add(label);
            return;
        }
        var button = new Button
        {
            Content = label, Style = (Style)FindResource("TopToolbarButtonStyle"),
            Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0),
            ContextMenu = menu, ToolTip = menu is null ? $"进入 {name}" : "上级文件夹",
        };
        label.ToolTip = null;
        button.SetResourceReference(Button.ForegroundProperty, "EditorSelectedAccentBrush");
        if (menu is not null) button.Click += ToolMenu_Click;
        else button.Click += (_, _) => EnterContentFolder(folder);
        ContentBreadcrumbBar.Children.Add(button);
    }
}
