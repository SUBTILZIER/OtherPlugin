using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using MouseButton = System.Windows.Input.MouseButton;
using DragDropEffects = System.Windows.DragDropEffects;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private enum ContentDropAction
    {
        Cancel,
        Move,
        Copy,
    }

    private void NewContentFolder_Click(object sender, RoutedEventArgs e) => AddContentAsset(ContentAssetKind.Folder, "新文件夹");

    private void NewScriptAsset_Click(object sender, RoutedEventArgs e) => AddContentAsset(ContentAssetKind.Script, "新脚本");

    private void NewFunctionLibraryAsset_Click(object sender, RoutedEventArgs e) => AddContentAsset(ContentAssetKind.FunctionLibrary, "新函数库");

    private void ContentBrowserListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            (HasVisualAncestor<System.Windows.Controls.Primitives.ToggleButton>(source) || HasVisualAncestor<TextBox>(source)))
            return;
        _contentFolderSelectionActive = false;
        if (GetContentAssetFromMouseEvent(e) is not { } asset)
            return;

        if (asset.Kind == ContentAssetKind.Folder)
            EnterContentFolder(asset);
        else
            OpenContentAsset(asset);
    }

    private void ContentFolderListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _contentFolderSelectionActive = true;
        if (GetContentAssetFromMouseEvent(e) is not { IsFolder: true } folder)
            return;

        EnterContentFolder(ReferenceEquals(folder, _rootContentFolder) ? null : folder);
        e.Handled = true;
    }

    private void ContentFolderItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            (HasVisualAncestor<System.Windows.Controls.Button>(source) || HasVisualAncestor<TextBox>(source)))
            return;

        if (sender is not ListBoxItem { DataContext: ContentAssetViewModel { IsFolder: true } folder })
            return;

        _contentFolderSelectionActive = true;
        ContentFolderListBox.SelectedItem = folder;
        ContentBrowserListBox.SelectedItem = null;
        EnterContentFolder(ReferenceEquals(folder, _rootContentFolder) ? null : folder);
        e.Handled = true;
    }

    private void ContentFolderToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: ContentAssetViewModel { IsFolder: true } folder })
            return;

        ToggleBankFolder(folder);
        RefreshContentBrowserViews();
        e.Handled = true;
    }

    private void ContentAsset_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _contentFolderSelectionActive = false;
        _contentBrowserContextTargetsAsset = true;
        _contentBrowserContextTargetAsset = sender is ListBoxItem { DataContext: ContentAssetViewModel item } ? item : null;
        if (_contentBrowserContextTargetAsset is not null)
            ContentBrowserListBox.SelectedItem = _contentBrowserContextTargetAsset;
    }

    private void ContentBrowserListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _contentFolderSelectionActive = false;
        _contentBrowserContextTargetsAsset = GetContentAssetFromMouseEvent(e) is not null;
        _contentBrowserContextTargetAsset = GetContentAssetFromMouseEvent(e);
        if (!_contentBrowserContextTargetsAsset)
        {
            ContentBrowserListBox.SelectedItem = null;
            ContentFolderListBox.SelectedItem = null;
            ContentBrowserListBox.Focus();
        }
    }

    private void ContentBrowserContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var selected = _contentBrowserContextTargetAsset ?? GetSelectedContentAsset();
        var assetVisibility = selected is not null ? Visibility.Visible : Visibility.Collapsed;
        var newVisibility = selected is not null ? Visibility.Collapsed : Visibility.Visible;

        ContentBrowserOpenMenuItem.Visibility = assetVisibility;
        ContentBrowserRenameMenuItem.Visibility = assetVisibility;
        ContentBrowserDeleteMenuItem.Visibility = assetVisibility;
        ContentBrowserPropertiesMenuItem.Visibility =
            selected?.Kind == ContentAssetKind.Script ? Visibility.Visible : Visibility.Collapsed;
        ContentBrowserToggleScriptEnabledMenuItem.Visibility =
            selected?.Kind == ContentAssetKind.Script ? Visibility.Visible : Visibility.Collapsed;
        UpdateScriptEnabledMenuItem(selected);
        ContentBrowserAssetMenuSeparator.Visibility = assetVisibility;
        ContentBrowserNewScriptMenuItem.Visibility = newVisibility;
        ContentBrowserNewFolderMenuItem.Visibility = newVisibility;
        ContentBrowserNewLibraryMenuSeparator.Visibility = newVisibility;
        ContentBrowserNewFunctionLibraryMenuItem.Visibility = newVisibility;
    }

    private void ContentBrowserContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _contentBrowserContextTargetAsset = null;
        _contentBrowserContextTargetsAsset = false;
    }

    private void OpenContentAssetMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((_contentBrowserContextTargetAsset ?? GetSelectedContentAsset()) is not { } asset)
            return;

        _contentBrowserContextTargetAsset = null;
        _contentBrowserContextTargetsAsset = false;
        if (asset.Kind == ContentAssetKind.Folder)
            EnterContentFolder(ReferenceEquals(asset, _rootContentFolder) ? null : asset);
        else
            OpenContentAsset(asset);

        e.Handled = true;
    }

    private void ContentFolder_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: ContentAssetViewModel item })
        {
            ContentFolderListBox.SelectedItem = item;
            ContentBrowserListBox.SelectedItem = null;
            _contentFolderSelectionActive = true;
            _contentBrowserContextTargetAsset = item;
            if (!ReferenceEquals(item, _rootContentFolder))
                ContentFolderListBox.Focus();
        }
    }

    private void ContentBrowserListBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _contentDragStartPoint = e.GetPosition(ContentBrowserListBox);
            return;
        }

        var current = e.GetPosition(ContentBrowserListBox);
        if (Math.Abs(current.X - _contentDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _contentDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        if (ContentBrowserListBox.SelectedItem is ContentAssetViewModel asset && !ReferenceEquals(asset, _rootContentFolder))
            DragDrop.DoDragDrop(ContentBrowserListBox, new System.Windows.DataObject(typeof(ContentAssetViewModel), asset), DragDropEffects.Move | DragDropEffects.Copy);
    }

    private void ContentFolder_DragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(ContentAssetViewModel))
            ? DragDropEffects.Move | DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void ContentFolder_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ContentAssetViewModel)) ||
            e.Data.GetData(typeof(ContentAssetViewModel)) is not ContentAssetViewModel source)
            return;

        var target = sender is ListBoxItem { DataContext: ContentAssetViewModel item } ? item : null;
        if (target is null || !target.IsFolder)
            return;

        MoveOrCopyContentAsset(source, ReferenceEquals(target, _rootContentFolder) ? null : target.Id);
        e.Handled = true;
    }

    private void RenameContentAssetMenuItem_Click(object sender, RoutedEventArgs e) => StartRenameSelectedContentAsset();

    private void DeleteContentAssetMenuItem_Click(object sender, RoutedEventArgs e) => DeleteSelectedContentAsset();

    private void ContentAssetPropertiesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ShowSelectedScriptProperties();
        _contentBrowserContextTargetsAsset = false;
    }

    private void ContentBrowserToggleScriptEnabledMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((_contentBrowserContextTargetAsset ?? GetSelectedContentAsset()) is not { Kind: ContentAssetKind.Script } asset)
            return;

        SetScriptAssetEnabled(asset, !asset.IsScriptEnabled);
        e.Handled = true;
    }

    private void ContentAssetScriptEnabledCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox { DataContext: ContentAssetViewModel { Kind: ContentAssetKind.Script } asset } checkBox)
            return;

        SetScriptAssetEnabled(asset, checkBox.IsChecked == true);
        // Preserve the OneWay binding so context-menu and workbench changes still reach the badge.
        checkBox.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, asset.IsScriptEnabled);
        e.Handled = true;
    }

    private bool SetScriptAssetEnabled(ContentAssetViewModel asset, bool enabled)
    {
        if (asset.Kind != ContentAssetKind.Script || asset.IsScriptEnabled == enabled)
            return asset.Kind == ContentAssetKind.Script;

        if (!enabled && _scriptRunManager.IsHotkeyRunActive(asset))
        {
            SetStatus($"脚本正在运行，请先使用终止热键或顶部停止按钮：{asset.Name}");
            ThemedDialog.Show(
                this,
                "脚本运行期间不能关闭热键监听。请先使用终止热键或顶部“停止执行”按钮结束脚本。",
                "脚本正在运行",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            UpdateScriptEnabledMenuItem(asset);
            return false;
        }

        asset.IsScriptEnabled = enabled;
        if (enabled)
        {
            var plan = ScriptHotkeyPlan.Build(ContentBrowserItems, a => a.EditingSettings);
            var conflict = plan.Issues.FirstOrDefault(i => i.Involves(asset));
            string? issue = asset.RunEditError ?? conflict?.Message;
            if (issue != null)
            {
                asset.IsScriptEnabled = false;
                if (asset.RunEditError == null && conflict?.Opposite(asset.Id) is { } target)
                    OfferHotkeyTarget(target, "未开启响应", issue);
                else
                    ThemedDialog.Show(this, issue, "请先检查脚本设置", MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateScriptEnabledMenuItem(asset);
                return false;
            }
        }

        bool wasDirty = asset.IsDirty;
        asset.IsDirty = true;
        if (!TryCheckpointWorkspace(showPrompt: true))
        {
            asset.IsScriptEnabled = !enabled;
            asset.IsDirty = wasDirty;
            UpdateScriptEnabledMenuItem(asset);
            return false;
        }
        UpdateEditorSessionChrome();
        UpdateScriptEnabledMenuItem(asset);
        RefreshRunEditBadge();
        RefreshScriptHotkeys();
        RefreshAssetDetails();
        SetStatus($"「{asset.Name}」{asset.ScriptEnabledToolTip}" +
            (!enabled && _published.Find(asset.Id)?.IsScriptEnabled == true ? "保存全部后保留此设置。" : ""));
        return true;
    }

    private void UpdateScriptEnabledMenuItem(ContentAssetViewModel? asset)
    {
        bool enabled = asset?.Kind == ContentAssetKind.Script && asset.IsScriptEnabled;
        ContentBrowserToggleScriptEnabledMenuItem.Header = enabled ? "禁止响应全局快捷键" : "开启全局快捷键响应";
        ContentBrowserToggleScriptEnabledMenuItem.IsChecked = enabled;
        ContentBrowserToggleScriptEnabledMenuItem.ToolTip = enabled
            ? "关闭后，该脚本不再监听全局热键。"
            : "开启后，监听已保存的启动快捷键。";
    }

    private void ContentAssetNameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ContentAssetViewModel item } textBox) return;

        if (e.Key == Key.Enter)
        {
            TryCommitContentAssetRenameValidated(item, textBox, keepFocusOnError: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelContentAssetRenameValidated(item, textBox);
            e.Handled = true;
        }
    }

    private void ContentAssetNameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ContentAssetViewModel item } textBox)
            TryCommitContentAssetRenameValidated(item, textBox, keepFocusOnError: true);
    }

    private void ContentBrowserArea_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox focusedTextBox &&
            focusedTextBox.DataContext is ContentAssetViewModel focusedItem &&
            focusedItem.IsEditing &&
            e.OriginalSource is DependencyObject source &&
            !IsVisualAncestor(focusedTextBox, source))
        {
            CommitContentAssetRename(focusedItem);
        }
    }

    private void AddContentAsset(ContentAssetKind kind, string namePrefix)
    {
        if (IsExecuting) return;
        OpenDrawer(Drawer.Assets);
        Bank(Drawer.Assets).DirtyOnly = false;
        SetContentSearch();
        var asset = CreateContentAsset(kind, CreateUniqueContentName(namePrefix, _currentContentFolderId));
        asset.ParentFolderId = _currentContentFolderId;
        ContentBrowserItems.Add(asset);
        RememberAdded([asset], "新建资产");
        asset.IsEditing = true;
        RefreshContentBrowserViews();
        ContentBrowserListBox.SelectedItem = asset;
        ContentBrowserListBox.ScrollIntoView(asset);
        _contentFolderSelectionActive = false;
        FocusContentRenameTextBox(asset);
        CheckpointWorkspace();
    }

    private ContentAssetViewModel CreateContentAsset(ContentAssetKind kind, string name)
    {
        var asset = new ContentAssetViewModel
        {
            Kind = kind,
            Name = name,
            IsDirty = true,
        };
        if (asset.Kind == ContentAssetKind.Script)
        {
            asset.RunSettings.Normalize();
            asset.EventGraphs.Add(GraphStructureNormalizer.CreateMainEventGraph("主事件图"));
            GraphStructureNormalizer.NormalizeContentAsset(asset);
        }

        return asset;
    }

    private string CreateUniqueContentName(string prefix, string? parentFolderId, ContentAssetViewModel? exclude = null)
    {
        int index = 1;
        string name;
        do
        {
            name = $"{prefix}{index++}";
        }
        while (HasSameLevelContentName(name, parentFolderId, exclude));

        return name;
    }

    private void OpenContentAsset(ContentAssetViewModel asset)
    {
        OpenOrActivateAsset(asset);
    }

    private void RefreshContentBrowserViews()
    {
        _contentBrowserIndex = new ContentBrowserIndex(ContentBrowserItems);
        EachBank(RefreshBrowserBank);
    }

    private void RefreshBrowserBank()
    {
        var assetById = BuildContentAssetLookup();
        if (_currentContentFolderId is not null &&
            (!assetById.TryGetValue(_currentContentFolderId, out var currentFolder) || !currentFolder.IsFolder))
        {
            _currentContentFolderId = null;
        }

        ExpandFolderPath(_currentContentFolderId, assetById);
        var folderChildrenByParent = BuildContentChildrenLookup(foldersOnly: true);

        _rootContentFolder.ViewDepth = 0;
        _rootContentFolder.IsTreeExpanded = true;
        _rootContentFolder.HasFolderChildren = folderChildrenByParent[null].Any();
        ContentFolderItems.ReplaceAll(new[] { _rootContentFolder }
            .Concat(BuildFolderTree(null, 1, new HashSet<string>(), folderChildrenByParent)));
        RefreshContentResults(CurrentContentQuery());
        UpdateContentBreadcrumb();

        ContentFolderListBox.SelectedItem = _currentContentFolderId is null
            ? _rootContentFolder
            : ContentFolderItems.FirstOrDefault(item => item.Id == _currentContentFolderId);
    }

    private void ToggleBankFolder(ContentAssetViewModel folder)
    {
        var bank = Bank(Drawer.Assets);
        if (!ReferenceEquals(folder, _rootContentFolder))
            bank.Expand(folder.Id, !bank.ExpandedFolders.Contains(folder.Id));
        QueueLayoutSave();
    }

    private IEnumerable<ContentAssetViewModel> BuildFolderTree(
        string? parentId,
        int depth,
        HashSet<string> visited,
        ILookup<string?, ContentAssetViewModel> folderChildrenByParent)
    {
        foreach (var folder in folderChildrenByParent[parentId].OrderBy(item => item.Name))
        {
            if (!visited.Add(folder.Id))
                continue;

            folder.ViewDepth = depth;
            folder.HasFolderChildren = folderChildrenByParent[folder.Id].Any();
            yield return folder;

            if (!Bank(Drawer.Assets).ExpandedFolders.Contains(folder.Id))
                continue;

            foreach (var child in BuildFolderTree(folder.Id, depth + 1, visited, folderChildrenByParent))
                yield return child;
        }
    }

    private IReadOnlyDictionary<string, ContentAssetViewModel> BuildContentAssetLookup()
    {
        return GetContentBrowserIndex().AssetById;
    }

    private ILookup<string?, ContentAssetViewModel> BuildContentChildrenLookup(bool foldersOnly)
    {
        return foldersOnly
            ? GetContentBrowserIndex().FolderChildrenByParent
            : GetContentBrowserIndex().ChildrenByParent;
    }

    private void EnterContentFolder(ContentAssetViewModel? folder)
    {
        _currentContentFolderId = folder?.Id;
        Bank(Drawer.Assets).DirtyOnly = false;
        ExpandFolderPath(_currentContentFolderId);
        RefreshContentBrowserViews();
        QueueLayoutSave();
        SetStatus(folder is null ? "已进入内容根目录。" : $"已进入文件夹：{folder.Name}");
    }

    private ContentAssetViewModel? GetSelectedContentAsset()
    {
        if (_contentFolderSelectionActive || IsFocusInside(ContentFolderListBox))
        {
            return ContentFolderListBox.SelectedItem is ContentAssetViewModel focusedFolder &&
                   !ReferenceEquals(focusedFolder, _rootContentFolder)
                ? focusedFolder
                : null;
        }

        if (ContentBrowserListBox.SelectedItem is ContentAssetViewModel asset)
            return asset;

        if (ContentFolderListBox.SelectedItem is ContentAssetViewModel folder && !ReferenceEquals(folder, _rootContentFolder))
            return folder;

        return null;
    }

    private void StartRenameSelectedContentAsset()
    {
        if ((_contentBrowserContextTargetAsset ?? GetSelectedContentAsset()) is ContentAssetViewModel item)
        {
            _contentBrowserContextTargetAsset = null;
            _contentBrowserContextTargetsAsset = false;
            item.IsEditing = true;
            FocusContentRenameTextBox(item);
        }
    }

    private void CommitContentAssetRename(ContentAssetViewModel item)
    {
        string newName = item.RenameText.Trim();
        if (string.IsNullOrWhiteSpace(newName))
        {
            item.RenameError = string.Empty;
            item.IsEditing = false;
            SetStatus("名称不能为空，已保留原名称。");
            return;
        }

        if (HasSameLevelContentName(newName, item.ParentFolderId, item))
        {
            item.RenameError = "同层级已存在同名资产。";
            item.IsEditing = true;
            SetStatus(item.RenameError);
            return;
        }

        item.RenameError = string.Empty;
        if (!string.Equals(item.Name, newName, StringComparison.Ordinal))
        {
            ApplyRename(item, newName);
            CheckpointWorkspace();
            SetStatus($"已重命名资产：{newName}");
        }

        item.IsEditing = false;
        item.RenameText = item.Name;
        RefreshContentBrowserViews();
    }

    private void DeleteSelectedContentAsset()
    {
        if ((_contentBrowserContextTargetAsset ?? GetSelectedContentAsset()) is not ContentAssetViewModel item)
            return;

        DeleteContentAssetsWithPolicy([item]);
    }

    private bool CanDeleteContentAssets(IReadOnlyCollection<ContentAssetViewModel> targets)
    {
        var running = targets
            .Where(item =>
                _scriptRunManager.IsHotkeyRunActive(item) ||
                (_executionController.IsManualDebugRunning &&
                 string.Equals(_activeEditorSession?.ContentAsset.Id, item.Id, StringComparison.Ordinal)))
            .ToList();
        if (running.Count == 0)
            return true;

        string names = string.Join("、", running.Select(item => item.Name));
        SetStatus($"运行中的脚本不能删除：{names}");
        ThemedDialog.Show(
            this,
            $"请先停止以下脚本，再删除资产：\n{string.Join(Environment.NewLine, running.Select(item => "- " + item.Name))}",
            "脚本正在运行",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        return false;
    }

    private void MoveOrCopyContentAsset(ContentAssetViewModel source, string? targetFolderId)
    {
        if (source.ParentFolderId == targetFolderId || IsDescendantFolder(targetFolderId, source.Id))
            return;

        var choice = ShowContentDropActionDialog(source.Name);
        ApplyContentDropAction(source, targetFolderId, choice);
    }

    private void ApplyContentDropAction(ContentAssetViewModel source, string? targetFolderId, ContentDropAction choice)
    {
        if (choice == ContentDropAction.Cancel)
            return;

        if (choice == ContentDropAction.Move)
            RememberMove([source], targetFolderId);
        else if (choice == ContentDropAction.Copy)
        {
            var result = TryCloneContentAssets([source], targetFolderId);
            if (result is null)
                return;
            foreach (var clone in result.AllClones)
                ContentBrowserItems.Add(clone);
            RememberAdded(result.AllClones, "复制资产");
        }

        RefreshContentBrowserViews();
        CheckpointWorkspace();
    }

    private AssetCloneResult? TryCloneContentAssets(
        IEnumerable<ContentAssetViewModel> sources,
        string? targetFolderId)
    {
        try
        {
            CommitInspectorAndSnapshotAllSessions();
            return _assetCloneService.CloneTree(sources, ContentBrowserItems, targetFolderId);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
            ThemedDialog.Show(this, ex.Message, "复制失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    private void MoveContentAsset(ContentAssetViewModel source, string? targetFolderId)
    {
        source.Name = MakeUniqueContentName(source.Name, targetFolderId, source);
        source.ParentFolderId = targetFolderId;
        source.IsDirty = true;
    }

    private ContentDropAction ShowContentDropActionDialog(string assetName)
    {
        var result = ThemedDialog.ShowCustom(this, $"选择对“{assetName}”的操作：", "拖拽资产", MessageBoxImage.Question,
            new ThemedDialogButton("移动到此处", MessageBoxResult.Yes, true),
            new ThemedDialogButton("复制到此处", MessageBoxResult.No),
            new ThemedDialogButton("取消", MessageBoxResult.Cancel));
        return result switch
        {
            MessageBoxResult.Yes => ContentDropAction.Move,
            MessageBoxResult.No => ContentDropAction.Copy,
            _ => ContentDropAction.Cancel,
        };
    }

    private bool IsDescendantFolder(string? candidateFolderId, string sourceFolderId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (candidateFolderId is not null)
        {
            if (!visited.Add(candidateFolderId))
                return true;
            if (candidateFolderId == sourceFolderId)
                return true;

            candidateFolderId = ContentBrowserItems.FirstOrDefault(item => item.Id == candidateFolderId)?.ParentFolderId;
        }

        return false;
    }

    private string MakeUniqueContentName(string baseName, string? parentFolderId, ContentAssetViewModel? exclude = null)
    {
        if (!HasSameLevelContentName(baseName, parentFolderId, exclude))
            return baseName;

        int index = 1;
        string name;
        do
        {
            name = $"{baseName}{index++}";
        }
        while (HasSameLevelContentName(name, parentFolderId, exclude));

        return name;
    }

    private bool HasSameLevelContentName(string name, string? parentFolderId, ContentAssetViewModel? exclude = null) =>
        ContentBrowserItems.Any(item =>
            !ReferenceEquals(item, exclude) &&
            item.ParentFolderId == parentFolderId &&
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

    private void ExpandFolderPath(string? folderId)
    {
        ExpandFolderPath(folderId, GetContentBrowserIndex().AssetById);
    }

    private void ExpandFolderPath(string? folderId, IReadOnlyDictionary<string, ContentAssetViewModel> assetById)
    {
        if (folderId is null ||
            !assetById.TryGetValue(folderId, out var current) ||
            !current.IsFolder)
        {
            return;
        }

        folderId = current.Id;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (folderId is not null)
        {
            if (!visited.Add(folderId))
                return;
            if (!assetById.TryGetValue(folderId, out var folder) || !folder.IsFolder)
                return;

            Bank(Drawer.Assets).Expand(folder.Id, true);
            folderId = folder.ParentFolderId;
        }
    }

    private void FocusContentRenameTextBox(ContentAssetViewModel item)
    {
        SelectRenameBank();
        var bank = Bank(Drawer.Assets);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!bank.RenameTarget || !item.IsEditing) return;
            using var scope = InBank(bank);
            System.Windows.Controls.ListBox targetList = item.IsFolder && _contentFolderSelectionActive
                ? ContentFolderListBox
                : ContentBrowserListBox;
            if (targetList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container)
                return;

            var tb = FindVisualChild<TextBox>(container);
            if (tb is null)
                return;

            tb.Focus();
            tb.SelectAll();
        }), DispatcherPriority.Render);
    }

    private ContentAssetViewModel? GetContentAssetFromMouseEvent(MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
            return null;

        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: ContentAssetViewModel item })
                return item;

            current = GetSafeVisualOrLogicalParent(current);
        }

        return null;
    }
}
