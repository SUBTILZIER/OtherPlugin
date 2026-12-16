using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void OnGraphChanged()
    {
        _editorService.UpdatePinConnectionStates();
        var session = GetOperationEditorSession();
        var controller = session is null ? null : GetSessionActiveAssetController(session);
        if (!_suppressGraphChangedDirty && controller?.IsLoadingGraph != true)
            MarkActiveAssetDirty();

        if (_inspectorController.IsUserInteractionActive && !_graphCommandService.IsRestoring &&
            controller?.IsLoadingGraph != true)
            return;

        LoadNodeToInspector(_editorService.Nodes.FirstOrDefault(n => n.IsSelected));
    }

    private void MarkActiveAssetDirty()
    {
        if (GetOperationEditorSession() is { } session)
            MarkSessionDirty(session);
    }

    private void MarkActiveAssetLayoutDirty()
    {
        if (GetOperationEditorSession() is { } session)
            MarkSessionLayoutDirty(session);
    }

    private void SnapshotActiveAsset()
    {
        if (GetOperationEditorSession() is { } session)
            SnapshotSession(session);
    }

    private EditorSessionViewModel? GetOperationEditorSession() =>
        _eventSurfaceSessionOverride ?? _activeEditorSession;

    private void MarkSessionDirty(EditorSessionViewModel session)
    {
        var controller = GetSessionActiveAssetController(session);
        if (controller?.ActiveItem is { } graph && !controller.IsLoadingGraph) InvalidateGraphFeedback(session, graph.Id);
        controller?.MarkLogicDirty();
        session.ContentAsset.IsDirty = true;
        ScheduleDraft();
        session.RefreshDirtyState();
        if (ReferenceEquals(session, _activeEditorSession))
            UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
    }

    private void MarkSessionLayoutDirty(EditorSessionViewModel session)
    {
        var controller = GetSessionActiveAssetController(session);
        controller?.MarkLayoutDirty();
        session.ContentAsset.IsDirty = true;
        ScheduleDraft();
        session.RefreshDirtyState();
        if (ReferenceEquals(session, _activeEditorSession))
            UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
    }

    private void SnapshotSession(EditorSessionViewModel session)
    {
        var controller = GetSessionActiveAssetController(session);
        controller?.SnapshotActive();
        session.RememberActive(controller);
        session.RefreshDirtyState();
    }

    private GraphListController? GetSessionActiveAssetController(EditorSessionViewModel session)
    {
        if (session.SurfaceContext is { IsConfigured: true } context)
        {
            if (context.ActiveAssetController is { } controller)
                return controller;

            if (session.ActiveGraphKind is GraphAssetKind rememberedKind)
            {
                var rememberedController = rememberedKind == GraphAssetKind.Function
                    ? context.FunctionListController
                    : context.GraphListController;
                if (rememberedController.ActiveItem is not null)
                    return rememberedController;
            }

            if (session.ContentAsset.Kind == ContentAssetKind.FunctionLibrary)
            {
                if (context.FunctionListController.ActiveItem is not null)
                    return context.FunctionListController;
                if (context.GraphListController.ActiveItem is not null)
                    return context.GraphListController;
            }
            else
            {
                if (context.GraphListController.ActiveItem is not null)
                    return context.GraphListController;
                if (context.FunctionListController.ActiveItem is not null)
                    return context.FunctionListController;
            }
        }

        if (ReferenceEquals(session, _activeEditorSession))
            return _activeAssetController;
        return null;
    }

    private void SetSessionActiveGraphController(EditorSessionViewModel? session, GraphListController? controller, bool remember = true)
    {
        if (session is not null)
        {
            if (session.SurfaceContext is { } context)
            {
                // The two list boxes have independent SelectedItem state. Keep only
                // the controller that owns the active graph selected.
                if (controller is null)
                {
                    context.GraphListController.ClearActive();
                    context.FunctionListController.ClearActive();
                }
                else if (ReferenceEquals(controller, context.GraphListController))
                {
                    context.FunctionListController.ClearActive();
                }
                else if (ReferenceEquals(controller, context.FunctionListController))
                {
                    context.GraphListController.ClearActive();
                }

                context.ActiveAssetController = controller;
            }

            if (remember)
                session.RememberActive(controller);
        }

        if (session is null || ReferenceEquals(session, _activeEditorSession) || ReferenceEquals(session, _eventSurfaceSessionOverride))
            _activeAssetController = controller;
    }

    private void CheckpointWorkspace()
    {
        TryCheckpointWorkspace(showPrompt: false);
    }

    private bool TryCheckpointWorkspace(bool showPrompt, bool commit = false)
    {
        if (_loadingWorkspace || _isClosing || _recoveryPending) return false;
        if (!commit && !HasUnsavedAssets())
        {
            ClearUnneededDraft();
            return true;
        }
        if (_workspacePersistenceService.TryPersist(commit, out var error))
        {
            ShowDraftStatus(commit ? "" : "草稿可恢复 · 待保存");
            return true;
        }

        if (error is not null)
        {
            string label = commit ? "保存资产库" : "写入恢复草稿";
            Logger.Error($"{label}失败：{error.Message}");
            SetStatus($"{label}失败，修改仍在内存中。");
            if (showPrompt)
                ThemedDialog.Show(this, error.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        return false;
    }

    private bool SaveAllAssets()
    {
        CommitAllSessionsToAssets(applyInspectorForActive: true);
        if (!PersistIncludingRunEdits())
            return false;
        _draftTimer.Stop();
        _savedStructure = WorkspaceKeys().ToArray();
        if (_restoredWorkspace)
        {
            _restoredWorkspace = false;
            RefreshScriptHotkeys();
        }

        foreach (var item in ContentBrowserItems
                     .Where(asset => asset.Kind != ContentAssetKind.Folder)
                     .SelectMany(asset => asset.EventGraphs.Concat(asset.Functions))
                     .Concat(GraphListItems)
                     .Concat(FunctionListItems))
        {
            item.IsDirty = false;
        }

        foreach (var item in ContentBrowserItems)
            item.IsDirty = false;
        foreach (var session in _editorSessions)
            SyncSessionGraphStateFromAsset(session);
        UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
        SetStatus($"已保存全部内容资产：{ContentBrowserItems.Count} 个。");
        return true;
    }

    private GraphWorkspaceReadModel? PrepareActiveScriptForRun(ContentAssetViewModel asset)
    {
        CommitInspectorAndSnapshotAllSessions();
        if (!HasCompileDirtyAssets())
        {
            GraphWorkspaceReadModel cleanReadModel = BuildGraphWorkspaceReadModel();
            return cleanReadModel.DependencyIndex.FindAsset(asset.Id) is null ? null : cleanReadModel;
        }

        SetStatus("执行前检测到未编译修改，正在自动编译...");
        return CompileAllAssets(showPrompt: false, out GraphWorkspaceReadModel? compiledReadModel)
            ? compiledReadModel
            : null;
    }

    private bool CompileActiveAsset(bool showPrompt)
    {
        var targetSession = _activeEditorSession;
        var targetAsset = _assetCompileCoordinator.ResolveActiveAsset();
        if (targetAsset is null || targetAsset.Kind == ContentAssetKind.Folder)
        {
            if (showPrompt)
                ThemedDialog.Show(this, "没有打开可编译的资产。", "无法编译", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetStatus("编译失败：没有打开可编译的资产。");
            return false;
        }

        var result = _assetCompileCoordinator.CompileAsset(targetAsset, commitSessions: true);
        foreach (var item in ContentBrowserItems.Where(item => result.ChangedAssetIds.Contains(item.Id)))
            item.IsDirty = true;
        SyncAffectedEditorSessions(result);

        if (!HandleCompileResult(result, showPrompt))
            return false;

        targetSession?.RefreshDirtyState();
        if (!TryCheckpointWorkspace(showPrompt)) return false;
        if (targetSession is null || ReferenceEquals(targetSession, _activeEditorSession))
            UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
        SetStatus($"编译完成：{targetAsset.Name} · {result.Issues.Count} 项提醒");
        return true;
    }

    private bool CompileAllAssets(bool showPrompt, out GraphWorkspaceReadModel? readModel)
    {
        var result = _assetCompileCoordinator.CompileAll(commitSessions: false);
        readModel = result.ReadModel;
        foreach (var item in ContentBrowserItems.Where(item => result.ChangedAssetIds.Contains(item.Id)))
            item.IsDirty = true;

        SyncAffectedEditorSessions(result);
        if (!HandleCompileResult(result, showPrompt))
            return false;

        if (!TryCheckpointWorkspace(showPrompt)) return false;
        UpdateGraphSectionVisibility();
        UpdateEditorSessionChrome();
        SetStatus($"编译完成：同步 {result.UpdatedCallNodes} 个调用节点，移除 {result.RemovedConnections} 条无效连线。");
        return result.Success;
    }

    private bool HandleCompileResult(GraphCompileResult result, bool showPrompt)
    {
        foreach (string repairMessage in result.RepairMessages)
            Logger.Info($"编译修复：{repairMessage}");

        ShowIssues(result.Issues, "编译");
        foreach (var issue in result.Issues)
        {
            if (issue.Severity == GraphValidationSeverity.Error)
                Logger.Error($"编译：{issue.Message}");
            else
                Logger.Warn($"编译：{issue.Message}");
        }

        if (result.Success)
            return true;

        string message = string.Join(Environment.NewLine, result.Issues
            .Where(issue => issue.Severity == GraphValidationSeverity.Error)
            .Take(6)
            .Select(issue => issue.Message));
        if (showPrompt && !string.IsNullOrWhiteSpace(message))
            ThemedDialog.Show(this, message, "编译失败", MessageBoxButton.OK, MessageBoxImage.Error);
        SetStatus($"编译失败：{result.Issues.Count(issue => issue.Severity == GraphValidationSeverity.Error)} 个错误。");
        UpdateGraphSectionVisibility();
        return false;
    }

    private static void SyncSessionGraphStateFromAsset(EditorSessionViewModel session)
    {
        SyncGraphItems(session.GraphListItems, session.ContentAsset.EventGraphs);
        SyncGraphItems(session.FunctionListItems, session.ContentAsset.Functions);
        session.RefreshDirtyState();
    }

    private void SyncAffectedEditorSessions(GraphCompileResult result)
    {
        var affectedAssetIds = new HashSet<string>(result.AffectedAssetIds, StringComparer.Ordinal);
        affectedAssetIds.UnionWith(result.ChangedAssetIds);
        foreach (EditorSessionViewModel session in _editorSessions.Where(
                     session => affectedAssetIds.Contains(session.ContentAsset.Id)))
        {
            SyncSessionGraphStateFromAsset(session);
            if (!result.ChangedAssetIds.Contains(session.ContentAsset.Id) ||
                session.SurfaceContext is not { IsConfigured: true } context ||
                GetSessionActiveAssetController(session) is not { ActiveItem: { } active } controller)
                continue;

            // The compiler can repair call signatures and remove invalid wires. Do not
            // reload an unchanged canvas or let a stale surface overwrite those repairs.
            var before = context.CommandService.Capture();
            if (SameGraphContent(before, active.Graph))
                continue;

            var selectedIds = session.Nodes.Where(n => n.IsSelected).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            RunWithSurfaceContext(session, () =>
            {
                RunWithoutAutoFitOnGraphLoad(() => controller.ReloadItemWithoutPersist(active, selectedIds));
                session.EditorService.UpdatePinConnectionStates();
                context.CommandService.RecordApplied("同步编译修复", before, context.CommandService.Capture());
                LoadNodeToInspector(session.Nodes.FirstOrDefault(n => n.IsSelected));
            });
        }
    }

    internal static bool SameGraphContent(GraphFileModel a, GraphFileModel b) =>
        a.AssetKind == b.AssetKind && a.EntryRole == b.EntryRole &&
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { a.Nodes, a.Connections, a.Variables, a.Frames }).AsSpan()
            .SequenceEqual(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { b.Nodes, b.Connections, b.Variables, b.Frames }));

    private static void SyncGraphItems(
        IEnumerable<GraphListItemViewModel> sessionItems,
        IEnumerable<GraphListItemViewModel> assetItems)
    {
        var assetById = assetItems
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var sessionItem in sessionItems)
        {
            if (!assetById.TryGetValue(sessionItem.Id, out var assetItem))
                continue;

            sessionItem.Graph = assetItem.Graph;
            sessionItem.IsDirty = assetItem.IsDirty;
            sessionItem.IsCompileDirty = assetItem.IsCompileDirty;
            sessionItem.IsPublicToLibrary = assetItem.IsPublicToLibrary;
            sessionItem.Name = assetItem.Name;
        }
    }

    private bool HasCompileDirtyAssets()
    {
        return ContentBrowserItems
            .Where(asset => asset.Kind != ContentAssetKind.Folder)
            .SelectMany(asset => asset.EventGraphs.Concat(asset.Functions))
            .Concat(GraphListItems)
            .Concat(FunctionListItems)
            .Any(item => item.IsCompileDirty);
    }

    private void UpdateCompileButtonState()
    {
        QueueAssetCompileButtonStateUpdate();
    }
}
