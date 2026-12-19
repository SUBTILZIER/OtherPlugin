using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Services;

internal sealed record WorkspaceDraft(int Version, DateTime SavedUtc, string BaseHash, GraphLibraryState Library,
    Dictionary<string, ScriptRunEdit>? PendingRunEdits = null, Dictionary<Guid, string>? PendingRestores = null);

internal sealed record WorkspaceRevision(string Path, string Kind, bool IsDraft)
{
    public DateTime When => File.GetLastWriteTime(Path);
    internal WorkspaceDraft Read()
    {
        byte[] data = File.ReadAllBytes(Path);
        if (IsDraft)
        {
            var draft = JsonSerializer.Deserialize<WorkspaceDraft>(data);
            if (draft?.Version != 1 || draft.Library?.ContentAssets is null)
                throw new InvalidDataException("历史草稿不完整。");
            return draft;
        }
        var state = JsonSerializer.Deserialize<GraphLibraryState>(data);
        if (state?.ContentAssets is null) throw new InvalidDataException("历史版本为空。");
        return new WorkspaceDraft(1, When.ToUniversalTime(), "history", state);
    }
}

/// <summary>A draft is never read by runners or by GraphLibraryRepository. A save,
/// discard or later draft invalidates any queued write before it can resurrect a draft.</summary>
internal sealed class WorkspaceRecoveryStore
{
    private readonly string _committed;
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _options = new();
    private long _revision;
    private string _baseHash = "";
    public string DraftPath { get; }
    public string HistoryDirectory { get; }

    public WorkspaceRecoveryStore(string libraryPath)
    {
        _committed = libraryPath;
        string directory = Path.GetDirectoryName(Path.GetFullPath(libraryPath))!;
        DraftPath = Path.Combine(directory, "graph-library.draft.json");
        HistoryDirectory = Path.Combine(directory, "History");
    }

    public bool MatchesBase(WorkspaceDraft draft) => draft.BaseHash == _baseHash;
    public bool HasDraft => File.Exists(DraftPath) || File.Exists(DraftPath + ".bak");

    public void SetBaseline()
    {
        if (!File.Exists(_committed)) { _baseHash = "new"; return; }
        using var input = File.OpenRead(_committed);
        _baseHash = Convert.ToHexString(SHA256.HashData(input));
    }

    public WorkspaceDraft? Read()
    {
        if (!HasDraft) return null;
        var draft = AtomicJsonFileStore.Read<WorkspaceDraft>(DraftPath, _options).Value;
        if (draft.Version != 1 || draft.Library?.ContentAssets is null || string.IsNullOrWhiteSpace(draft.BaseHash))
            throw new InvalidDataException("草稿格式无效，保留文件以便检查。");
        return draft;
    }

    public void Write(GraphLibraryState state, Dictionary<string, ScriptRunEdit>? pending = null,
        Dictionary<Guid, string>? restores = null) =>
        Write(Interlocked.Increment(ref _revision), state, pending, restores);

    public Task WriteAsync(GraphLibraryState snapshot, Dictionary<string, ScriptRunEdit>? pending = null,
        Dictionary<Guid, string>? restores = null)
    {
        var revision = Interlocked.Increment(ref _revision);
        return Task.Run(() => Write(revision, snapshot, pending, restores));
    }

    private void Write(long revision, GraphLibraryState state, Dictionary<string, ScriptRunEdit>? pending,
        Dictionary<Guid, string>? restores)
    {
        lock (_gate)
        {
            if (revision != Volatile.Read(ref _revision)) return;
            var draft = new WorkspaceDraft(1, DateTime.UtcNow, _baseHash, state, pending, restores);
            AtomicJsonFileStore.Write(DraftPath, draft, _options);
        }
    }

    public void Discard(bool archive = false)
    {
        Interlocked.Increment(ref _revision);
        lock (_gate)
        {
            if (archive && File.Exists(DraftPath))
            {
                string directory = Path.Combine(Path.GetDirectoryName(DraftPath)!, "Recovery");
                Directory.CreateDirectory(directory);
                File.Copy(DraftPath, Path.Combine(directory, $"draft-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json"));
            }
            File.Delete(DraftPath + ".bak");
            File.Delete(DraftPath);
        }
    }

    public void OnCommitted(bool preserveDraft = false)
    {
        // The formal write has already completed. Losing an optional history
        // entry must not turn a successful save into a reported write failure.
        var previous = _baseHash;
        try
        {
            Interlocked.Increment(ref _revision);
            lock (_gate) SetBaseline();
            if (!preserveDraft) Discard();
        }
        catch (Exception ex) { Logger.Warn($"正式保存已完成，清理草稿失败：{ex.Message}"); }
        try
        {
            string backup = _committed + ".bak";
            if (_baseHash == previous || !File.Exists(backup)) return;
            Directory.CreateDirectory(HistoryDirectory);
            string target = Path.Combine(HistoryDirectory, $"workspace-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json");
            File.Copy(backup, target);
            foreach (var old in History().Skip(12))
                File.Delete(old);
        }
        catch (Exception ex) { Logger.Warn($"创建保存历史失败：{ex.Message}"); }
    }

    private string Copies => Path.Combine(Path.GetDirectoryName(DraftPath)!, "Recovery");

    // Separate rotation: an automatic checkpoint must never evict a manually kept
    // recovery copy, or any of the twelve regular saved versions.
    private IEnumerable<string> Checkpoints() => !Directory.Exists(Copies)
        ? [] : Directory.EnumerateFiles(Copies, "safety-*.json")
            .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p),
                @"^safety-\d{8}-\d{6}-\d{7}-(compile|restore|delete)-[a-f0-9]{32}\.json$"))
            .OrderDescending(StringComparer.Ordinal);

    internal void Checkpoint(GraphLibraryState state, Dictionary<string, ScriptRunEdit>? pending, bool beforeCompile,
        bool beforeDelete = false, Dictionary<Guid, string>? restores = null)
    {
        var now = DateTime.UtcNow;
        string reason = beforeDelete ? "delete" : beforeCompile ? "compile" : "restore";
        string path = Path.Combine(Copies, $"safety-{now:yyyyMMdd-HHmmss-fffffff}-{reason}-{Guid.NewGuid():N}.json");
        AtomicJsonFileStore.Write(path, new WorkspaceDraft(1, now, _baseHash, state, pending, restores), _options);
        try
        {
            foreach (var old in Checkpoints().Skip(12)) File.Delete(old);
        }
        catch (Exception ex) { Logger.Warn($"清理旧保护副本失败：{ex.Message}"); }
    }

    internal IEnumerable<WorkspaceRevision> Revisions()
    {
        foreach (string path in History()) yield return new(path, "保存版本", false);
        foreach (string path in Checkpoints())
            yield return new(path, Path.GetFileName(path).Contains("-delete-") ? "删除主图前" :
                Path.GetFileName(path).Contains("-compile-") ? "编译前" : "恢复前", true);
        if (Directory.Exists(Copies))
            foreach (string path in Directory.EnumerateFiles(Copies, "draft-*.json")
                         .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p),
                             @"^draft-\d{8}-\d{6}-[a-f0-9]{32}\.json$")).OrderDescending(StringComparer.Ordinal))
                yield return new(path, "保留的草稿", true);
    }

    public IEnumerable<string> History() => !Directory.Exists(HistoryDirectory)
        ? [] : Directory.EnumerateFiles(HistoryDirectory, "workspace-*.json")
            .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"^workspace-\d{8}-\d{6}-\d{7}\.json$"))
            .OrderDescending(StringComparer.Ordinal);
}
