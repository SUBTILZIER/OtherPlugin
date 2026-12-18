using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;
using WpfKey = System.Windows.Input.Key;
using WpfKeyboard = System.Windows.Input.Keyboard;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfModifierKeys = System.Windows.Input.ModifierKeys;
using WpfMouseButton = System.Windows.Input.MouseButton;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseButtonEventHandler = System.Windows.Input.MouseButtonEventHandler;
using WpfUIElement = System.Windows.UIElement;
using WpfVisualTreeHelper = System.Windows.Media.VisualTreeHelper;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private const int AutoFitReadyStableFrames = 2;
    private const int AutoFitMaxRenderFrames = 90;

    private ContentBrowserIndex? _contentBrowserIndex;
    private bool _navigationFeaturesInstalled;
    private bool _autoFitGraphQueued;
    private bool _autoFitRenderingAttached;
    private EditorSessionViewModel? _autoFitSession;
    private GraphListItemViewModel? _autoFitGraph;
    private bool _suppressAutoFitOnGraphLoad;
    private bool _assetCompileButtonStateQueued;
    private ObservableCollection<GraphListItemViewModel>? _attachedGraphListItems;
    private ObservableCollection<GraphListItemViewModel>? _attachedFunctionListItems;
    private int _autoFitStableFrames;
    private int _autoFitFramesRemaining;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Loaded += MainWindow_NavigationFeaturesLoaded;
    }

    private void MainWindow_NavigationFeaturesLoaded(object sender, RoutedEventArgs e)
    {
        if (_navigationFeaturesInstalled)
            return;

        _navigationFeaturesInstalled = true;
        Loaded -= MainWindow_NavigationFeaturesLoaded;

        EachBank(InstallContentBrowserSearchBox);
        AttachActiveEditorService(_editorService);
        AttachGraphCollectionChangeHandlers();
        ContentBrowserItems.CollectionChanged += GraphCollections_AssetCompileStateChanged;
        AddHandler(WpfUIElement.PreviewMouseLeftButtonDownEvent, new WpfMouseButtonEventHandler(GraphCallableNode_PreviewMouseLeftButtonDown), true);
        ScheduleFitActiveGraphToView();
        QueueAssetCompileButtonStateUpdate();
    }

    private void NavigationFeatures_GraphChanged()
    {
        if (!_suppressAutoFitOnGraphLoad && _activeAssetController?.IsLoadingGraph == true)
            ScheduleFitActiveGraphToView();

        QueueAssetCompileButtonStateUpdate();
    }

    private void RunWithoutAutoFitOnGraphLoad(Action action)
    {
        bool previous = _suppressAutoFitOnGraphLoad;
        _suppressAutoFitOnGraphLoad = true;
        try
        {
            action();
        }
        finally
        {
            _suppressAutoFitOnGraphLoad = previous;
        }
    }

    private void GraphCollections_AssetCompileStateChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        QueueAssetCompileButtonStateUpdate();
    }

    private void AttachGraphCollectionChangeHandlers()
    {
        if (_attachedGraphListItems is not null)
            _attachedGraphListItems.CollectionChanged -= GraphCollections_AssetCompileStateChanged;
        if (_attachedFunctionListItems is not null)
            _attachedFunctionListItems.CollectionChanged -= GraphCollections_AssetCompileStateChanged;

        _attachedGraphListItems = GraphListItems;
        _attachedFunctionListItems = FunctionListItems;

        _attachedGraphListItems.CollectionChanged += GraphCollections_AssetCompileStateChanged;
        _attachedFunctionListItems.CollectionChanged += GraphCollections_AssetCompileStateChanged;
        QueueAssetCompileButtonStateUpdate();
    }

    private void QueueAssetCompileButtonStateUpdate()
    {
        if (_assetCompileButtonStateQueued)
            return;

        _assetCompileButtonStateQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _assetCompileButtonStateQueued = false;
            ApplyAssetCompileButtonState();
        }), DispatcherPriority.ContextIdle);
    }

    private void ApplyAssetCompileButtonState()
    {
        IsActiveAssetCompileDirty = ActiveContentAssetHasCompileDirtyGraphs();
    }

    private bool ActiveContentAssetHasCompileDirtyGraphs()
    {
        var session = _activeEditorSession;
        var asset = session?.ContentAsset ?? _activeContentAsset;
        if (asset is null)
            return false;

        var graphItems = session?.GraphListItems ?? GraphListItems;
        var functionItems = session?.FunctionListItems ?? FunctionListItems;
        return asset.Kind switch
        {
            ContentAssetKind.Script => graphItems.Concat(functionItems).Any(item => item.IsCompileDirty),
            ContentAssetKind.FunctionLibrary => functionItems.Any(item => item.IsCompileDirty),
            _ => false,
        };
    }

    private void ScheduleFitActiveGraphToView()
    {
        if (_editorService.Nodes.Count == 0)
            return;

        _autoFitGraphQueued = true;
        _autoFitSession = _activeEditorSession;
        _autoFitGraph = _activeAssetController?.ActiveItem;
        _autoFitStableFrames = 0;
        _autoFitFramesRemaining = AutoFitMaxRenderFrames;
        if (_autoFitRenderingAttached)
            return;

        _autoFitRenderingAttached = true;
        CompositionTarget.Rendering += AutoFitGraphWhenLayoutIsReady;
    }

    private void AutoFitGraphWhenLayoutIsReady(object? sender, EventArgs e)
    {
        if (!_autoFitGraphQueued)
        {
            DetachAutoFitRendering();
            return;
        }

        if (!ReferenceEquals(_autoFitSession, _activeEditorSession) ||
            !ReferenceEquals(_autoFitGraph, _activeAssetController?.ActiveItem))
        {
            _autoFitGraphQueued = false;
            _autoFitSession = null;
            _autoFitGraph = null;
            DetachAutoFitRendering();
            return;
        }

        _autoFitFramesRemaining--;
        if (IsGraphVisualLayoutReady())
        {
            _autoFitStableFrames++;
        }
        else
        {
            _autoFitStableFrames = 0;
        }

        if (_autoFitStableFrames < AutoFitReadyStableFrames && _autoFitFramesRemaining > 0)
            return;

        DetachAutoFitRendering();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(_autoFitSession, _activeEditorSession) ||
                !ReferenceEquals(_autoFitGraph, _activeAssetController?.ActiveItem))
                return;

            _autoFitGraphQueued = false;
            _autoFitSession = null;
            _autoFitGraph = null;
            // A delayed auto-fit must not overwrite the result of a newer user command.
            _canvasPanZoomController.FitGraph(report: false);
        }), DispatcherPriority.ApplicationIdle);
    }

    private bool IsGraphVisualLayoutReady()
    {
        if (_editorService.Nodes.Count == 0)
            return false;
        if (TryGetActiveEditorSurface() is not { } surface)
            return false;
        if (surface.GraphViewport.ActualWidth <= 1 || surface.GraphViewport.ActualHeight <= 1)
            return false;
        if (surface.ActualWidth <= 1 || surface.ActualHeight <= 1)
            return false;

        return _editorService.Nodes.All(node =>
            !double.IsNaN(node.X) &&
            !double.IsNaN(node.Y) &&
            node.Width > 1 &&
            node.Height > 1);
    }

    private void DetachAutoFitRendering()
    {
        if (!_autoFitRenderingAttached)
            return;

        CompositionTarget.Rendering -= AutoFitGraphWhenLayoutIsReady;
        _autoFitRenderingAttached = false;
    }

    private void DetachNavigationFeatureHandlers()
    {
        Loaded -= MainWindow_NavigationFeaturesLoaded;
        if (!_navigationFeaturesInstalled)
            return;

        ContentBrowserItems.CollectionChanged -= GraphCollections_AssetCompileStateChanged;
        if (_attachedGraphListItems is not null)
            _attachedGraphListItems.CollectionChanged -= GraphCollections_AssetCompileStateChanged;
        if (_attachedFunctionListItems is not null)
            _attachedFunctionListItems.CollectionChanged -= GraphCollections_AssetCompileStateChanged;
        _attachedGraphListItems = null;
        _attachedFunctionListItems = null;

        RemoveHandler(WpfUIElement.PreviewMouseLeftButtonDownEvent, new WpfMouseButtonEventHandler(GraphCallableNode_PreviewMouseLeftButtonDown));
        ContentSearchInput.TextChanged -= ContentSearchInput_TextChanged;
        ContentTypeFilter.SelectionChanged -= ContentTypeFilter_SelectionChanged;
        _navigationFeaturesInstalled = false;
    }

    private ContentBrowserIndex GetContentBrowserIndex() =>
        _contentBrowserIndex ??= new ContentBrowserIndex(ContentBrowserItems);

    private string GetContentAssetPath(ContentAssetViewModel item)
    {
        return GetContentBrowserIndex().GetContentAssetPath(item);
    }

    private void LocateContentAsset(ContentAssetViewModel asset)
    {
        OpenDrawer(Drawer.Assets);
        SetContentSearch();
        _currentContentFolderId = asset.ParentFolderId;
        ExpandFolderPath(_currentContentFolderId);
        RefreshContentBrowserViews();
        ContentFolderListBox.SelectedItem = _currentContentFolderId is null
            ? _rootContentFolder
            : ContentFolderItems.FirstOrDefault(folder => folder.Id == _currentContentFolderId);
        ContentBrowserListBox.SelectedItem = asset;
        ContentBrowserListBox.ScrollIntoView(asset);
        ContentBrowserListBox.Focus();
        _contentFolderSelectionActive = false;
        SetStatus($"已定位资产：{GetContentAssetPath(asset)}");
    }

    private void GraphCallableNode_PreviewMouseLeftButtonDown(object sender, WpfMouseButtonEventArgs e)
    {
        if (IsExecuting || e.ChangedButton != WpfMouseButton.Left || e.ClickCount < 2)
            return;
        if (e.OriginalSource is not DependencyObject source)
            return;

        if (TryOpenCallableGraphFromSource(source))
            e.Handled = true;
    }

    private bool TryOpenCallableGraphFromSource(DependencyObject source)
    {
        var node = FindAncestorDataContext<NodeBaseViewModel>(source);
        return node switch
        {
            FunctionCallNodeViewModel functionCall when !string.IsNullOrWhiteSpace(functionCall.FunctionId) =>
                OpenCallableGraph(functionCall.FunctionId, GraphAssetKind.Function),
            _ => false,
        };
    }

    private bool OpenCallableGraph(string graphId, GraphAssetKind kind)
    {
        CommitInspectorAndSnapshotAllSessions();

        var target = FindCallableGraphLocation(graphId, kind);
        if (target is null)
        {
            SetStatus("找不到函数目标，可能已删除或未公开到库。");
            return false;
        }

        EditorSessionViewModel targetSession = OpenOrActivateAsset(target.Asset, target.Graph, kind);
        // Cross-asset navigation creates/activates a session. Refresh the chrome
        // before querying the newly active surface so its tab is visible immediately.
        UpdateEditorSessionChrome();

        if (TryGetActiveEditorSurface() is not { } surface)
            return false;
        var listBox = surface.FunctionListBox;
        var controller = _functionListController;
        controller.SetSectionExpanded(true);
        SaveSectionExpansionForActiveAsset(controller);
        listBox.SelectedItem = target.Graph;
        listBox.ScrollIntoView(target.Graph);
        listBox.Focus();
        UpdateGraphSectionVisibility();
        QueueAssetCompileButtonStateUpdate();
        QueueCallableTargetSessionActivation(targetSession);

        SetStatus($"已跳转到函数：{GetContentAssetPath(target.Asset)}/{target.Graph.Name}");
        return true;
    }

    private void QueueCallableTargetSessionActivation(EditorSessionViewModel targetSession)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_editorSessions.Contains(targetSession) || targetSession.DockMode == EditorDockMode.Detached)
                return;

            // The callable jump starts during PreviewMouseLeftButtonDown. A later
            // handler in that same input route can promote the source session again.
            // Re-activate without reloading after the routed event has completed.
            ActivateEditorSessionFromMainTab(targetSession);
            UpdateEditorSessionChrome();
        }), DispatcherPriority.Input);
    }

    private CallableGraphLocation? FindCallableGraphLocation(string graphId, GraphAssetKind kind)
    {
        foreach (var asset in EnumerateCallableSearchAssets())
        {
            foreach (var graph in asset.Functions)
            {
                if (string.Equals(graph.Id, graphId, StringComparison.Ordinal))
                    return new CallableGraphLocation(asset, graph);
            }
        }

        return null;
    }

    private IEnumerable<ContentAssetViewModel> EnumerateCallableSearchAssets()
    {
        if (_activeContentAsset is not null)
        {
            yield return _activeContentAsset;
            if (_activeContentAsset.IsPractice) yield break;
        }

        foreach (var asset in ContentBrowserItems)
        {
            if (_activeContentAsset is not null && string.Equals(asset.Id, _activeContentAsset.Id, StringComparison.Ordinal))
                continue;
            if (asset.Kind is ContentAssetKind.Script or ContentAssetKind.FunctionLibrary)
                yield return asset;
        }
    }

    private static T? FindAncestorDataContext<T>(DependencyObject source)
        where T : class
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: T value })
                return value;

            current = GetSafeVisualOrLogicalParent(current);
        }

        return null;
    }

    private sealed record CallableGraphLocation(ContentAssetViewModel Asset, GraphListItemViewModel Graph);
}
