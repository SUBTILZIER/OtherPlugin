using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AutomationStudioWpf.Collections;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    // A bank owns views, not data. Each has its own controls, selections and filters.
    // Only the assets, log stream and execution journal are shared between banks.
    private sealed class DockBank(Grid root) : ObservableObject
    {
        public Grid Root { get; } = root;
        private readonly Dictionary<string, object> _parts = [];
        public T Part<T>([CallerMemberName] string name = "") where T : class
        {
            if (!_parts.TryGetValue(name, out var part))
                _parts[name] = part = Root.FindName(name) ??
                    throw new InvalidOperationException("缺少停靠面板控件：" + name);
            return (T)part;
        }

        public LogPanelController Log = null!;
        public RangeObservableCollection<ContentAssetViewModel> Folders { get; } = [];
        public RangeObservableCollection<ContentAssetViewModel> Visible { get; } = [];
        public bool DirtyOnly;
        public bool RenameTarget { get => _rename; set => SetProperty(ref _rename, value); }
        private bool _rename;
        public bool IsAssetList { get => _list; set => SetProperty(ref _list, value); }
        public bool WideAssetList { get => _wide; set => SetProperty(ref _wide, value); }
        public bool CompactAssetTiles { get => _compact; set => SetProperty(ref _compact, value); }
        private bool _list, _wide, _compact;
        public string Filter = "";
        public string? TypeFilter;
        public HashSet<string> ExpandedFolders { get; } = new(StringComparer.Ordinal);
        public void Expand(string id, bool expand)
        {
            if (expand ? ExpandedFolders.Add(id) : ExpandedFolders.Remove(id))
                OnPropertyChanged(nameof(ExpandedFolders));
        }
        public Drawer Channel = Drawer.Log;
        public double LastOffset;
        public string? _currentContentFolderId;
        public bool _contentFolderSelectionActive;
        public bool _contentBrowserContextTargetsAsset;
        public ContentAssetViewModel? _contentBrowserContextTargetAsset;
        public long _chosenRun = LatestRun;
        public object? _pinnedRow;
        public bool _showTraceDetails;
        public bool _refreshingResults;
        public ResultRow?[] _traceRows = [];
        public string _longSummary = "";
        public string _shortSummary = "";
        public ExecutionStep[] _fixedTrace = [];
        public Dictionary<string, (string Name, string AssetId)> _fixedLocations = [];
        public long _fixedDropped;
        public bool _refreshingIssues;
        public bool _showIssueDetails;
        public bool _showTrash;
        public int _shelfGroup = -1;
        public List<TrashRow> _trashRows = [];
        public bool _contentBrowserEnhancedInteractionsInstalled;
        public ContentAssetViewModel? _contentRangeAnchor;
        public bool _updatingContentSearch;
    }

    private DockBank _left = null!, _right = null!;
    private DockBank? _scope;
    private DockBank? _expanded;
    internal T DockPart<T>(bool right, string name) where T : class => Side(right).Part<T>(name);
    private DockBank ActiveBank => _rightActive ? _right : _left;
    private Drawer Displayed(DockBank bank) =>
        AssetsMaximized ? bank == _expanded ? Drawer.Assets : Drawer.None :
        SplitVisible ? bank == _right ? Pair.Right : Pair.Left :
        bank == ActiveBank ? _drawer : Drawer.None;

    // Commands outside the dock target the active visible copy, falling back
    // to the other side only when that side alone shows the requested view.
    private DockBank Bank(Drawer type)
    {
        if (_scope is not null) return _scope;
        if (AssetsMaximized && _expanded is not null) return _expanded;
        var other = _rightActive ? _left : _right;
        if (Displayed(ActiveBank) != type && Displayed(other) == type) return other;
        return ActiveBank;
    }

    private readonly struct DockScope : IDisposable
    {
        private readonly MainWindow _window;
        private readonly DockBank? _previous;
        internal DockScope(MainWindow window, DockBank bank)
        {
            _window = window;
            _previous = window._scope;
            window._scope = bank;
        }
        public void Dispose() => _window._scope = _previous;
    }

    private DockScope InBank(DockBank bank) => new(this, bank);
    private DockBank? SourceBank(object? element)
    {
        if (element is not System.Windows.Media.Visual visual || _left is null || _right is null) return null;
        return _left.Root.IsAncestorOf(visual) || visual == _left.Root ? _left :
            _right.Root.IsAncestorOf(visual) || visual == _right.Root ? _right : null;
    }

    private void EachBank(Action action)
    {
        if (_left is null || _right is null) return;
        using (InBank(_left)) action();
        using (InBank(_right)) action();
    }

    private void CreateDockBanks()
    {
        var template = (DataTemplate)DrawerBody.Resources["DockContents"];
        _left = new DockBank((Grid)template.LoadContent());
        _right = new DockBank((Grid)template.LoadContent());
        foreach (var bank in new[] { _left, _right })
        {
            using var scope = InBank(bank);
            var settings = Preferences(bank);
            bank.Filter = settings?.Search ?? _appSettings.ContentBrowserFilter;
            bank.TypeFilter = settings == null ? _appSettings.ContentBrowserTypeFilter : settings.Type;
            bank.IsAssetList = settings?.List ?? _appSettings.AssetListView;
            bank.DirtyOnly = settings?.DirtyOnly == true;
            bank.Channel = settings?.Checks == true ? Drawer.Issues : Drawer.Log;
            bank.LastOffset = settings?.Offset ?? 0;
            DrawerBody.Children.Insert(0, bank.Root);
            bank.Root.PreviewGotKeyboardFocus += (_, _) =>
            {
                if (SplitVisible && Displayed(bank) != Drawer.None) ActivateBank(bank);
            };
            bank.ExpandedFolders.Add(_rootContentFolder.Id);
            if (settings?.Expanded is { } expanded) bank.ExpandedFolders.UnionWith(expanded);
            ContentFolderListBox.Tag = bank;
            ContentFolderListBox.ItemsSource = bank.Folders;
            ContentBrowserListBox.Tag = bank;
            ContentBrowserListBox.ItemsSource = bank.Visible;
            LogEntryDocumentRenderer.TrackDpi(this, LogRichTextBox);
            bank.Log = new LogPanelController(LogRichTextBox, FilterAllRadio, FilterInfoRadio,
                FilterWarnRadio, FilterErrorRadio, LogHistory);
        }
    }

    private DockPreferences? Preferences(DockBank bank) =>
        bank == _left ? _appSettings.LeftDock : _appSettings.RightDock;

    private void RestoreBank()
    {
        var bank = _scope!;
        if (Preferences(bank) is not { } saved) return;
        bank._currentContentFolderId = saved.FolderId;
        RefreshBrowserBank();
        DiagnosticSearch.Text = saved.TraceSearch ?? "";
        IssueSearch.Text = saved.CheckSearch ?? "";
        DiagnosticOnlyAlerts.IsChecked = saved.Alerts;
        IssueOnlyErrors.IsChecked = saved.Errors;
        var radios = new[] { FilterAllRadio, FilterInfoRadio, FilterWarnRadio, FilterErrorRadio };
        radios[Math.Clamp(saved.LogFilter, 0, 3)].IsChecked = true;
        var list = ContentBrowserListBox;
        if (saved.SelectedId != null) list.SelectedItem = ContentVisibleItems.FirstOrDefault(a => a.Id == saved.SelectedId);
        if (saved.Offset > 0 && double.IsFinite(saved.Offset))
        {
            void Restore(object sender, DependencyPropertyChangedEventArgs args)
            {
                if (!list.IsVisible) return;
                list.IsVisibleChanged -= Restore;
                list.Dispatcher.InvokeAsync(() =>
                    FindVisualChild<ScrollViewer>(list)?.ScrollToVerticalOffset(saved.Offset),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
            list.IsVisibleChanged += Restore;
        }
    }

    private void CaptureDockSettings()
    {
        if (_left is null || _right is null) return;
        DockPreferences Read(DockBank bank)
        {
            using var scope = InBank(bank);
            if (ContentBrowserListBox.IsVisible && FindVisualChild<ScrollViewer>(ContentBrowserListBox) is { } scroll)
                bank.LastOffset = scroll.VerticalOffset;
            return new(_currentContentFolderId, bank.Filter, bank.TypeFilter, bank.IsAssetList, bank.DirtyOnly,
                ContentTreeColumn.Width.IsAbsolute ? ContentTreeColumn.Width.Value : 180,
                FilterErrorRadio.IsChecked == true ? 3 : FilterWarnRadio.IsChecked == true ? 2 : FilterInfoRadio.IsChecked == true ? 1 : 0,
                DiagnosticSearch.Text, IssueSearch.Text, DiagnosticOnlyAlerts.IsChecked == true, IssueOnlyErrors.IsChecked == true,
                bank.Channel == Drawer.Issues, bank.LastOffset, (ContentBrowserListBox.SelectedItem as ContentAssetViewModel)?.Id,
                bank.ExpandedFolders.Where(id => id != _rootContentFolder.Id && GetContentBrowserIndex().AssetById.ContainsKey(id)).ToArray());
        }
        _appSettings.LeftDock = Read(_left);
        _appSettings.RightDock = Read(_right);
        _appSettings.ActiveRight = _rightActive;
        _appSettings.AssetListView = _left.IsAssetList;
        _appSettings.ContentBrowserFilter = _left.Filter;
        _appSettings.ContentBrowserTypeFilter = _left.TypeFilter;
    }

    private void SelectRenameBank()
    {
        var current = Bank(Drawer.Assets);
        _left.RenameTarget = current == _left;
        _right.RenameTarget = current == _right;
    }

    private void ActivateBank(DockBank bank)
    {
        bool next = bank == _right;
        if (next != _rightActive && IsLoaded) QueueLayoutSave();
        _rightActive = next;
        UpdateDockFocus();
    }

    private void UpdateDockFocus()
    {
        foreach (var side in new[] { _left, _right })
        {
            var indicator = side.Part<Border>("DockFocus");
            indicator.Visibility = VisibleIf(SplitVisible && side == ActiveBank);
        }
    }

    private void OutputView_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || !Enum.TryParse<Drawer>(id, out var type)) return;
        var bank = SourceBank(sender) ?? ActiveBank;
        ActivateBank(bank);
        bank.Channel = type;
        if (SplitVisible) ChooseDockPanel(type, _rightActive);
        else Solo(type);
    }

    private ref string? _currentContentFolderId => ref Bank(Drawer.Assets)._currentContentFolderId;
    private ref bool _contentFolderSelectionActive => ref Bank(Drawer.Assets)._contentFolderSelectionActive;
    private ref bool _contentBrowserContextTargetsAsset => ref Bank(Drawer.Assets)._contentBrowserContextTargetsAsset;
    private ref ContentAssetViewModel? _contentBrowserContextTargetAsset => ref Bank(Drawer.Assets)._contentBrowserContextTargetAsset;
    private bool _isCommittingContentAssetRename;
    private ref long _chosenRun => ref Bank(Drawer.Trace)._chosenRun;
    private ref object? _pinnedRow => ref Bank(Drawer.Trace)._pinnedRow;
    private ref bool _showTraceDetails => ref Bank(Drawer.Trace)._showTraceDetails;
    private ref bool _refreshingResults => ref Bank(Drawer.Trace)._refreshingResults;
    private ref ResultRow?[] _traceRows => ref Bank(Drawer.Trace)._traceRows;
    private ref string _longSummary => ref Bank(Drawer.Trace)._longSummary;
    private ref string _shortSummary => ref Bank(Drawer.Trace)._shortSummary;
    private ref ExecutionStep[] _fixedTrace => ref Bank(Drawer.Trace)._fixedTrace;
    private ref Dictionary<string, (string Name, string AssetId)> _fixedLocations => ref Bank(Drawer.Trace)._fixedLocations;
    private ref long _fixedDropped => ref Bank(Drawer.Trace)._fixedDropped;
    private ref bool _refreshingIssues => ref Bank(Drawer.Issues)._refreshingIssues;
    private ref bool _showIssueDetails => ref Bank(Drawer.Issues)._showIssueDetails;
    private ref bool _showTrash => ref Bank(Drawer.Assets)._showTrash;
    private ref int _shelfGroup => ref Bank(Drawer.Assets)._shelfGroup;
    private ref List<TrashRow> _trashRows => ref Bank(Drawer.Assets)._trashRows;
    private ref bool _contentBrowserEnhancedInteractionsInstalled => ref Bank(Drawer.Assets)._contentBrowserEnhancedInteractionsInstalled;
    private ref ContentAssetViewModel? _contentRangeAnchor => ref Bank(Drawer.Assets)._contentRangeAnchor;
    private bool _contentAssetRenameValidationInstalled;
    private ref bool _updatingContentSearch => ref Bank(Drawer.Assets)._updatingContentSearch;
}
