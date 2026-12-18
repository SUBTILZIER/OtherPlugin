using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace AutomationStudioWpf.Logging;

/// <summary>Called under Logger's writer lock. Keep the usual hourly path, split a busy hour into segments.</summary>
internal sealed class LogFileStore(string directory, long segmentBytes = 16L << 20, long budgetBytes = 128L << 20)
{
    private const int RetentionDays = 5;
    private const string Stamp = "yyyy_MM_dd_HH";
    private string? _active;
    private long _bytes;
    private long _remaining;

    internal static string FileName(DateTime localTime) =>
        "Log_" + localTime.ToString(Stamp, CultureInfo.InvariantCulture) + ".txt";

    private static bool IsManaged(FileInfo file)
    {
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        var name = Path.GetFileNameWithoutExtension(file.Name);
        if (!name.StartsWith("Log_", StringComparison.Ordinal) || file.Extension != ".txt") return false;
        var parts = name[4..].Split(".part-", StringSplitOptions.None);
        if (parts.Length != 1 && (parts.Length != 2 || !Guid.TryParseExact(parts[1], "N", out _))) return false;
        return DateTime.TryParseExact(parts[0], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    internal void Append(DateTime localTime, string text)
    {
        string path = Path.Combine(directory, FileName(localTime));
        long next = Encoding.UTF8.GetByteCount(text);
        bool newHour = path != _active;
        if (newHour || _bytes + next > segmentBytes)
        {
            Directory.CreateDirectory(directory);
            var current = new FileInfo(path);
            if (current.Exists && !IsManaged(current)) throw new IOException("日志目标不是常规文件。");
            _bytes = current.Exists ? current.Length : 0;
            if (_bytes > 0 && _bytes + next > segmentBytes)
            {
                string part = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(path)}.part-{Guid.NewGuid():N}.txt");
                File.Move(path, part);
                _bytes = 0;
            }
            _active = path;
            _remaining = 0;
        }
        if (_remaining < next)
            _remaining = Prune(path, localTime.ToUniversalTime(), _bytes + next) + next;
        File.AppendAllText(path, text);
        _remaining -= next;
        _bytes += next;
    }

    private long Prune(string active, DateTime utcNow, long reserved)
    {
        try
        {
            var files = new DirectoryInfo(directory).EnumerateFiles("Log_*.txt", SearchOption.TopDirectoryOnly)
                .Where(file => !string.Equals(file.FullName, active, StringComparison.OrdinalIgnoreCase) && IsManaged(file))
                .OrderByDescending(file => file.LastWriteTimeUtc);
            var remaining = Math.Max(0, budgetBytes - reserved);
            foreach (var file in files)
            {
                if (file.LastWriteTimeUtc >= utcNow.AddDays(-RetentionDays) && file.Length <= remaining)
                {
                    remaining -= file.Length;
                    continue;
                }
                try { file.Delete(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"无法清理 {file.Name}：{e.Message}");
                }
            }
            return remaining;
        }
        catch (Exception e)
        {
            Debug.WriteLine($"日志清理失败：{e.Message}");
            return segmentBytes;
        }
    }
}
