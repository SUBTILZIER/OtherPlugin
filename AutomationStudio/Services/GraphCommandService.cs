using System.Text.Json;
using System.Security.Cryptography;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Services;

public sealed class GraphCommandService
{
    private const int MaxHistoryEntries = 100;
    private const long MaxHistoryBytes = 64L * 1024 * 1024;
    private readonly GraphEditorService _editorService;
    private readonly Func<GraphAssetKind> _getActiveGraphKind;
    private readonly Action _afterRestore;
    private readonly Action<string> _setStatus;
    private readonly JsonSerializerOptions _jsonOptions = new();
    private LinkedList<GraphCommandSnapshot> _undoHistory = [];
    private LinkedList<GraphCommandSnapshot> _redoHistory = [];
    private long _undoBytes;
    private long _redoBytes;
    private bool _isExecutingCommand;
    private bool _isRestoring;
    private object? _editGroup;
    private GraphListItemViewModel? _historyOwner;
    private readonly LinkedList<ParkedHistory> _parked = [];
    private readonly record struct HistoryKey(GraphAssetKind Kind, string Id, GraphEntryRole? Role);
    private sealed record ParkedHistory(HistoryKey Key, string Fingerprint,
        LinkedList<GraphCommandSnapshot> Undo, LinkedList<GraphCommandSnapshot> Redo,
        long UndoBytes, long RedoBytes);

    public GraphCommandService(
        GraphEditorService editorService,
        Func<GraphAssetKind> getActiveGraphKind,
        Action afterRestore,
        Action<string> setStatus)
    {
        _editorService = editorService;
        _getActiveGraphKind = getActiveGraphKind;
        _afterRestore = afterRestore;
        _setStatus = setStatus;
    }

    public bool IsRestoring => _isRestoring;

    public bool CanUndo => _undoHistory.Count > 0;

    public bool CanRedo => _redoHistory.Count > 0;

    public event Action? StateChanged;
    internal event Action? LayoutRestored;
    internal string? UndoName => _undoHistory.Last?.Value.Name;
    internal string? RedoName => _redoHistory.Last?.Value.Name;

    public GraphFileModel Capture() => _editorService.ExportGraphModel("command", _getActiveGraphKind(), _editorService.CurrentEntryRole);

    internal void EndEditGroup() => _editGroup = null;

    // One delta per gesture. Never retain a WPF element or a node instance in history:
    // structural undo may recreate every node before a previous move is undone.
    internal bool RecordMove(string name, IEnumerable<(NodeBaseViewModel Node, double X, double Y)> originals)
    {
        if (_isRestoring || _isExecutingCommand)
            return false;

        var changes = originals.Where(p => p.X != p.Node.X || p.Y != p.Node.Y)
            .Select(p => new Move(p.Node.Id, p.X, p.Y, p.Node.X, p.Node.Y)).ToArray();
        if (changes.Length == 0)
            return false;

        Record(new GraphCommandSnapshot(name, "", "", changes.Sum(p => 64L + p.Id.Length * sizeof(char)), Moves: changes));
        return true;
    }

    internal void RecordNodeEdit(NodeFileModel before, NodeBaseViewModel node, object? group)
    {
        if (_isRestoring || _isExecutingCommand)
            return;

        string oldValue = JsonSerializer.Serialize(before, _jsonOptions);
        string newValue = JsonSerializer.Serialize(NodeSerializer.ToFileModel(node), _jsonOptions);
        if (oldValue == newValue)
            return;

        if (group is not null && ReferenceEquals(_editGroup, group) &&
            _undoHistory.Last?.Value is { } previous && previous.NodeId == node.Id && previous.After == oldValue)
        {
            oldValue = RemoveLast(_undoHistory, ref _undoBytes).Before;
            if (oldValue == newValue)
            {
                EndEditGroup();
                StateChanged?.Invoke();
                return;
            }
        }

        Record(new GraphCommandSnapshot("编辑节点属性", oldValue, newValue, EstimateBytes(oldValue, newValue), node.Id));
        _editGroup = group;
    }

    public void Execute(string name, Action action)
    {
        if (_isRestoring)
        {
            action();
            return;
        }

        if (_isExecutingCommand)
        {
            action();
            return;
        }

        string beforeJson = CaptureJson();
        _isExecutingCommand = true;
        try
        {
            action();
        }
        finally
        {
            _isExecutingCommand = false;
        }

        Record(name, beforeJson, CaptureJson());
    }

    internal void Extract(FunctionExtraction plan, FunctionHistoryChange function)
    {
        var before = Capture();
        var selection = _editorService.Nodes.Where(n => n.IsSelected).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        _isExecutingCommand = true;
        try
        {
            function.Apply(undo: false);
            _editorService.RunBatchedEdit(() =>
            {
                _editorService.RemoveSelectedNodes();
                _editorService.AddNode(plan.Call);
                foreach (var (source, target) in plan.Replacements)
                    _editorService.CreateConnection(source, target);
            });
            string original = Serialize(before), current = CaptureJson();
            Record(new GraphCommandSnapshot("折叠为函数", original, current,
                EstimateBytes(original, current) + function.EstimatedBytes, Function: function));
        }
        catch
        {
            function.Apply(undo: true);
            Restore(before, selection);
            throw;
        }
        finally { _isExecutingCommand = false; }
    }

    public void RecordApplied(string name, GraphFileModel before, GraphFileModel after)
    {
        if (_isRestoring || _isExecutingCommand)
            return;

        Record(name, Serialize(before), Serialize(after));
    }

    internal Func<GraphDeletionEdit, bool, bool>? ReplayDeletion { get; set; }
    internal Action? SignatureRestored { get; set; }
    internal Func<GraphFileModel, GraphFileModel, string?, bool>? AllowGraphRestore { get; set; }

    internal void RecordDeletion(GraphDeletionEdit removal)
    {
        if (_isRestoring || _isExecutingCommand) return;
        Record(new GraphCommandSnapshot("删除" + removal.Graph.Caption, "", "", removal.Bytes, Removal: removal));
    }

    // A permanent purge or a manual restore must not leave another way to
    // resurrect the same item through a parked graph's undo stack.
    internal void ForgetDeletion(Guid id)
    {
        long Drop(LinkedList<GraphCommandSnapshot> list)
        {
            long bytes = 0;
            for (var p = list.First; p != null;)
            {
                var next = p.Next;
                if (p.Value.Removal?.Receipt == id)
                {
                    bytes += p.Value.EstimatedBytes;
                    list.Remove(p);
                }
                p = next;
            }
            return bytes;
        }
        _undoBytes -= Drop(_undoHistory);
        _redoBytes -= Drop(_redoHistory);
        for (var p = _parked.First; p != null; p = p.Next)
        {
            var history = p.Value;
            p.Value = history with
            {
                UndoBytes = history.UndoBytes - Drop(history.Undo),
                RedoBytes = history.RedoBytes - Drop(history.Redo)
            };
        }
        StateChanged?.Invoke();
    }

    public bool Undo()
    {
        if (!CanUndo)
        {
            _setStatus("没有可撤销的操作。");
            return false;
        }

        var command = _undoHistory.Last!.Value;
        if (!TryRestore(command, undo: true))
            return false;

        RemoveLast(_undoHistory, ref _undoBytes);
        AddBounded(_redoHistory, command, ref _redoBytes);
        StateChanged?.Invoke();
        _setStatus($"已撤销：{command.Name}");
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo)
        {
            _setStatus("没有可重做的操作。");
            return false;
        }

        var command = _redoHistory.Last!.Value;
        if (!TryRestore(command, undo: false))
            return false;

        RemoveLast(_redoHistory, ref _redoBytes);
        AddBounded(_undoHistory, command, ref _undoBytes);
        StateChanged?.Invoke();
        _setStatus($"已重做：{command.Name}");
        return true;
    }

    // Each session keeps separate, bounded histories. A graph changed by a
    // compiler repair while inactive must not inherit stale deltas.
    internal void SwitchGraph(GraphListItemViewModel? next)
    {
        EndEditGroup();
        // Undoing the last function deletion can repopulate an empty
        // library. Do not replace the stack that Undo/Redo is mutating.
        if (_isRestoring) { _historyOwner = next; return; }
        if (ReferenceEquals(next, _historyOwner) && next is not null) return;
        if (_historyOwner is { } old && (CanUndo || CanRedo))
            _parked.AddLast(new ParkedHistory(KeyFor(old), Fingerprint(old.Graph),
                _undoHistory, _redoHistory, _undoBytes, _redoBytes));

        _historyOwner = next;
        _undoHistory = [];
        _redoHistory = [];
        _undoBytes = _redoBytes = 0;
        if (next is not null && _parked.LastOrDefault(h => h.Key == KeyFor(next)) is { } saved)
        {
            _parked.Remove(saved);
            if (saved.Fingerprint == Fingerprint(next.Graph))
            {
                _undoHistory = saved.Undo;
                _redoHistory = saved.Redo;
                _undoBytes = saved.UndoBytes;
                _redoBytes = saved.RedoBytes;
            }
        }
        TrimParked();
        StateChanged?.Invoke();
    }

    private static HistoryKey KeyFor(GraphListItemViewModel item) => new(item.Kind, item.Id, item.Graph.EntryRole);
    private static string Fingerprint(GraphFileModel graph) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            graph.AssetKind, graph.EntryRole, graph.Nodes, graph.Connections, graph.Variables, graph.Frames,
        })));

    // Only advance an exact parked revision on a wire-preserving signature
    // refresh. Individual snapshots are still validated before each replay.
    internal void RebaseCallMetadata(GraphListItemViewModel item, GraphFileModel updated)
    {
        var key = KeyFor(item);
        for (var p = _parked.Last; p != null; p = p.Previous)
        {
            if (p.Value.Key != key) continue;
            if (p.Value.Fingerprint == Fingerprint(item.Graph))
                p.Value = p.Value with { Fingerprint = Fingerprint(updated) };
            return;
        }
    }

    private void TrimParked()
    {
        long bytes = _undoBytes + _redoBytes + _parked.Sum(h => h.UndoBytes + h.RedoBytes);
        while (_parked.First is { } first && (_parked.Count > 16 || bytes > MaxHistoryBytes))
        {
            bytes -= first.Value.UndoBytes + first.Value.RedoBytes;
            _parked.RemoveFirst();
        }
    }

    public void Clear()
    {
        EndEditGroup();
        _historyOwner = null;
        _parked.Clear();
        _undoHistory.Clear();
        _redoHistory.Clear();
        _undoBytes = 0;
        _redoBytes = 0;
        StateChanged?.Invoke();
    }

    private void Record(string name, string before, string after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
            return;

        Record(new GraphCommandSnapshot(name, before, after, EstimateBytes(before, after)));
    }

    private void Record(GraphCommandSnapshot snapshot)
    {
        EndEditGroup();
        if (_historyOwner is { Kind: GraphAssetKind.Function } function)
            snapshot = snapshot with { FunctionName = function.Name };
        AddBounded(_undoHistory, snapshot, ref _undoBytes);
        _redoHistory.Clear();
        _redoBytes = 0;
        TrimParked();
        StateChanged?.Invoke();
    }

    private void Restore(GraphFileModel snapshot, HashSet<string> selection)
    {
        _isRestoring = true;
        try
        {
            _editorService.LoadFromModel(snapshot, selection);
            _afterRestore();
        }
        finally
        {
            _isRestoring = false;
        }
    }

    private string CaptureJson() => Serialize(Capture());

    private string Serialize(GraphFileModel model) => JsonSerializer.Serialize(model, _jsonOptions);

    private static long EstimateBytes(string before, string after) =>
        checked(((long)before.Length + after.Length) * sizeof(char));

    private static void AddBounded(
        LinkedList<GraphCommandSnapshot> history,
        GraphCommandSnapshot snapshot,
        ref long historyBytes)
    {
        history.AddLast(snapshot);
        historyBytes += snapshot.EstimatedBytes;
        while (history.Count > MaxHistoryEntries || historyBytes > MaxHistoryBytes)
        {
            if (history.First is not { } first)
                break;
            historyBytes -= first.Value.EstimatedBytes;
            history.RemoveFirst();
        }
    }

    private bool TryRestore(GraphCommandSnapshot command, bool undo)
    {
        EndEditGroup();
        string operation = undo ? "撤销" : "重做";
        if (command.Removal is { } removal)
        {
            _isRestoring = true;
            try { return ReplayDeletion?.Invoke(removal, undo) == true; }
            catch (Exception ex)
            {
                _setStatus($"{operation}删除失败，历史记录已保留：{ex.Message}");
                Logger.Warn($"{operation}删除失败：{ex.Message}");
                return false;
            }
            finally { _isRestoring = false; }
        }
        if (command.Moves is { } moves)
            return RestorePositions(moves, undo);

        var selection = _editorService.Nodes.Where(n => n.IsSelected).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        string targetJson = undo ? command.Before : command.After;
        GraphFileModel? current = null;
        try
        {
            GraphFileModel target;
            if (command.NodeId is { } nodeId)
            {
                target = Capture();
                var data = JsonSerializer.Deserialize<NodeFileModel>(targetJson, _jsonOptions);
                int index = target.Nodes.FindIndex(n => n.Id == nodeId);
                if (index < 0 || data is null || data.Id != nodeId || target.Nodes[index].NodeTypeKey != data.NodeTypeKey)
                    throw new InvalidOperationException("节点已变更。");
                target.Nodes[index] = data;
                foreach (var jump in target.Nodes.Where(n => n.TargetNodeId == nodeId))
                {
                    jump.TargetNodeTitle = data.Title;
                    jump.TargetNodeNumber = data.NodeNumber;
                }
            }
            else
            {
                target = JsonSerializer.Deserialize<GraphFileModel>(targetJson, _jsonOptions)
                    ?? throw new InvalidOperationException("历史快照为空。");
            }
            current = Capture();
            // A graph rename is independent of its parked node history. A snapshot
            // (including a single parameter edit) must not rewind the entry caption.
            if (_historyOwner is { Kind: GraphAssetKind.Function } owner &&
                command.FunctionName is not null && command.FunctionName != owner.Name)
                FunctionEntryTitle.Apply(target, owner.Name);
            if (AllowGraphRestore?.Invoke(current, target, undo ? null : command.Function?.FunctionId) == false)
                return false;
            Restore(target, selection);
            command.Function?.Apply(undo);
            if (SignatureRestored != null && GraphReferenceGuard.SignaturesDiffer(current, target))
                SignatureRestored();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"{operation}失败：{ex.Message}");
            try
            {
                if (current is not null)
                    Restore(current, selection);
            }
            catch (Exception rollbackError)
            {
                Logger.Error($"{operation}失败后的画布回滚也失败：{rollbackError.Message}");
            }

            _setStatus($"{operation}失败，历史记录已保留。");
            return false;
        }
    }

    private bool RestorePositions(Move[] moves, bool undo)
    {
        var nodes = _editorService.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        if (moves.Any(p => !nodes.ContainsKey(p.Id)))
        {
            _setStatus("节点已变更，保留原位置和历史记录。");
            return false;
        }
        foreach (var move in moves)
        {
            var node = nodes[move.Id];
            node.X = undo ? move.X : move.NewX;
            node.Y = undo ? move.Y : move.NewY;
        }
        LayoutRestored?.Invoke();
        return true;
    }

    private static GraphCommandSnapshot RemoveLast(
        LinkedList<GraphCommandSnapshot> history,
        ref long historyBytes)
    {
        LinkedListNode<GraphCommandSnapshot> node = history.Last
            ?? throw new InvalidOperationException("Command history is empty.");
        history.RemoveLast();
        historyBytes -= node.Value.EstimatedBytes;
        return node.Value;
    }

    private readonly record struct Move(string Id, double X, double Y, double NewX, double NewY);

    private sealed record GraphCommandSnapshot(
        string Name,
        string Before,
        string After,
        long EstimatedBytes,
        string? NodeId = null,
        Move[]? Moves = null,
        FunctionHistoryChange? Function = null,
        GraphDeletionEdit? Removal = null,
        string? FunctionName = null);
}
