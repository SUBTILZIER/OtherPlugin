using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationStudioWpf.Help;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private sealed record TrashRow(Guid Id, string Title, string Info, string Details, bool Recoverable);

    private bool _trashRefreshQueued;

    // Store() runs before removing the live item. Refresh after the whole
    // transaction, coalescing batch changes and keeping each dock's own filter.
    private void QueueTrashRefresh()
    {
        if (_trashRefreshQueued || _isClosing) return;
        _trashRefreshQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _trashRefreshQueued = false;
            if (_isClosing) return;
            EachBank(() =>
            {
                if (!_showTrash || LibraryShelf.Visibility != Visibility.Visible) return;
                ReloadTrash();
                FilterShelf();
            });
        }, System.Windows.Threading.DispatcherPriority.DataBind);
    }

    private void RefreshShelfVisibility() =>
        DemoShelfButton.Visibility = _appSettings.HideDemoFolder ? Visibility.Collapsed : Visibility.Visible;

    private void ShowPersonalAssets()
    {
        PersonalAssets.Visibility = Visibility.Visible;
        LibraryShelf.Visibility = Visibility.Collapsed;
        ShelfCards.Children.Clear();
        _trashRows.Clear();
    }

    private void LeaveShelf_Click(object sender, RoutedEventArgs e)
    {
        using var scope = InBank(SourceBank(sender) ?? Bank(Drawer.Assets));
        ShowPersonalAssets();
        ContentBrowserListBox.Focus();
    }

    private void DemoShelf_Click(object sender, RoutedEventArgs e) => ShowShelf(false, sender);
    private void TrashShelf_Click(object sender, RoutedEventArgs e) => ShowShelf(true, sender);

    internal string RestoreLessons()
    {
        if (IsExecuting) return "请在停止执行后操作。";
        _appSettings.HideDemoFolder = false;
        QueueLayoutSave();
        EachBank(RefreshShelfVisibility);
        return "已显示案例库 · 原版案例始终可用";
    }

    private void ShowShelf(bool trash, object? source = null)
    {
        if (IsExecuting || _isClosing) return;
        var owner = SourceBank(source) ?? Bank(Drawer.Assets);
        SetAssetsMaximized(false);
        if (_focusMode) ToggleFocusMode();
        if (!Showing(Drawer.Assets)) OpenDrawer(Drawer.Assets);
        using var scope = InBank(source == null ? Bank(Drawer.Assets) : owner);
        _showTrash = trash;
        _shelfGroup = -1;
        PersonalAssets.Visibility = Visibility.Collapsed;
        LibraryShelf.Visibility = Visibility.Visible;
        ShelfEmptyTrash.Visibility = trash ? Visibility.Visible : Visibility.Collapsed;
        ShelfCategoryColumn.Width = new GridLength(trash ? 0 : 138);
        ShelfCategories.Children.Clear();
        if (trash)
            ReloadTrash();
        else
        {
            ShelfStage.ItemsSource ??= new[] { "全部阶段", "递进课程" }.Concat(Course.Units.Select(l => l.Stage).Distinct()).ToArray();
            ShelfDifficulty.ItemsSource ??= new[] { "全部难度", "入门", "基础", "进阶" };
            ShelfStage.SelectedIndex = ShelfDifficulty.SelectedIndex = 0;
            for (int i = -1; i < Lessons.Groups.Length; i++)
            {
                int group = i;
                var category = ShelfAction(i < 0 ? "全部案例" : Lessons.Groups[i],
                    () =>
                    {
                        _shelfGroup = group;
                        if (group < 0) ShelfStage.SelectedIndex = ShelfDifficulty.SelectedIndex = 0;
                        FilterShelf();
                    });
                category.HorizontalContentAlignment = HorizontalAlignment.Left;
                category.Margin = new Thickness(0, 1, 0, 1);
                category.Padding = new Thickness(10, 3, 5, 3);
                ShelfCategories.Children.Add(category);
            }
        }
        ShelfQuery.Clear();
        FilterShelf();
        ShelfQuery.Focus();
    }

    private void ReloadTrash()
    {
        _trashRows.Clear();
        try
        {
            foreach (var id in Trash.Ids())
            {
                try
                {
                    var batch = Trash.Read(id);
                    if (batch.Graph is { } graph)
                    {
                        bool hasOwner = ContentBrowserItems.Any(a => a.Id == graph.OwnerId && !a.IsFolder);
                        bool existsInEditor = ContentBrowserItems.SelectMany(a => a.Functions.Concat(a.EventGraphs))
                            .Any(g => g.Id == graph.Item.Id);
                        string details = !hasOwner ? "请先恢复原脚本或函数库。" :
                            existsInEditor ? "图表已在工作区，保留当前内容。" : "恢复到原资产，保留原编号与引脚。";
                        _trashRows.Add(new(id, graph.Caption, $"{batch.DeletedAt:yyyy-MM-dd HH:mm}   ·   {batch.Location}",
                            details, hasOwner && !existsInEditor));
                        continue;
                    }
                    bool exists = batch.Items.Any(item => ContentBrowserItems.Any(a => a.Id == item.Id));
                    string caption = $"{batch.DeletedAt:yyyy-MM-dd HH:mm}   ·   {batch.Location}";
                    _trashRows.Add(new(id, batch.Caption, caption,
                        string.Join("\n", batch.Items.Take(24).Select(a => a.Name)), !exists));
                }
                catch (Exception ex) { _trashRows.Add(new(id, "读取失败 · 原文件已保留", ex.Message, id.ToString(), false)); }
            }
            _trashRows.Sort((x, y) => string.CompareOrdinal(y.Info, x.Info));
        }
        catch (Exception ex) { SetStatus("读取回收站失败：" + ex.Message); }
        ShelfEmptyTrash.IsEnabled = _trashRows.Count > 0;
    }

    private Button ShelfAction(string caption, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = caption, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 6, 0),
            MinHeight = 26, FontSize = 12, Style = (Style)FindResource(primary ? "PrimaryAction" : "PlainAction")
        };
        button.Click += (_, _) =>
        {
            if (IsExecuting) return;
            using var scope = InBank(SourceBank(button) ?? Bank(Drawer.Assets));
            try { click(); }
            catch (Exception ex) { AssetFailure(ex); }
        };
        return button;
    }

    private static TextBlock ShelfText(string caption, string color, bool bold = false)
    {
        var t = new TextBlock
        {
            Text = caption, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = bold ? 14 : 12, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }

    private void AddShelfCard(string title, string info, string hint, string icon, Action? open, params Button[] actions)
    {
        var body = new StackPanel();
        var heading = new DockPanel();
        var glyph = new Path { Style = (Style)FindResource("OutlineGlyph"), Data = (Geometry)FindResource("Glyph." + icon),
            Width = 17, Height = 17, Margin = new Thickness(0, 0, 8, 0) };
        glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, _showTrash ? "NodeLogBrush" : "NodeImageBrush");
        heading.Children.Add(glyph);
        heading.Children.Add(ShelfText(title, "EditorTextBrightBrush", true));
        body.Children.Add(heading);
        var detail = ShelfText(info, "EditorMutedTextBrush");
        detail.Margin = new Thickness(0, 5, 0, 9);
        body.Children.Add(detail);
        var commands = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var button in actions) commands.Children.Add(button);
        body.Children.Add(commands);
        var tile = new Border
        {
            Child = body, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 8, 7), Padding = new Thickness(11, 9, 6, 9), ToolTip = hint
        };
        tile.SetResourceReference(Border.BackgroundProperty, "EditorPanelElevatedBrush");
        tile.SetResourceReference(Border.BorderBrushProperty, "EditorPanelBorderBrush");
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BorderBrushProperty, "EditorSelectedBorderBrush");
        tile.MouseLeave += (_, _) => tile.SetResourceReference(Border.BorderBrushProperty, "EditorPanelBorderBrush");
        if (open != null)
            tile.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount != 2 || IsExecuting || FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
                e.Handled = true;
                using var scope = InBank(SourceBank(tile) ?? Bank(Drawer.Assets));
                try { open(); }
                catch (Exception ex) { AssetFailure(ex); }
            };
        ShelfCards.Children.Add(tile);
    }

    private void SizeShelf(object sender, SizeChangedEventArgs e) => SizeShelfCards();

    private void SizeShelfCards()
    {
        double width = Math.Max(150, ShelfScroll.ViewportWidth);
        ShelfCards.ItemWidth = Math.Floor(width / Math.Max(1, (int)(width / 223)));
    }

    private void ShelfQuery_Changed(object sender, TextChangedEventArgs e)
    {
        RefreshShelfFrom(sender);
    }

    private void ShelfFilter_Changed(object sender, SelectionChangedEventArgs e) => RefreshShelfFrom(sender);

    private void RefreshShelfFrom(object sender)
    {
        if (SourceBank(sender) is not { } owner) return;
        using var scope = InBank(owner);
        if (LibraryShelf.Visibility == Visibility.Visible) FilterShelf();
    }

    private void FilterShelf()
    {
        string term = ShelfQuery.Text.Trim();
        ShelfHint.Visibility = term.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        ShelfHint.Text = _showTrash ? "按名称、位置或日期搜索" : "搜索案例、知识点或分类";
        ShelfCards.Children.Clear();
        foreach (Button category in ShelfCategories.Children)
            SetButtonActive(category, ShelfCategories.Children.IndexOf(category) == _shelfGroup + 1);
        if (_showTrash)
        {
            foreach (var row in _trashRows.Where(r => (r.Title + r.Info + r.Details).Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                var restore = ShelfAction(row.Recoverable ? "恢复" : "不可恢复", () => RestoreDeleted(row.Id), true);
                restore.IsEnabled = row.Recoverable;
                var purge = ShelfAction("永久删除", () => PurgeTrash(row));
                purge.SetResourceReference(ForegroundProperty, "LogErrorBrush");
                AddShelfCard(row.Title, row.Info, row.Details, "Recycle", null, restore, purge);
            }
            ShelfHeading.Text = $"回收站   ·   {ShelfCards.Children.Count} 批";
        }
        else
        {
            foreach (var lesson in Lessons.All.Where(l => (_shelfGroup < 0 || l.Group == _shelfGroup) &&
                (ShelfStage.SelectedIndex <= 0 || (ShelfStage.SelectedIndex == 1 ? l.Unit > 0 : l.Stage == ShelfStage.SelectedItem as string)) &&
                (ShelfDifficulty.SelectedIndex <= 0 || l.Difficulty == ShelfDifficulty.SelectedItem as string) &&
                l.Matches(term)).OrderBy(l => l.Unit > 0 ? -1 : l.Group))
            {
                void Open() => OpenLesson(lesson, false);
                string topic = lesson.Unit > 0 ? lesson.Stage : Lessons.Groups[lesson.Group];
                string hint = lesson.Unit > 0 ? $"{lesson.Title}\n{lesson.Topics}\n{lesson.Goal}" : lesson.Goal;
                AddShelfCard(lesson.Caption, $"{topic}   ·   {lesson.Difficulty}" + (lesson.HasLiveCopy ? "   ·   模拟" : ""), hint, "Lessons",
                    Open, ShelfAction("练习", Open, true), ShelfAction("讲解", () => HelpWindow().ReadLesson(lesson)),
                    ShelfAction("复制", () => OpenLesson(lesson, true)));
            }
            ShelfHeading.Text = $"演示案例   ·   {ShelfCards.Children.Count} 项   /   内置只读";
        }
        if (ShelfCards.Children.Count == 0)
            ShelfCards.Children.Add(ShelfText(!_showTrash || term.Length > 0 ? "没有匹配项。" : "回收站为空。", "EditorMutedTextBrush"));
        ShelfScroll.ScrollToTop();
        var bank = Bank(Drawer.Assets);
        Dispatcher.InvokeAsync(() =>
        {
            using var scope = InBank(bank);
            SizeShelfCards();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void EmptyTrash_Click(object sender, RoutedEventArgs e) => PurgeTrash(null);

    private void PurgeTrash(TrashRow? row)
    {
        if (IsExecuting || !_showTrash || _trashRows.Count == 0) return;
        var targets = row == null ? _trashRows.ToList() : [row];
        if (ThemedDialog.ShowCustom(this,
            $"永久删除{(row == null ? $"全部 {_trashRows.Count} 批（包括筛选外的记录）" : $"「{row.Title}」")}？此操作无法撤销。",
            "清理回收站", MessageBoxImage.Warning,
            new ThemedDialogButton("永久删除", MessageBoxResult.Yes),
            new ThemedDialogButton("取消", MessageBoxResult.Cancel, true)) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var target in targets)
            {
                if (!Trash.Purge(target.Id)) continue;
                _assetHistory.Forget(target.Id);
                ForgetGraphDeletion(target.Id);
            }
        }
        catch (Exception ex) { AssetFailure(ex); }
        QueueTrashRefresh();
    }
}
