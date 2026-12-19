using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Services;

/// <summary>
/// Owns the single asset-library persistence entry point.
/// UI concerns such as prompts and status text stay in MainWindow.
/// </summary>
internal sealed class WorkspacePersistenceService
{
    private readonly GraphLibraryService _repository;
    private readonly Func<IEnumerable<ContentAssetViewModel>> _getAssets;
    private readonly Func<string?> _getSelectedAssetId;
    private readonly Action _afterCommit;
    private readonly Func<Dictionary<string, ScriptRunEdit>>? _pending;
    internal WorkspaceRecoveryStore Recovery { get; }
    internal Func<Dictionary<Guid, string>?>? CapturePendingRestores { get; set; }

    public WorkspacePersistenceService(
        GraphLibraryService repository,
        Func<IEnumerable<ContentAssetViewModel>> getAssets,
        Func<string?> getSelectedAssetId,
        Action refreshHotkeys,
        Func<Dictionary<string, ScriptRunEdit>>? pending = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        Recovery = new WorkspaceRecoveryStore(repository.LibraryPath);
        _getAssets = getAssets ?? throw new ArgumentNullException(nameof(getAssets));
        _getSelectedAssetId = getSelectedAssetId ?? throw new ArgumentNullException(nameof(getSelectedAssetId));
        _pending = pending;
        _afterCommit = refreshHotkeys ?? throw new ArgumentNullException(nameof(refreshHotkeys));
    }

    // Map on the UI thread: all mutable graph DTOs, settings and collections
    // are detached before passing the snapshot to a background writer.
    private GraphLibraryState Snapshot() => new()
    {
        LastSelectedContentId = _getSelectedAssetId(),
        ContentAssets = _getAssets().Select(GraphLibraryMapper.ToContentAssetModel).ToList(),
    };

    internal void Checkpoint(bool beforeCompile, bool beforeDelete = false) =>
        Recovery.Checkpoint(Snapshot(), _pending?.Invoke(), beforeCompile, beforeDelete, CapturePendingRestores?.Invoke());

    internal Task WriteDraftAsync() => Recovery.WriteAsync(Snapshot(), _pending?.Invoke(), CapturePendingRestores?.Invoke());

    internal void PersistSelection(IReadOnlyList<ContentAssetViewModel> merged, string selectedId)
    {
        // Flush all other drafts before replacing the official revision. Keep
        // that recovery point until the UI has rebased the outstanding edits.
        Recovery.Write(Snapshot(), _pending?.Invoke(), CapturePendingRestores?.Invoke());
        _repository.SaveContentLibrary(merged, selectedId);
        Recovery.OnCommitted(preserveDraft: true);
    }

    public bool TryPersist(bool commit, out Exception? error)
    {
        try
        {
            if (commit)
            {
                _repository.SaveContentLibrary(_getAssets(), _getSelectedAssetId());
                Recovery.OnCommitted();
            }
            else Recovery.Write(Snapshot(), _pending?.Invoke(), CapturePendingRestores?.Invoke());
            if (commit)
            {
                try { _afterCommit(); }
                catch (Exception ex) { Logging.Logger.Warn($"刷新正式版本和热键失败：{ex.Message}"); }
            }
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            return false;
        }
    }
}
