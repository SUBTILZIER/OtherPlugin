using System.Windows;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private IEnumerable<ContentAssetViewModel> ReferenceScope(ContentAssetViewModel owner) =>
        owner.IsPractice ? [owner] : ContentBrowserItems;

    private bool CheckGraphReferences(EditorSessionViewModel session, GraphListItemViewModel item,
        bool externalOnly = false, IReadOnlySet<string>? removingNodes = null)
    {
        var owner = session.ContentAsset;
        var issues = GraphReferences.Find(ReferenceScope(owner), owner, item, externalOnly, removingNodes);
        if (issues.Count == 0) return true;
        ShowIssues(issues, "引用检查", reveal: false);
        OpenDrawer(Drawer.Issues, peek: true);
        ResetIssueFilters();
        SetStatus($"已保留「{item.Name}」：仍有 {issues.Count} 处引用。点击问题列表定位调用节点。");
        return false;
    }

    private bool CanUnpublish(EditorSessionViewModel session, GraphListItemViewModel item)
    {
        CommitInspectorAndSnapshotAllSessions();
        return CheckGraphReferences(session, item, externalOnly: true);
    }

    private bool CanDeleteSelectedEvents(EditorSessionViewModel session)
    {
        if (!session.Nodes.OfType<CustomEventNodeViewModel>().Any(n => n.IsSelected)) return true;
        CommitInspectorAndSnapshotAllSessions();
        if (GetSessionActiveAssetController(session)?.ActiveItem is not { } item) return false;
        var removed = session.Nodes.Where(n => n.IsSelected && n.CanDelete).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        return CheckGraphReferences(session, item, removingNodes: removed);
    }

    private bool CheckIncomingGraph(ContentAssetViewModel owner, GraphListItemViewModel item,
        GraphFileModel before, GraphFileModel after, string? extractedId = null, ISet<string>? changed = null)
    {
        // The active canvas is authoritative. Its backing graph is only the last
        // snapshot, so never count it as an outside reader of its own variables.
        var session = _editorSessions.FirstOrDefault(s => s.ContentAsset == owner);
        var events = session?.GraphListItems ?? owner.EventGraphs;
        var functions = session?.FunctionListItems ?? owner.Functions;
        bool Exists(string id) => id == extractedId || functions.Any(f => f.Id == id) ||
            ReferenceScope(owner).Any(a => a != owner && a.Kind == ContentAssetKind.FunctionLibrary &&
                (_editorSessions.FirstOrDefault(s => s.ContentAsset == a)?.FunctionListItems ?? a.Functions)
                    .Any(f => f.Id == id && f.IsPublicToLibrary));
        var problem = GraphReferenceGuard.Check(before, after,
            events.Concat(functions).Where(g => g.Id != item.Id), Exists);
        if (problem is null) return AlignCalls(owner, item, after, changed, before);
        SetStatus($"已保留当前图表。{problem}");
        return false;
    }

    private bool CanPasteNodes(EditorSessionViewModel session, IReadOnlyList<NodeBaseViewModel> nodes,
        IReadOnlyList<(string SourceId, string SourcePin, string TargetId, string TargetPin)> wires)
    {
        if (GetSessionActiveAssetController(session)?.ActiveItem is not { } item) return false;
        if (!nodes.Any(n => n is VariableNodeViewModel or FunctionCallNodeViewModel or
            CustomEventNodeViewModel or CustomEventCallNodeViewModel)) return true;
        var before = session.EditorService.ExportGraphModel(item.Name, item.Kind);
        var target = new GraphFileModel
        {
            AssetKind = item.Kind, Variables = before.Variables,
            Nodes = [.. before.Nodes, .. nodes.Select(NodeSerializer.ToFileModel)],
            Connections = [.. before.Connections, .. wires.Select(w => new ConnectionFileModel
            {
                SourceNodeId = w.SourceId, SourcePinName = w.SourcePin, TargetNodeId = w.TargetId, TargetPinName = w.TargetPin
            })]
        };
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (!CheckIncomingGraph(session.ContentAsset, item, before, target, changed: changed)) return false;
        RefreshCallPins(nodes, target, changed);
        return true;
    }

    private bool CheckCallerWires(EditorSessionViewModel session, GraphListItemViewModel item,
        GraphFileModel after, IEnumerable<GraphReferenceGuard.RemovedPin> changes)
    {
        var pins = changes.ToArray();
        if (pins.Length == 0) return true;
        // Inspect the current canvas for any open caller; do not publish pending edits.
        foreach (var asset in ReferenceScope(session.ContentAsset))
        {
            if (asset != session.ContentAsset && item.Kind != GraphAssetKind.Function) continue;
            var open = _editorSessions.FirstOrDefault(s => s.ContentAsset == asset);
            var active = open is null ? null : GetSessionActiveAssetController(open)?.ActiveItem;
            foreach (var caller in (open?.GraphListItems ?? asset.EventGraphs).Concat(open?.FunctionListItems ?? asset.Functions))
            {
                var graph = caller == item ? after : caller == active
                    ? open!.EditorService.ExportGraphModel(caller.Name, caller.Kind) : caller.Graph;
                foreach (var pin in pins)
                {
                    if (GraphReferenceGuard.IsWired(graph, item.Id, pin))
                    {
                        SetStatus($"「{asset.Name} / {caller.Name}」仍连接参数「{pin.Label}」。请先断开调用处的连线。");
                        return false;
                    }
                    if (GraphReferenceGuard.HasOverride(graph, item.Id, pin))
                    {
                        SetStatus($"「{asset.Name} / {caller.Name}」为「{pin.Label}」设置了自定义值。请先将调用处的值还原为参数默认值。");
                        return false;
                    }
                }
            }
        }
        return true;
    }

    private bool CanRestoreGraph(EditorSessionViewModel session, GraphFileModel before, GraphFileModel after, string? extractedId)
    {
        if (GetSessionActiveAssetController(session)?.ActiveItem is not { } active ||
            !CheckCallerWires(session, active, after, GraphReferenceGuard.RemovedPins(before, after)) ||
            !CheckIncomingGraph(session.ContentAsset, active, before, after, extractedId)) return false;
        if (!before.Nodes.Any(n => n.NodeTypeKey == "custom_event")) return true;
        var removed = GraphReferences.EventIds(before.Nodes);
        removed.ExceptWith(GraphReferences.EventIds(after.Nodes));
        if (removed.Count == 0) return true;
        // Do not commit inspector controls during Undo. Snapshot the canvases,
        // ignoring callers removed together with their definition.
        CommitAllSessionsToAssets();
        var removing = before.Nodes.Where(n => n.NodeTypeKey == "custom_event" &&
            n.CustomEventId != null && removed.Contains(n.CustomEventId) ||
            n.NodeTypeKey == "custom_event_call" &&
            !after.Nodes.Any(next => next.Id == n.Id && next.CustomEventId == n.CustomEventId))
            .Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        return CheckGraphReferences(session, active, removingNodes: removing);
    }

    private void DeleteGraph(EditorSessionViewModel session, GraphListController controller, GraphListItemViewModel item)
    {
        if (IsExecuting || _isClosing || _loadingWorkspace || _recoveryPending ||
            !_editorSessions.Contains(session) || !controller.Items.Contains(item)) return;
        try
        {
            using var suspend = _scriptHotkeyService.SuspendTriggers();
            CommitInspectorAndSnapshotAllSessions();
            if (!CheckGraphReferences(session, item)) return;
            if (!CheckIncomingGraph(session.ContentAsset, item, item.Graph, new GraphFileModel())) return;
            bool main = item.Kind == GraphAssetKind.EventGraph && item.EntryRole == GraphEntryRole.MainEvent;
            string type = item.Kind == GraphAssetKind.Function ? "函数" : "事件图";
            var owner = session.ContentAsset;
            string recovery = owner.IsPractice
                ? main ? "临时练习不留备份，需要保留时请先另存。" : "本页可以撤销；临时练习不写入个人回收站。"
                : main ? "操作前将备份工作区，可从「文件 → 保存历史 → 删除主图前」恢复。"
                       : "可撤销，也可在「资产 → 回收站」恢复到原资产。";
            if (ThemedDialog.ShowCustom(this, $"是否删除{type}「{item.Name}」？\n{recovery}", "删除" + type,
                MessageBoxImage.Question, new ThemedDialogButton("删除", MessageBoxResult.Yes),
                new ThemedDialogButton("取消", MessageBoxResult.Cancel, true)) != MessageBoxResult.Yes) return;
            if (IsExecuting || _isClosing || !_editorSessions.Contains(session) || !controller.Items.Contains(item)) return;

            // A modal dialog pumps messages. Recheck the exact item before committing.
            CommitInspectorAndSnapshotAllSessions();
            if (!CheckGraphReferences(session, item) ||
                !CheckIncomingGraph(session.ContentAsset, item, item.Graph, new GraphFileModel())) return;
            GraphDeletionEdit? edit = null;
            if (main)
            {
                if (!owner.IsPractice) _workspacePersistenceService.Checkpoint(beforeCompile: false, beforeDelete: true);
            }
            else
            {
                var saved = RemovedGraph.Capture(owner, item, GetCollectionForKind(session, item.Kind).IndexOf(item));
                edit = new GraphDeletionEdit(saved, StoreGraphReceipt(owner, saved));
            }
            controller.DeleteConfirmed(item);
            if (edit != null) session.CommandService?.RecordDeletion(edit);
        }
        catch (Exception ex) { AssetFailure(ex); }
    }

    private Guid? StoreGraphReceipt(ContentAssetViewModel owner, RemovedGraph graph) =>
        owner.IsPractice ? null : Trash.StoreGraph(graph, GetContentAssetPath(owner));

    private bool ReplayGraphDeletion(EditorSessionViewModel session, GraphDeletionEdit edit, bool undo)
    {
        if (IsExecuting || _isClosing || _loadingWorkspace || _recoveryPending ||
            session.SurfaceContext is not { IsConfigured: true } ctx) return false;
        CommitAllSessionsToAssets();
        var owner = session.ContentAsset;
        var removed = edit.Graph;
        if (removed.OwnerId != owner.Id) return false;
        if (undo)
        {
            return RestoreGraph(owner, removed, edit.Receipt);
        }

        var item = GetCollectionForKind(session, removed.Kind).SingleOrDefault(g => g.Id == removed.Item.Id);
        if (item == null || item.Name != removed.Item.Name || item.IsPublicToLibrary != removed.Item.IsPublicToLibrary ||
            !SameGraphContent(item.Graph, removed.Item.Graph))
        {
            SetStatus("图表已改动，重做不会删除新的内容。");
            return false;
        }
        if (!CheckGraphReferences(session, item)) return false;
        var controller = removed.Kind == GraphAssetKind.Function ? ctx.FunctionListController : ctx.GraphListController;
        edit.Receipt = StoreGraphReceipt(owner, removed);
        controller.DeleteConfirmed(item);
        return true;
    }

    private bool RestoreGraph(ContentAssetViewModel owner, RemovedGraph removal, Guid? receipt)
    {
        var item = removal.Restore(owner, ReferenceScope(owner));
        if (!CheckIncomingGraph(owner, item, new GraphFileModel(), item.Graph)) return false;
        var session = _editorSessions.FirstOrDefault(s => s.ContentAsset == owner);
        var list = session == null ? (item.Kind == GraphAssetKind.Function ? owner.Functions : owner.EventGraphs) :
            GetCollectionForKind(session, item.Kind);
        list.Insert(Math.Min(removal.Index, list.Count), item);
        owner.IsDirty = true;
        if (session?.SurfaceContext is { IsConfigured: true } ctx)
        {
            var controller = item.Kind == GraphAssetKind.Function ? ctx.FunctionListController : ctx.GraphListController;
            controller.SetSectionExpanded(true);
            if (ctx.ActiveAssetController?.ActiveItem == null)
            {
                SetSessionActiveGraphController(session, controller, remember: false);
                controller.LoadItem(item, snapshotCurrent: false, persistAfterLoad: false);
                SetSessionActiveGraphController(session, controller);
            }
            session.SaveToAsset();
            if (session == GetOperationEditorSession()) UpdateGraphSectionVisibility();
        }
        if (receipt.HasValue) Trash.MarkGraphRestored(receipt.Value, removal);
        UpdateEditorSessionChrome();
        if (!owner.IsPractice)
        {
            ScheduleDraft();
            TryCheckpointWorkspace(false);
        }
        return true;
    }

    private void ForgetGraphDeletion(Guid id)
    {
        foreach (var session in _editorSessions) session.CommandService?.ForgetDeletion(id);
    }
}
