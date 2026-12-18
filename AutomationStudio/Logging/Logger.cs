using System.Collections.ObjectModel;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Windows.Threading;
using System.Diagnostics;
using AutomationStudioWpf.Collections;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Logging;

public static class Logger
{
    internal const int MaxUiEntries = 5000;
    private static readonly Task FileWriter;
    private static LogFileStore? _files;

    private static readonly object _lock = new();
    private static readonly object _uiLock = new();
    private static readonly Queue<LogEntry> _pendingUiEntries = new();
    private static readonly AsyncLocal<LogCaptureScope?> _activeCapture = new();
    private static readonly AsyncLocal<NodeLogScope?> _nodeScope = new();

    // User output has its own channel. Do not search log strings for words
    // like "执行节点": a user's Print Log may legitimately contain them.
    internal static void Print(string message) => Write(LogLevel.Info, message, userOutput: true);

    internal sealed class NodeLogScope : IDisposable
    {
        private readonly NodeLogScope? _parent;
        private int _reported;
        internal NodeLogScope()
        {
            _parent = _nodeScope.Value;
            _nodeScope.Value = this;
        }
        internal bool Reported(bool failure) => (Volatile.Read(ref _reported) & (failure ? 2 : 3)) != 0;
        internal void Mark(LogLevel level)
        {
            for (NodeLogScope? current = this; current is not null; current = current._parent)
                Interlocked.Or(ref current._reported, level == LogLevel.Error ? 2 : 1);
        }
        public void Dispose()
        {
            if (ReferenceEquals(_nodeScope.Value,this)) _nodeScope.Value = _parent;
        }
    }
    private static readonly Channel<FileLogEntry> _fileQueue = Channel.CreateBounded<FileLogEntry>(
        new BoundedChannelOptions(8192)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    private static bool _uiFlushQueued;

    public static ObservableCollection<LogEntry> Entries { get; } = new RangeObservableCollection<LogEntry>();

    static Logger()
    {
        FileWriter = Task.Run(WriteFileLoop);
    }

    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Error(string message) => Write(LogLevel.Error, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);
    public static void WriteDirect(LogLevel level, string message) => Write(level, message, bypassCapture: true);

    public static LogCaptureScope BeginCapture()
    {
        var scope = new LogCaptureScope(_activeCapture.Value);
        _activeCapture.Value = scope;
        return scope;
    }

    private static string LevelLabel(LogLevel level) => level switch
    {
        LogLevel.Warn => "WARN",
        LogLevel.Error => "ERROR",
        _ => "INFO",
    };

    private static void Write(LogLevel level, string message, bool bypassCapture = false, bool userOutput = false)
    {
        if (_nodeScope.Value is { } scope)
        {
            if (level == LogLevel.Info && !userOutput && !bypassCapture) return;
            if (level != LogLevel.Info) scope.Mark(level);
        }
        string timestamp = DateTime.Now.ToString("HH:mm:ss");
        LogEntry entry = new(timestamp, level, message);
        QueueFileEntry(level, entry);

        // Explicit captures can still defer UI delivery without duplicating the file entry.
        if (!bypassCapture && _activeCapture.Value is { } capture)
        {
            capture.Add(entry);
            return;
        }

        QueueEntryForUi(entry);
    }

    public static string GetLogDirectory() => LogDirectory;

    private static string LogDirectory => ApplicationPaths.LogDirectory;

    // Only call on process shutdown; do not block the UI indefinitely on a slow disk.
    internal static bool FinishFileWrites(TimeSpan timeout)
    {
        _fileQueue.Writer.TryComplete();
        return FileWriter.Wait(timeout);
    }

    private static void QueueFileEntry(LogLevel level, LogEntry entry)
    {
        var fileEntry = new FileLogEntry(
            DateTime.Now,
            $"[{entry.Timestamp}] [{LevelLabel(entry.Level)}] {entry.Message}{Environment.NewLine}");
        if (_fileQueue.Writer.TryWrite(fileEntry))
            return;

        // Preserve errors if the bounded queue is under pressure.
        if (level == LogLevel.Error)
            WriteFileEntries([fileEntry]);
    }

    private static async Task WriteFileLoop()
    {
        try
        {
            await foreach (FileLogEntry first in _fileQueue.Reader.ReadAllAsync())
            {
                var batch = new List<FileLogEntry> { first };
                while (batch.Count < 256 && _fileQueue.Reader.TryRead(out FileLogEntry next))
                    batch.Add(next);
                WriteFileEntries(batch);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"日志写入线程退出：{ex.Message}");
        }
    }

    private static void WriteFileEntries(IReadOnlyList<FileLogEntry> entries)
    {
        lock (_lock)
        {
            try
            {
                _files ??= new LogFileStore(LogDirectory);
                foreach (var group in entries.GroupBy(entry => (entry.LocalTime.Date, entry.LocalTime.Hour)))
                {
                    var builder = new StringBuilder();
                    foreach (var entry in group) builder.Append(entry.Line);
                    _files.Append(group.First().LocalTime, builder.ToString());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"日志写入失败：{ex.Message}");
            }
        }
    }

    private readonly record struct FileLogEntry(DateTime LocalTime, string Line);

    public static void ClearUiEntries()
    {
        lock (_uiLock)
            _pendingUiEntries.Clear();
        Entries.Clear();
    }

    private static void QueueEntryForUi(LogEntry entry)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        lock (_uiLock)
        {
            // A busy dispatcher must not hold an unbounded second copy of the log.
            // The independent file queue has already received this entry.
            if (_pendingUiEntries.Count == MaxUiEntries) _pendingUiEntries.Dequeue();
            _pendingUiEntries.Enqueue(entry);
            if (_uiFlushQueued)
                return;

            _uiFlushQueued = true;
        }

        dispatcher.BeginInvoke(FlushPendingUiEntries, DispatcherPriority.Background);
    }

    private static void FlushPendingUiEntries()
    {
        List<LogEntry> entries;
        lock (_uiLock)
        {
            entries = [.. _pendingUiEntries];
            _pendingUiEntries.Clear();
            _uiFlushQueued = false;
        }

        if (Entries is RangeObservableCollection<LogEntry> rangeEntries)
        {
            rangeEntries.AddRange(entries);
            TrimUiEntries(rangeEntries);
            return;
        }

        foreach (var entry in entries)
            Entries.Add(entry);
        TrimUiEntries(Entries);
    }

    private static void TrimUiEntries(ICollection<LogEntry> entries)
    {
        int overflow = entries.Count - MaxUiEntries;
        if (overflow <= 0)
            return;

        if (entries is RangeObservableCollection<LogEntry> rangeEntries)
        {
            rangeEntries.RemoveFirst(overflow);
            return;
        }

        while (overflow-- > 0 && entries.Count > 0)
            entries.Remove(entries.First());
    }

    public sealed class LogCaptureScope : IDisposable
    {
        private readonly LogCaptureScope? _parent;
        private readonly object _gate = new();
        private readonly List<LogEntry> _entries = [];
        private bool _disposed;
        private bool _summarized;

        internal LogCaptureScope(LogCaptureScope? parent)
        {
            _parent = parent;
        }

        public IReadOnlyList<LogEntry> Entries
        {
            get
            {
                lock (_gate)
                {
                    return _entries.ToList();
                }
            }
        }

        internal void Add(LogEntry entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }

        public void MarkSummarized()
        {
            lock (_gate)
                _summarized = true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (ReferenceEquals(_activeCapture.Value, this))
                _activeCapture.Value = _parent;

            List<LogEntry> entriesToReplay;
            lock (_gate)
                entriesToReplay = _summarized ? [] : [.. _entries];
            foreach (LogEntry entry in entriesToReplay)
                QueueEntryForUi(entry);
        }
    }
}
