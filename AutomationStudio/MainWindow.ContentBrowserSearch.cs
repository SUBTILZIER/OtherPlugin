using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AutomationStudioWpf;

public partial class MainWindow
{

    private void InstallContentBrowserSearchBox()
    {
        // 兼容 1.2 选类型时自动写入文本框的 type: 语法，恢复后只显示一次。
        var saved = ContentBrowserQuery.Parse(Bank(Drawer.Assets).Filter, Bank(Drawer.Assets).TypeFilter);
        ContentSearchInput.Text = string.Join(" ", saved.Terms);
        ContentTypeFilter.SelectedIndex = ContentTypeIndex(saved.Kind);
        RememberContentSearch();
        ContentSearchInput.TextChanged += ContentSearchInput_TextChanged;
        ContentTypeFilter.SelectionChanged += ContentTypeFilter_SelectionChanged;

        RefreshContentVisibleItemsForCurrentFolder();
    }

    private void RememberContentSearch()
    {
        Bank(Drawer.Assets).Filter = ContentSearchInput.Text;
        Bank(Drawer.Assets).TypeFilter = ContentTypeFilter.SelectedIndex switch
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
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        if (_updatingContentSearch) return;
        Bank(Drawer.Assets).Filter = ContentSearchInput.Text;
        var query = CurrentContentQuery();
        _updatingContentSearch = true;
        try { ContentTypeFilter.SelectedIndex = ContentTypeIndex(query.Kind); }
        finally { _updatingContentSearch = false; }
        QueueLayoutSave();
        RefreshContentResults(query);
    }

    private void ContentTypeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        if (_updatingContentSearch) return;
        var current = CurrentContentQuery();
        SetContentSearch(current.HasInlineType ? string.Join(" ", current.Terms) : ContentSearchInput.Text,
            ContentTypeFilter.SelectedIndex);
    }

    private ContentBrowserQuery CurrentContentQuery() =>
        ContentBrowserQuery.Parse(Bank(Drawer.Assets).Filter, Bank(Drawer.Assets).TypeFilter);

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
        if (Bank(Drawer.Assets).DirtyOnly) ToggleDirty_Click(sender, e);
        else if (CurrentContentQuery().IsFiltered) ClearContentSearch_Click(sender, e);
        else NewScriptAsset_Click(sender, e);
    }

    private void ContentSearchInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (AssetsMaximized && ContentSearchInput.Text.Length == 0 && !CurrentContentQuery().IsFiltered)
                SetAssetsMaximized(false);
            else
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
        var results = query.Find(index, _currentContentFolderId);
        bool dirtyOnly = Bank(Drawer.Assets).DirtyOnly;
        Selector.SetIsSelected(Bank(Drawer.Assets).Part<Button>("DirtyFilter"), dirtyOnly);
        if (dirtyOnly)
            results = (query.IsFiltered ? query.Find(index, null) : ContentBrowserItems)
                .Where(a => !a.IsFolder && a.HasUnsavedChanges).OrderBy(a => a.Name);
        if (!ContentVisibleItems.SequenceEqual(results)) ContentVisibleItems.ReplaceAll(results);
        if (previous.Length > 0 && ContentBrowserListBox.SelectionMode != System.Windows.Controls.SelectionMode.Single)
        {
            var visible = ContentVisibleItems.ToHashSet();
            foreach (var item in previous)
                if (visible.Contains(item) && !ContentBrowserListBox.SelectedItems.Contains(item))
                    ContentBrowserListBox.SelectedItems.Add(item);
        }
        SyncAssetFacets();
        RefreshAssetDetails();
        ContentSearchHint.Visibility = ContentSearchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearContentSearch.Visibility = query.IsFiltered || ContentSearchInput.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ContentEmptyPanel.Visibility = ContentVisibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ContentEmptyText.Text = dirtyOnly ? "没有匹配的未保存资产" : query.IsFiltered ? "当前目录没有匹配的资产" : "当前目录为空";
        ContentEmptyButton.Content = dirtyOnly ? "返回当前目录" : query.IsFiltered ? "清除筛选" : "新建脚本";
    }

    private void Asset_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: ContentAssetViewModel asset } item ||
            !ReferenceEquals(e.OriginalSource, item)) return;
        var text = $"内容 / {GetContentAssetPath(asset).Replace("/", " / ")}";
        if (asset.ShowScriptEnableToggle)
            text += $"\n{asset.SavedRunSummary}  ·  {asset.ScriptEnabledToolTip}";
        if (asset.ShowDirtyMark) text += "\n有未保存的修改";
        item.SetCurrentValue(FrameworkElement.ToolTipProperty, text);
    }

    private void UpdateContentBreadcrumb()
    {
        ContentBreadcrumbBar.Children.Clear();
        if (Bank(Drawer.Assets).DirtyOnly)
        {
            ContentBreadcrumbBar.Children.Add(new TextBlock { Text = "全部未保存", VerticalAlignment = VerticalAlignment.Center });
            return;
        }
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

        double width = BreadcrumbBox.Width;
        int max = width < 275 ? 1 : width < 420 ? 2 : 3;
        if (path.Count == 0 || width >= 220)
            AddBreadcrumb("内容", null, path.Count == 0);
        if (path.Count > max || width < 220 && path.Count > 0)
        {
            var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenuStyle") };
            if (width < 220)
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
                Text = "›", Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            separator.SetResourceReference(TextBlock.ForegroundProperty, "StatusMutedBrush");
            ContentBreadcrumbBar.Children.Add(separator);
        }
        var label = new TextBlock
        {
            Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Clamp(BreadcrumbBox.Width - 90, 40, 84),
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
