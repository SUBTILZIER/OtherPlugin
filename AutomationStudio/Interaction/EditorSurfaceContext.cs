using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using Point = System.Windows.Point;

namespace AutomationStudioWpf.Interaction;

/// <summary>
/// Runtime context for a session-owned editor surface.
/// </summary>
public sealed class EditorSurfaceContext : IDisposable
{
    private enum SurfaceEventActivation
    {
        Ignore,
        Passive,
        Promote,
    }

    private AutomationStudioWpf.MainWindow? _host;
    private EditorSurfaceHostServices? _services;
    private GraphListController? _activeAssetController;
    private bool _disposed;

    public EditorSurfaceContext(EditorSessionViewModel session, EditorSurfaceControl surface)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        Surface = surface ?? throw new ArgumentNullException(nameof(surface));
    }

    internal void ShowStatus(string message) => _services?.SetStatus(message);

    public EditorSessionViewModel Session { get; }

    public EditorSurfaceControl Surface { get; }

    public GraphCommandService CommandService { get; private set; } = null!;

    public GraphListController GraphListController { get; private set; } = null!;

    public GraphListController FunctionListController { get; private set; } = null!;

    public CanvasPanZoomController CanvasPanZoomController { get; private set; } = null!;

    public NodeDragSelectionController NodeDragSelectionController { get; private set; } = null!;

    public InspectorController InspectorController { get; private set; } = null!;

    public PinConnectionController PinConnectionController { get; private set; } = null!;

    internal NodePaletteController NodePaletteController { get; private set; } = null!;


    public GraphListController? ActiveAssetController
    {
        get => _activeAssetController;
        set => _activeAssetController = value;
    }

    public bool IsConfigured => _services is not null;

    internal List<NodeBaseViewModel> SearchNodes(string text) => _services is null
        ? [] : GraphNodeSearch.Find(Session.Nodes, _services.NodeRegistry, text, Session.EditorService.Frames);

    public bool IsDisposed => _disposed;

    internal void Configure(AutomationStudioWpf.MainWindow host, EditorSurfaceHostServices services)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        if (CommandService is null)
            RebuildControllers();
        // Controllers must exist before the surface subscribes to view events.
        // Attach used to run first, so opening an asset could dereference a null
        // CanvasPanZoomController during the initial view refresh.
        Surface.Attach(Session, this);
    }

    public void RebuildControllers()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var services = _services ?? throw new InvalidOperationException("Editor surface context is not configured.");

        CommandService = Session.CommandService ??= new GraphCommandService(
            Session.EditorService,
            () => GetActiveGraphKind() ?? Session.ActiveGraphKind ?? GraphAssetKind.EventGraph,
            SyncNodeFactorySequence,
            services.SetStatus);

        CommandService.LayoutRestored -= services.MarkLayoutDirty;
        CommandService.LayoutRestored += services.MarkLayoutDirty;
        GraphListController = new GraphListController(
            services.Owner,
            Session.EditorService,
            services.LibraryService,
            Session.NodeFactory,
            Surface.GraphListBox,
            Session.GraphListItems,
            SyncNodeFactorySequence,
            services.PersistAll,
            GraphAssetKind.EventGraph,
            "事件图",
            "事件图",
            services.SetStatus);

        FunctionListController = new GraphListController(
            services.Owner,
            Session.EditorService,
            services.LibraryService,
            Session.NodeFactory,
            Surface.FunctionListBox,
            Session.FunctionListItems,
            SyncNodeFactorySequence,
            services.PersistAll,
            GraphAssetKind.Function,
            "函数",
            "新函数_",
            services.SetStatus);

        GraphListController.GraphSwitched += () => CommandService.SwitchGraph(GraphListController.ActiveItem);
        FunctionListController.GraphSwitched += () => CommandService.SwitchGraph(FunctionListController.ActiveItem);
        CanvasPanZoomController = new CanvasPanZoomController(
            Surface.GraphViewport,
            Surface.GraphZoomTransform,
            Surface.GraphPanTransform,
            Session.EditorService,
            services.SetStatus);

        NodeDragSelectionController = new NodeDragSelectionController(
            Session.EditorService,
            CommandService,
            services.ClipboardService,
            Session.NodeFactory,
            Surface.GraphViewport,
            Surface.SelectionRectangle,
            ViewportToGraph,
            LoadNodeToInspector,
            FitGraphToView,
            services.EnsureCanvasLargeEnough,
            services.MarkLayoutDirty,
            () => PinConnectionController?.ClearSelectedConnectionPath(),
            services.SetStatus);

        InspectorController = new InspectorController(
            services.Owner,
            Session.EditorService,
            new Win32WindowAdapter(),
            services.MarkDirty,
            services.SetStatus,
            Surface.InspectorHintTextBlock,
            Surface.NodeTitleTextBox,
            Surface.NodeNumberTextBlock,
            Surface.StructuredInspectorHost,
            Surface.ParameterInspectorPanel,
            Surface.AddParameterButton,
            Surface.ParameterInspectorTitle,
            Surface.ParameterRowsPanel,
            Surface.FindImageInspectorPanel,
            Surface.FindImageSourceModeComboBox,
            Surface.FindImageSourcePathLabel,
            Surface.FindImageSourcePathPanel,
            Surface.FindImageSourcePathTextBox,
            Surface.FindImagePathTextBox,
            Surface.FindImageThresholdTextBox,
            Surface.FindImageUseRegionCheckBox,
            Surface.FindImageRegionXTextBox,
            Surface.FindImageRegionYTextBox,
            Surface.FindImageRegionWidthTextBox,
            Surface.FindImageRegionHeightTextBox,
            Surface.MouseLeftInspectorPanel,
            Surface.MousePositionXTextBox,
            Surface.MousePositionYTextBox,
            Surface.MouseClickOperationModeComboBox,
            Surface.MouseButtonComboBox,
            Surface.MouseTriggerCountTextBox,
            Surface.MouseTriggerIntervalTextBox,
            Surface.KeyboardInspectorPanel,
            Surface.KeyboardKeyComboBox,
            Surface.KeyboardOperationModeComboBox,
            Surface.KeyboardTriggerCountTextBox,
            Surface.KeyboardTriggerIntervalTextBox,
            Surface.KeyChordInspectorPanel,
            Surface.KeyChordTextBox,
            Surface.KeyChordKeyComboBox,
            Surface.KeyChordOperationModeComboBox,
            Surface.KeyChordTriggerCountTextBox,
            Surface.KeyChordTriggerIntervalTextBox,
            Surface.ScrollWheelInspectorPanel,
            Surface.ScrollWheelActionComboBox,
            Surface.ScrollWheelSpeedTextBox,
            Surface.ScrollWheelIntervalTextBox,
            Surface.ScrollWheelDurationTextBox,
            Surface.IfInspectorPanel,
            Surface.IfConditionComboBox,
            Surface.ForLoopInspectorPanel,
            Surface.ForLoopCountTextBox,
            Surface.ForLoopEndConditionComboBox,
            Surface.WhileLoopInspectorPanel,
            Surface.WhileLoopConditionComboBox,
            Surface.WhileLoopModeComboBox,
            Surface.WhileMaxIterationsLabel,
            Surface.WhileMaxIterationsTextBox,
            Surface.DelayInspectorPanel,
            Surface.DelayMsTextBox,
            Surface.MouseMoveInspectorPanel,
            Surface.MouseMovePositionXTextBox,
            Surface.MouseMovePositionYTextBox,
            Surface.StartProgramInspectorPanel,
            Surface.StartProgramPathTextBox,
            Surface.StartProgramWaitTimeoutTextBox,
            Surface.StartProgramFailureActionComboBox,
            Surface.StartProgramRetryCountTextBox,
            Surface.PrintLogInspectorPanel,
            Surface.PrintLogMessageTextBox,
            Surface.SelectWindowInspectorPanel,
            Surface.SelectWindowInputModeComboBox,
            Surface.SelectWindowManualPanel,
            Surface.SelectWindowProcessNameTextBox,
            Surface.SelectWindowAutoPanel,
            Surface.SelectWindowAutoComboBox,
            Surface.ToDoInspectorPanel,
            Surface.ToDoSearchBox,
            Surface.ToDoTargetListBox,
            Surface.ToDoTargetTitleTextBox,
            Surface.ToDoTargetNumberTextBox,
            Surface.ToDoReturnAfterTargetCheckBox,
            Surface.CommonInspectorPanel,
            Surface.CommonKeyChordAddPanel,
            Surface.CommonKeyChordKeyComboBox,
            Surface.CommonModePanel,
            Surface.CommonModeComboBox,
            Surface.CommonWindowPickerPanel,
            Surface.CommonWindowComboBox,
            Surface.CommonEnumPanel,
            Surface.CommonEnumLabel,
            Surface.CommonEnumComboBox,
            Surface.CommonBrowseFileButton,
            Surface.CommonTextLabel,
            Surface.CommonTextBox,
            Surface.CommonText2Label,
            Surface.CommonText2Box,
            Surface.CommonText3Label,
            Surface.CommonText3Box,
            Surface.CommonNumberLabel,
            Surface.CommonNumberBox,
            Surface.CommonNumber2Label,
            Surface.CommonNumber2Box,
            Surface.CommonNumber3Label,
            Surface.CommonNumber3Box,
            Surface.CommonNumber4Label,
            Surface.CommonNumber4Box,
            Surface.CommonFlagCheckBox,
            Surface.CommonHelpTextBlock);
        InspectorController.Commands = CommandService;
        InspectorController.DisplayChanged += Surface.DisplayNode;
        InspectorController.StructuredInspector.ConfigureSectionStateStore(
            services.GetInspectorSectionState,
            services.SetInspectorSectionState);
        InspectorController.StructuredInspector.ConfigureSchemaKeyResolver(node =>
            services.GetInspectorSchemaKey?.Invoke(node) ?? node.NodeKind.ToString());

        NodeDragSelectionController.DrawFrameRequested = Surface.BeginFrameDrawing;
        PinConnectionController = new PinConnectionController(
            Session.EditorService,
            CommandService,
            Session.NodeFactory,
            Surface.GraphViewport,
            Surface.PreviewConnectionPath,
            ViewportToGraph,
            position => TryGetPinAtPosition(position, out var pin) ? pin : null,
            OpenNodePaletteForConnection,
            SelectNode,
            ClearNodeSelectionForConnection,
            NodeDragSelectionController.SetCanvasFocusActive,
            services.SetStatus)
        {
            EditingAllowed = () => !_disposed && !Surface.IsExecutionFrozen && Surface.IsVisible,
            RevealInserted = CanvasPanZoomController.Reveal,
        };

        NodePaletteController = new NodePaletteController(
            Surface.NodePalette,
            Surface.NodePaletteSearchBox,
            Surface.NodePaletteContent,
            Session.NodeFactory,
            Session.EditorService,
            CommandService,
            services.NodeRegistry,
            services.GetCallableCatalog,
            GetActiveGraphKind,
            services.SnapshotActiveAsset,
            ViewportToGraph,
            () => new System.Windows.Size(Surface.GraphViewport.ActualWidth, Surface.GraphViewport.ActualHeight),
            SelectNode,
            node => PinConnectionController.TryAutoConnectNewNode(node),
            () => Surface.GraphViewport.Focus());

        _host?.ConfigurePalette(NodePaletteController, Surface);
        NodePaletteController.OnClosed = PinConnectionController.CancelPendingPaletteConnection;
    }

    internal void HandleEvent(EditorSurfaceEvent surfaceEvent, object sender, EventArgs e)
    {
        if (_disposed || _host is null)
            return;

        var activation = GetEventActivation(surfaceEvent, sender, e);
        if (activation == SurfaceEventActivation.Ignore)
            return;

        _host.HandleEditorSurfaceEvent(Session, surfaceEvent, sender, e, activation == SurfaceEventActivation.Promote);
    }

    private static SurfaceEventActivation GetEventActivation(EditorSurfaceEvent surfaceEvent, object sender, EventArgs e)
    {
        return surfaceEvent switch
        {
            // Losing focus may be a consequence of switching tabs. Commit to the old
            // session without bringing it back over the newly attached editor.
            EditorSurfaceEvent.GraphNameTextBoxLostFocus or
            EditorSurfaceEvent.PinAnchorLoaded => SurfaceEventActivation.Passive,

            EditorSurfaceEvent.GraphViewportPreviewMouseMove or
            EditorSurfaceEvent.NodeHeaderPreviewMouseMove => e is System.Windows.Input.MouseEventArgs mouseEvent && HasPressedMouseButton(mouseEvent)
                ? SurfaceEventActivation.Promote
                : SurfaceEventActivation.Ignore,

            EditorSurfaceEvent.InspectorFieldTextChanged or
            EditorSurfaceEvent.InspectorFieldSelectionChanged or
            EditorSurfaceEvent.InspectorFieldCheckedChanged or
            EditorSurfaceEvent.ToDoSearchBoxTextChanged or
            EditorSurfaceEvent.ToDoTargetListBoxSelectionChanged or
            EditorSurfaceEvent.CommonModeComboBoxSelectionChanged or
            EditorSurfaceEvent.CommonWindowComboBoxSelectionChanged or
            EditorSurfaceEvent.CommonEnumComboBoxSelectionChanged or
            EditorSurfaceEvent.SelectWindowInputModeSelectionChanged or
            EditorSurfaceEvent.SelectWindowAutoComboBoxSelectionChanged or
            EditorSurfaceEvent.FindImageSourceModeComboBoxSelectionChanged or
            EditorSurfaceEvent.NodePaletteSearchBoxTextChanged => IsFocusWithin(sender)
                ? SurfaceEventActivation.Promote
                : SurfaceEventActivation.Ignore,

            _ => SurfaceEventActivation.Promote,
        };
    }

    private static bool HasPressedMouseButton(System.Windows.Input.MouseEventArgs e) =>
        e.LeftButton == MouseButtonState.Pressed ||
        e.RightButton == MouseButtonState.Pressed ||
        e.MiddleButton == MouseButtonState.Pressed ||
        e.XButton1 == MouseButtonState.Pressed ||
        e.XButton2 == MouseButtonState.Pressed;

    private static bool IsFocusWithin(object sender) =>
        sender is UIElement element && element.IsKeyboardFocusWithin;

    public GraphAssetKind? GetActiveGraphKind() => _activeAssetController?.AssetKind;

    public void ClearControllerActiveState()
    {
        GraphListController.ClearActive();
        FunctionListController.ClearActive();
        _activeAssetController = null;
    }

    public void LoadInspector(NodeBaseViewModel? node) => InspectorController.LoadNode(node);

    public void ApplyInspectorChanges() => InspectorController.ApplyChanges();

    internal FrameColorPicker? CreateFramePicker(System.Windows.Media.Color initial, int opacity, FrameworkElement anchor) =>
        _disposed ? null : _host?.CreateFramePicker(initial, opacity, anchor);

    internal void Pick(NodeBaseViewModel node, PickPurpose purpose) => _host?.PickParameter(this, node, purpose);

    internal void AttachImageAction(FindImageNodeViewModel find)
    {
        if (_disposed || _host is null || _host.IsExecuting || !Session.Nodes.Contains(find) ||
            !find.IsSelected || !ImageActionBuilder.CanAttach(find, Session.EditorService)) return;
        CommandService.Execute("添加命中后点击", () =>
            ImageActionBuilder.Attach(Session.EditorService, Session.NodeFactory, find));
        _services?.MarkDirty();
        LoadInspector(find);
        CanvasPanZoomController.FitGraphToView();
        _services?.SetStatus("已添加分支与单次点击。仅当找图命中时执行，未运行脚本。");
    }

    internal Task<string> TestImageAsync(FindImageNodeViewModel node, CancellationToken cancellationToken,
        Action<Runtime.ImageRecognitionReport>? report = null) =>
        _host?.TestImageAsync(Session, node, cancellationToken, report) ?? Task.FromResult("编辑会话已关闭。");

    internal void ExtractFunction()
    {
        if (_disposed || _host is null || _host.IsExecuting || ActiveAssetController?.ActiveItem is not { } caller) return;
        try
        {
            ApplyInspectorChanges();
            string name;
            int index = 1;
            do { name = $"提取函数_{index++}"; } while (Session.FunctionListItems.Any(f => f.Name == name));
            var plan = FunctionExtraction.Plan(Session.EditorService, Session.NodeFactory, name);
            var history = new FunctionHistoryChange(Session.FunctionListItems, Session.GraphListItems, plan.Function, caller.Id);
            CommandService.Extract(plan, history);
            SelectNode(plan.Call);
            FunctionListController.SetSectionExpanded(true);
            _services?.MarkDirty();
            _services?.SetStatus($"已创建「{name}」并替换为调用 · 双击调用节点可打开函数。");
        }
        catch (InvalidOperationException ex) { _services?.SetStatus($"未折叠：{ex.Message}"); }
    }

    internal void MarkLayoutDirty() => _services?.MarkLayoutDirty();

    internal void NotifyLayoutChanged() => _host?.NotifyLayoutChanged(Surface);
    internal void HandleNodePaletteKeyDown(System.Windows.Input.KeyEventArgs e) => NodePaletteController.HandleKeyDown(e);

    public void SelectNode(NodeBaseViewModel? node) => NodeDragSelectionController.SelectNode(node);

    public Point ViewportToGraph(Point viewportPoint) => CanvasPanZoomController.ViewportToGraph(viewportPoint);

    public void FitGraphToView() => CanvasPanZoomController.FitGraphToView();
    public void ResetView() => CanvasPanZoomController.ResetView();

    public void OpenNodePalette(Point viewportPos)
    {
        PinConnectionController.CancelPendingPaletteConnection();
        NodePaletteController.Open(viewportPos);
    }

    public void OpenNodePaletteForConnection(Point viewportPos) => NodePaletteController.Open(viewportPos, PinConnectionController.PendingPalettePin);

    public void CloseNodePalette()
    {
        PinConnectionController.CancelPendingPaletteConnection();
        NodePaletteController.Close();
    }

    public void SyncNodeFactorySequence()
    {
        int maxSeq = Session.EditorService.Nodes
            .Select(n => n.Id)
            .Select(id => id.StartsWith("node_") && int.TryParse(id[5..], out var num) ? num : 0)
            .DefaultIfEmpty(0)
            .Max();
        Session.NodeFactory.ResetCounter(maxSeq);
    }

    private void LoadNodeToInspector(NodeBaseViewModel? node)
    {
        if (node is not null)
            _host?.HideScriptPropertiesInInspector(Surface);

        InspectorController.LoadNode(node);

        if (node is null && !Session.EditorService.Nodes.Any(item => item.IsSelected))
            _host?.TryShowScriptPropertiesInInspector(Session, Surface);
    }

    private bool TryGetPinAtPosition(Point position, out PinViewModel? pin)
    {
        var hit = Surface.GraphSurface.InputHitTest(position) as DependencyObject;
        if (TryGetPinFromSource(hit, out pin))
            return true;

        return TryGetNearestPinAtPosition(position, out pin);
    }

    private bool TryGetNearestPinAtPosition(Point position, out PinViewModel? pin)
    {
        const double hitRadius = 24.0;
        double bestDistanceSquared = hitRadius * hitRadius;
        PinViewModel? bestPin = null;

        foreach (var candidate in Session.EditorService.Nodes.SelectMany(node => node.InputPins.Concat(node.OutputPins)))
        {
            var anchor = candidate.Owner.GetPinAnchor(candidate);
            double x = candidate.Owner.X + anchor.X;
            double y = candidate.Owner.Y + anchor.Y;
            double dx = position.X - x;
            double dy = position.Y - y;
            double distanceSquared = dx * dx + dy * dy;
            if (distanceSquared > bestDistanceSquared)
                continue;

            bestDistanceSquared = distanceSquared;
            bestPin = candidate;
        }

        pin = bestPin;
        return pin is not null;
    }

    private static bool TryGetPinFromSource(DependencyObject? source, out PinViewModel? pin)
    {
        var current = source;
        while (current is not null)
        {
            if (current is FrameworkElement element && element.DataContext is PinViewModel dataPin)
            {
                pin = dataPin;
                return true;
            }
            current = VisualTreeUtility.GetParent(current);
        }
        pin = null;
        return false;
    }

    private void ClearNodeSelectionForConnection()
    {
        foreach (var node in Session.EditorService.Nodes)
            node.IsSelected = false;

        LoadNodeToInspector(null);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try { NodeDragSelectionController?.CancelDrag(); } catch { }
        try { NodeDragSelectionController?.CancelSelection(); } catch { }
        try { NodePaletteController?.Close(); } catch { }
        try { PinConnectionController?.CancelPendingPaletteConnection(); } catch { }
        if (InspectorController is not null) InspectorController.DisplayChanged -= Surface.DisplayNode;
        try { InspectorController?.Dispose(); } catch { }
        try { CommandService?.Clear(); } catch { }
        try { Session.EditorService.ClearGraph(); } catch { }

        _activeAssetController = null;
        _host = null;
        _services = null;
        Surface.Detach();
    }
}
