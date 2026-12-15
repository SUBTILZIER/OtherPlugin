using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AutomationStudioWpf.Logging;

namespace AutomationStudioWpf.Services;

internal sealed record WorkspaceDraft(int Version, DateTime SavedUtc, string BaseHash, GraphLibraryState Library);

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

    public void Write(GraphLibraryState state) => Write(Interlocked.Increment(ref _revision), state);

    public Task WriteAsync(GraphLibraryState snapshot)
    {
        var revision = Interlocked.Increment(ref _revision);
        return Task.Run(() => Write(revision, snapshot));
    }

    private void Write(long revision, GraphLibraryState state)
    {
        lock (_gate)
        {
            if (revision != Volatile.Read(ref _revision)) return;
            var draft = new WorkspaceDraft(1, DateTime.UtcNow, _baseHash, state);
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

    public void OnCommitted()
    {
        // The formal write has already completed. Losing an optional history
        // entry must not turn a successful save into a reported write failure.
        var previous = _baseHash;
        try { SetBaseline(); Discard(); }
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

    public IEnumerable<string> History() => !Directory.Exists(HistoryDirectory)
        ? [] : Directory.EnumerateFiles(HistoryDirectory, "workspace-*.json")
            .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"^workspace-\d{8}-\d{6}-\d{7}\.json$"))
            .OrderDescending(StringComparer.Ordinal);
}
