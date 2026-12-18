using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfListBox = System.Windows.Controls.ListBox;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace AutomationStudioWpf.Interaction;

public sealed class GraphListController
{
    private static readonly JsonSerializerOptions ImportJsonOptions = new();
    private readonly Window _owner;
    private readonly GraphEditorService _editorService;
    private readonly GraphLibraryService _libraryService;
    private readonly NodeFactory _nodeFactory;
    private readonly WpfListBox _graphListBox;
    private readonly ObservableCollection<GraphListItemViewModel> _items;
    private readonly Action _syncNodeFactorySequence;
    private readonly Action _persistAll;
    private readonly Action<string> _setStatus;
    private readonly GraphAssetKind _kind;
    private readonly string _displayName;
    private readonly string _namePrefix;

    private GraphListItemViewModel? _activeItem;
    private bool _isLoadingGraph;
    private bool _isSectionExpanded;
    private bool _hasUserToggledSection;

    public GraphListController(
        Window owner,
        GraphEditorService editorService,
        GraphLibraryService libraryService,
        NodeFactory nodeFactory,
        WpfListBox graphListBox,
        ObservableCollection<GraphListItemViewModel> items,
        Action syncNodeFactorySequence,
        Action persistAll,
        GraphAssetKind kind,
        string displayName,
        string namePrefix,
        Action<string> setStatus)
    {
        _owner = owner;
        _editorService = editorService;
        _libraryService = libraryService;
        _nodeFactory = nodeFactory;
        _graphListBox = graphListBox;
        _items = items;
        _syncNodeFactorySequence = syncNodeFactorySequence;
        _persistAll = persistAll;
        _kind = kind;
        _displayName = displayName;
        _namePrefix = namePrefix;
        _setStatus = setStatus;
    }

    public bool IsLoadingGraph => _isLoadingGraph;

    public GraphListItemViewModel? ActiveItem => _activeItem;

    public GraphAssetKind AssetKind => _kind;

    public IEnumerable<GraphListItemViewModel> Items => _items;

    public GraphListItemViewModel? SelectedItem => _graphListBox.SelectedItem as GraphListItemViewModel;

    public bool IsSectionExpanded => _isSectionExpanded;

    public bool HasUserToggledSection => _hasUserToggledSection;

    public int ItemCount => _items.Count;

    public bool HasCompileDirtyItems => _items.Any(item => item.IsCompileDirty);

    public void SetSectionExpanded(bool expanded, bool userToggled = true)
    {
        _isSectionExpanded = expanded;
        if (userToggled)
            _hasUserToggledSection = true;
    }

    public void LoadSectionExpansion(bool expanded, bool hasUserState)
    {
        _isSectionExpanded = expanded;
        _hasUserToggledSection = hasUserState;
        RefreshSectionExpansion();
    }

    public void RefreshSectionExpansion()
    {
        if (_items.Count == 0)
        {
            _isSectionExpanded = false;
            return;
        }

        if (!_hasUserToggledSection)
            _isSectionExpanded = true;
    }

    public void LoadLibrary()
    {
        _items.Clear();
        var state = _libraryService.Load();
        var source = _kind switch
        {
            GraphAssetKind.Function => GraphLibraryMapper.ToFunctionViewModels(state),
            _ => GraphLibraryMapper.ToViewModels(state),
        };
        foreach (var item in source)
            _items.Add(item);

        if (_items.Count == 0 && _kind == GraphAssetKind.EventGraph)
            Add(loadImmediately: false);

        var target = _items.FirstOrDefault(item => item.Id == state.LastSelectedId)
            ?? _items.FirstOrDefault();

        if (target is not null)
        {
            _graphListBox.SelectedItem = target;
            Load(target, persistAfterLoad: false);
        }
    }

    public GraphListItemViewModel AddAndRename(bool snapshotCurrent = true) =>
        Add(loadImmediately: true, snapshotCurrent);

    public void ReplaceItems(IEnumerable<GraphListItemViewModel> items)
    {
        _items.Clear();
        foreach (var item in items)
            _items.Add(item);

        if (_kind == GraphAssetKind.EventGraph)
            GraphLibraryMapper.NormalizeEventGraphRoles(_items);
        ClearActive();
        RefreshSectionExpansion();
    }

    private void SetActiveItem(GraphListItemViewModel? item)
    {
        if (ReferenceEquals(item, _activeItem)) return;
        if (_activeItem is not null) _activeItem.IsCurrentGraph = false;
        _activeItem = item;
        if (item is not null) item.IsCurrentGraph = true;
    }

    public void ClearActive()
    {
        SetActiveItem(null);
        _graphListBox.SelectedItem = null;
    }

    internal event Action? GraphSwitched;
    // Notify the owning session before Persist snapshots the canvas. Both the
    // keyboard and the context menu go through this path.
    internal event Action? ItemDeleted;
    internal Action<GraphListItemViewModel>? RequestDeletion { get; set; }

    public void LoadItem(GraphListItemViewModel item, bool snapshotCurrent = true, bool persistAfterLoad = true) =>
        Load(item, snapshotCurrent, persistAfterLoad);

    public bool LoadDoubleClickedItem(MouseButtonEventArgs e)
    {
        if (!TryGetItemFromMouse(e, out var item))
        {
            return false;
        }

        Load(item, snapshotCurrent: false, persistAfterLoad: false);
        e.Handled = true;
        return true;
    }

    public bool TryGetItemFromMouse(MouseButtonEventArgs e, out GraphListItemViewModel item)
    {
        item = null!;
        return e.OriginalSource is DependencyObject source &&
               TryFindGraphItemFromSource(source, out item);
    }

    public GraphListItemViewModel AddDefaultItem(string name, bool loadImmediately, bool snapshotCurrent = true)
    {
        var item = Add(loadImmediately, snapshotCurrent, name);
        item.IsEditing = false;
        return item;
    }

    public void SaveAll()
    {
        SnapshotActive();
        Persist();

        _setStatus($"已暂存{_displayName}，请使用保存全部写入正式库。");
    }

    public void SaveAs()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出当前图表",
            Filter = "图谱文件 (*.json)|*.json|所有文件(*.*)|*.*",
            FileName = string.IsNullOrWhiteSpace(_activeItem?.Name) ? "graph.json" :
                string.Join("_", _activeItem.Name.Split(Path.GetInvalidFileNameChars())) + ".json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };

        if (dialog.ShowDialog(_owner) == true)
            _editorService.SaveGraph(dialog.FileName, _activeItem?.Name);
    }

    public void ImportFromDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "外部导入",
            Filter = "图谱文件 (*.json)|*.json|所有文件(*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };

        if (dialog.ShowDialog(_owner) != true) return;

        try
        {
            ImportFile(dialog.FileName);
        }
        catch (Exception ex)
        {
            ThemedDialog.Show(_owner, ex.Message, "打开失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void ImportFile(string path)
    {
        ImportGraph(ReadGraphFile(path), path);
    }

    public static GraphFileModel ReadGraphFile(string path)
    {
        var readResult = AtomicJsonFileStore.Read<GraphFileModel>(path, ImportJsonOptions);
        if (readResult.RecoveredFromBackup && readResult.PrimaryFileRepaired)
            Logger.Warn($"外部图谱已从备份恢复，并修复主文件：{path}");
        else if (readResult.RepairError is not null)
            Logger.Error($"外部图谱已从备份读取，但原路径修复失败：{readResult.RepairError.Message}");
        return readResult.Value;
    }

    public GraphListItemViewModel ImportGraph(GraphFileModel graph, string sourcePath, bool persistAfterLoad = true)
    {
        if (graph.AssetKind != _kind)
            throw new InvalidOperationException($"不能把 {graph.AssetKind} 图导入 {_kind} 列表。");

        string name = string.IsNullOrWhiteSpace(graph.Name)
            ? Path.GetFileNameWithoutExtension(sourcePath)
            : graph.Name;

        var entryRole = GetDefaultEntryRoleForImportedGraph(graph);
        graph.EntryRole = graph.AssetKind == GraphAssetKind.EventGraph ? entryRole : null;
        var item = new GraphListItemViewModel
        {
            Name = name,
            Kind = graph.AssetKind,
            Graph = graph,
            EntryRole = entryRole,
            IsDirty = true,
            IsCompileDirty = true,
        };
        GraphStructureNormalizer.NormalizeGraphItem(item, "外部导入");

        _items.Add(item);
        try
        {
            Load(item, snapshotCurrent: persistAfterLoad, persistAfterLoad: false);
        }
        catch
        {
            _items.Remove(item);
            if (persistAfterLoad && _activeItem is not null) ReloadItemWithoutPersist(_activeItem);
            throw;
        }
        if (persistAfterLoad) Persist();
        return item;
    }

    public void HandleDoubleClick(MouseButtonEventArgs e)
    {
        if (SelectedItem is null) return;
        if (e.OriginalSource is DependencyObject source && !TryFindGraphItemFromSource(source, out _)) return;

        Load(SelectedItem, persistAfterLoad: false);
        e.Handled = true;
    }

    public void HandleKeyDown(WpfKeyEventArgs e)
    {
        if (Keyboard.FocusedElement is WpfTextBox) return;

        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            if (!e.IsRepeat) DeleteSelected();
        }
        else if (e.Key == Key.F2)
        {
            if (SelectedItem is not null)
                StartRename(SelectedItem);
            e.Handled = true;
        }
    }

    public void SelectRightClickedItem(object sender)
    {
        if (sender is ListBoxItem { DataContext: GraphListItemViewModel item })
            _graphListBox.SelectedItem = item;
    }

    public void RenameSelected()
    {
        if (SelectedItem is { } item)
            StartRename(item);
    }

    public void DeleteSelected()
    {
        if (SelectedItem is not { } item) return;
        if (RequestDeletion is { } request)
        {
            request(item);
            return;
        }

        var result = ThemedDialog.ShowCustom(
            _owner,
            $"是否删除{_displayName}：{item.Name}？",
            $"删除{_displayName}",
            MessageBoxImage.Question,
            new ThemedDialogButton("删除", MessageBoxResult.Yes),
            new ThemedDialogButton("取消", MessageBoxResult.Cancel, true));
        if (result == MessageBoxResult.Yes) DeleteConfirmed(item);
    }

    internal void DeleteConfirmed(GraphListItemViewModel item)
    {
        int oldIndex = _items.IndexOf(item);
        if (oldIndex < 0) return;

        bool deletingActive = ReferenceEquals(item, _activeItem);
        bool deletingMain = _kind == GraphAssetKind.EventGraph && item.EntryRole == GraphEntryRole.MainEvent;
        // Arrow-key selection may differ from the displayed graph. Keep the
        // latest edits if the displayed auxiliary graph is about to become main.
        if (deletingMain && !deletingActive) SnapshotActive();
        _items.RemoveAt(oldIndex);

        if (_kind == GraphAssetKind.EventGraph && _items.Count == 0)
        {
            // Build the replacement off-canvas, even if the user is editing a function.
            _items.Add(GraphStructureNormalizer.CreateMainEventGraph("主事件图"));
        }
        else if (deletingMain)
        {
            PromoteFirstEventGraphToMain();
        }

        if (_items.Count == 0)
        {
            ClearActive();
            if (deletingActive)
            {
                _editorService.ClearGraph();
                GraphSwitched?.Invoke();
            }
        }
        else if (deletingActive)
        {
            Load(_items[Math.Min(oldIndex, _items.Count - 1)], snapshotCurrent: false, persistAfterLoad: false);
        }
        else if (_activeItem is { } current)
        {
            _graphListBox.SelectedItem = current;
            if (deletingMain && ReferenceEquals(current, _items[0]))
                Load(current, snapshotCurrent: false, persistAfterLoad: false);
        }

        RefreshSectionExpansion();
        ItemDeleted?.Invoke();
        Persist();
    }

    public void HandleRenameKeyDown(WpfTextBox textBox, WpfKeyEventArgs e)
    {
        if (textBox.DataContext is not GraphListItemViewModel item) return;

        if (e.Key == Key.Enter)
        {
            CommitRename(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.Name = _nameBeforeEdit ?? item.Name;
            item.IsEditing = false;
            e.Handled = true;
        }
    }

    public void HandleRenameLostFocus(WpfTextBox textBox)
    {
        if (textBox.DataContext is GraphListItemViewModel { IsEditing: true } item)
            CommitRename(item);
    }

    public void SnapshotActive()
    {
        if (_isLoadingGraph || _activeItem is null)
            return;

        if (_activeItem.EntryRole == GraphEntryRole.AuxiliaryEvent)
            _editorService.RemoveStartNodes();

        _activeItem.Graph = _editorService.ExportGraphModel(_activeItem.Name, _kind, GetEntryRoleForItem(_activeItem));
        _activeItem.Graph.Name = _activeItem.Name;
        _activeItem.Graph.EntryRole = GetEntryRoleForItem(_activeItem);
    }

    public void MarkDirty() => MarkLogicDirty();

    public void MarkLayoutDirty()
    {
        if (!_isLoadingGraph && _activeItem is not null)
            _activeItem.IsDirty = true;
    }

    public void MarkLogicDirty()
    {
        if (!_isLoadingGraph && _activeItem is not null)
        {
            _activeItem.IsDirty = true;
            _activeItem.IsCompileDirty = true;
        }
    }

    public bool HandleClosing(System.ComponentModel.CancelEventArgs e)
    {
        SnapshotActive();

        if (!_items.Any(item => item.IsDirty))
            return true;

        var result = ThemedDialog.ShowCustom(
            _owner,
            $"存在未保存{_displayName}，是否保存？",
            "是否保存",
            MessageBoxImage.Question,
            new ThemedDialogButton("保存", MessageBoxResult.Yes, true),
            new ThemedDialogButton("不保存", MessageBoxResult.No),
            new ThemedDialogButton("取消", MessageBoxResult.Cancel));

        if (result == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return false;
        }

        if (result == MessageBoxResult.Yes)
        {
            SaveAll();
        }

        return true;
    }

    public void Persist() => _persistAll();

    private GraphListItemViewModel Add(bool loadImmediately, bool snapshotCurrent = true, string? fixedName = null)
    {
        if (snapshotCurrent)
            SnapshotActive();

        string name = string.IsNullOrWhiteSpace(fixedName) ? CreateUniqueName() : fixedName;
        var entryRole = GetNewItemEntryRole();
        var item = new GraphListItemViewModel
        {
            Name = name,
            Kind = _kind,
            Graph = CreateDefaultGraphModel(name, entryRole),
            EntryRole = entryRole ?? GraphEntryRole.MainEvent,
            IsDirty = true,
            IsCompileDirty = true,
        };

        _items.Add(item);
        _graphListBox.SelectedItem = item;
        _isSectionExpanded = true;
        _hasUserToggledSection = false;

        if (loadImmediately)
        {
            Load(item, snapshotCurrent: false, persistAfterLoad: false);
            StartRename(item);
        }
        else
        {
            Persist();
        }

        return item;
    }

    public void ReloadItemWithoutPersist(GraphListItemViewModel item, IReadOnlySet<string>? selectedIds = null)
    {
        _isLoadingGraph = true;
        try
        {
            if (_kind == GraphAssetKind.EventGraph)
                item.Graph.EntryRole = item.EntryRole;
            _editorService.LoadFromModel(item.Graph, selectedIds);
            _syncNodeFactorySequence();
            SetActiveItem(item);
            _graphListBox.SelectedItem = item;
        }
        finally
        {
            _isLoadingGraph = false;
        }
    }

    private string CreateUniqueName()
    {
        int index = _items.Count + 1;
        string name;
        do
        {
            name = $"{_namePrefix}{index++}";
        }
        while (_items.Any(item => item.Name == name));

        return name;
    }

    private GraphFileModel CreateDefaultGraphModel(string name, GraphEntryRole? entryRole)
    {
        _isLoadingGraph = true;
        try
        {
            if (_kind == GraphAssetKind.Function)
            {
                return GraphStructureNormalizer.CreateFunctionGraph(name).Graph;
            }

            if (entryRole == GraphEntryRole.AuxiliaryEvent)
            {
                _editorService.NewAuxiliaryEventGraph();
            }
            else
            {
                _editorService.NewMainEventGraph();
            }
            _syncNodeFactorySequence();
            ApplyEntryNodeTitle(_editorService.Nodes, name);
            return _editorService.ExportGraphModel(name, _kind, entryRole);
        }
        finally
        {
            _isLoadingGraph = false;
        }
    }

    private void Load(GraphListItemViewModel item, bool snapshotCurrent = true, bool persistAfterLoad = true)
    {
        if (snapshotCurrent)
            SnapshotActive();

        _isLoadingGraph = true;
        var previousActiveItem = _activeItem;
        var previousSelectedItem = _graphListBox.SelectedItem;
        try
        {
            if (_kind == GraphAssetKind.EventGraph)
                item.Graph.EntryRole = item.EntryRole;

            // GraphChanged is raised during LoadFromModel. Bind the target first so
            // auto-fit and session callbacks observe the graph actually being loaded.
            SetActiveItem(item);
            _graphListBox.SelectedItem = item;
            _editorService.LoadFromModel(item.Graph);
            _syncNodeFactorySequence();
            if (!ReferenceEquals(previousActiveItem, item))
                GraphSwitched?.Invoke();
            _setStatus($"已进入{_displayName}：{item.Name}");
            if (persistAfterLoad)
                Persist();
        }
        catch
        {
            SetActiveItem(previousActiveItem);
            _graphListBox.SelectedItem = previousSelectedItem;
            throw;
        }
        finally
        {
            _isLoadingGraph = false;
        }
    }

    private string? _nameBeforeEdit;

    private void StartRename(GraphListItemViewModel item)
    {
        if (!item.IsEditing) _nameBeforeEdit = item.Name;
        item.IsEditing = true;
        _graphListBox.ScrollIntoView(item);
        _graphListBox.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_graphListBox.IsVisible || !item.IsEditing || _graphListBox.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container)
                return;

            var tb = FindVisualChild<WpfTextBox>(container);
            if (tb is null) return;

            tb.Focus();
            tb.SelectAll();
        }), DispatcherPriority.Render);
    }

    internal void RenameItem(GraphListItemViewModel item, string name)
    {
        if (!_items.Contains(item) || item.IsEditing || string.IsNullOrWhiteSpace(name)) return;
        item.Name = name;
        CommitRename(item);
    }

    private void CommitRename(GraphListItemViewModel item)
    {
        if (string.IsNullOrWhiteSpace(item.Name))
        {
            item.Name = string.IsNullOrWhiteSpace(item.Graph.Name) ? $"未命名{_displayName}" : item.Graph.Name;
            item.IsEditing = false;
            return;
        }

        item.Name = item.Name.Trim();
        item.Graph.Name = item.Name;
        ApplyEntryNodeTitle(item.Graph, item.Name);
        if (ReferenceEquals(item, _activeItem))
            ApplyEntryNodeTitle(_editorService.Nodes, item.Name);
        item.IsEditing = false;
        item.IsDirty = true;
        if (ReferenceEquals(item, _activeItem))
            _setStatus($"当前{_displayName}已重命名：{item.Name}");

        Persist();
    }

    private static bool TryFindGraphItemFromSource(DependencyObject source, out GraphListItemViewModel item)
    {
        var current = source;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: GraphListItemViewModel graphItem })
            {
                item = graphItem;
                return true;
            }

            current = VisualTreeUtility.GetParent(current);
        }

        item = null!;
        return false;
    }

    private void ApplyEntryNodeTitle(IEnumerable<NodeBaseViewModel> nodes, string graphName)
    {
        string title = $"{graphName}开始";
        foreach (var node in nodes)
        {
            if (_kind == GraphAssetKind.Function && node is FunctionEntryNodeViewModel)
            {
                node.Title = title;
            }
        }
    }

    private void ApplyEntryNodeTitle(GraphFileModel graph, string graphName)
    {
        string? entryKey = _kind switch
        {
            GraphAssetKind.Function => "function_entry",
            _ => null,
        };
        if (entryKey is null)
            return;

        foreach (var node in graph.Nodes.Where(node => node.NodeTypeKey == entryKey))
            node.Title = $"{graphName}开始";
    }

    private GraphEntryRole? GetNewItemEntryRole()
    {
        if (_kind != GraphAssetKind.EventGraph)
            return null;

        return _items.Any(item => item.EntryRole == GraphEntryRole.MainEvent)
            ? GraphEntryRole.AuxiliaryEvent
            : GraphEntryRole.MainEvent;
    }

    private GraphEntryRole? GetEntryRoleForItem(GraphListItemViewModel item) =>
        _kind == GraphAssetKind.EventGraph ? item.EntryRole : null;

    private GraphEntryRole GetDefaultEntryRoleForImportedGraph(GraphFileModel graph)
    {
        if (graph.AssetKind != GraphAssetKind.EventGraph)
            return GraphEntryRole.MainEvent;

        return _items.Any(item => item.EntryRole == GraphEntryRole.MainEvent)
            ? GraphEntryRole.AuxiliaryEvent
            : graph.EntryRole ?? GraphEntryRole.MainEvent;
    }

    private void PromoteFirstEventGraphToMain()
    {
        if (_kind != GraphAssetKind.EventGraph || _items.Count == 0)
            return;

        foreach (var item in _items)
            item.EntryRole = GraphEntryRole.AuxiliaryEvent;

        var promoted = _items[0];
        promoted.EntryRole = GraphEntryRole.MainEvent;
        promoted.Graph.EntryRole = GraphEntryRole.MainEvent;
        if (promoted.Graph.Nodes.All(node => node.NodeTypeKey != "start"))
        {
            string id = CreateUniqueNodeId(promoted.Graph);
            promoted.Graph.Nodes.Insert(0, new NodeFileModel
            {
                Id = id,
                NodeTypeKey = "start",
                Title = "开始运行",
                NodeNumber = "N001",
                X = 80,
                Y = 210,
            });
            promoted.IsDirty = true;
            promoted.IsCompileDirty = true;
        }
    }

    private static string CreateUniqueNodeId(GraphFileModel graph)
    {
        var ids = graph.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        for (int i = 1; i < 10000; i++)
        {
            string id = $"node_{i:000}";
            if (!ids.Contains(id))
                return id;
        }

        return $"node_{Guid.NewGuid():N}";
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T target)
                return target;

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }
}
