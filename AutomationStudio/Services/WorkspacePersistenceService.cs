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
    private readonly Action _refreshHotkeys;
    internal WorkspaceRecoveryStore Recovery { get; }

    public WorkspacePersistenceService(
        GraphLibraryService repository,
        Func<IEnumerable<ContentAssetViewModel>> getAssets,
        Func<string?> getSelectedAssetId,
        Action refreshHotkeys)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        Recovery = new WorkspaceRecoveryStore(repository.LibraryPath);
        _getAssets = getAssets ?? throw new ArgumentNullException(nameof(getAssets));
        _getSelectedAssetId = getSelectedAssetId ?? throw new ArgumentNullException(nameof(getSelectedAssetId));
        _refreshHotkeys = refreshHotkeys ?? throw new ArgumentNullException(nameof(refreshHotkeys));
    }

    // Map on the UI thread: all mutable graph DTOs, settings and collections
    // are detached before passing the snapshot to a background writer.
    private GraphLibraryState Snapshot() => new()
    {
        LastSelectedContentId = _getSelectedAssetId(),
        ContentAssets = _getAssets().Select(GraphLibraryMapper.ToContentAssetModel).ToList(),
    };

    internal Task WriteDraftAsync() => Recovery.WriteAsync(Snapshot());

    public bool TryPersist(bool commit, out Exception? error)
    {
        try
        {
            if (commit)
            {
                _repository.SaveContentLibrary(_getAssets(), _getSelectedAssetId());
                Recovery.OnCommitted();
            }
            else Recovery.Write(Snapshot());
            try { _refreshHotkeys(); }
            catch (Exception ex) { Logging.Logger.Warn($"刷新脚本热键失败：{ex.Message}"); }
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
