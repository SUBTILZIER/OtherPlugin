using System.Collections.Specialized;
using AutomationStudioWpf.Logging;
using System.Windows.Documents;
using System.Windows;
using System.Windows.Input;
using WpfRichTextBox = System.Windows.Controls.RichTextBox;
using WpfRadioButton = System.Windows.Controls.RadioButton;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationStudioWpf.Controls;

namespace AutomationStudioWpf.Interaction;

public sealed class LogPanelController
{
    private readonly WpfRichTextBox _logTextBox;
    private readonly WpfRadioButton _filterAllRadio;
    private readonly WpfRadioButton _filterInfoRadio;
    private readonly WpfRadioButton _filterWarnRadio;
    private readonly WpfRadioButton _filterErrorRadio;
    // Keep the entire bounded history in Logger, but never format thousands of
    // Paragraphs during a running script. A reader on an older page owns a stable snapshot.
    internal const int PageSize = 100;
    private LogLevel? _level;
    private readonly LogHistoryBar _history;
    private readonly DispatcherTimer _render;
    private LogEntry[] _snapshot = [];
    private int _backPages;
    private int _unread;
    private bool _dirty = true;
    private bool _following = true;
    private bool _selectAll;

    public LogPanelController(
        WpfRichTextBox logTextBox,
        WpfRadioButton filterAllRadio,
        WpfRadioButton filterInfoRadio,
        WpfRadioButton filterWarnRadio,
        WpfRadioButton filterErrorRadio,
        LogHistoryBar history)
    {
        _logTextBox = logTextBox;
        _logTextBox.IsUndoEnabled = false;
        _filterAllRadio = filterAllRadio;
        _filterInfoRadio = filterInfoRadio;
        _filterWarnRadio = filterWarnRadio;
        _filterErrorRadio = filterErrorRadio;
        _history = history;
        _render = new DispatcherTimer(DispatcherPriority.Background, _logTextBox.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(160)
        };
        _render.Tick += (_, _) =>
        {
            _render.Stop();
            if (!_logTextBox.IsVisible || !_dirty) return;
            if (Following()) RenderLatest();
            else UpdateNavigation();
        };
        history.Older.Click += (_, _) => Page(1);
        history.Newer.Click += (_, _) => Page(-1);
        history.Jump.Click += (_, _) => JumpToEnd();
        history.CopyAll.Click += (_, _) => CopyAll();
        _logTextBox.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.End) JumpToEnd();
            else if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.Home && _snapshot.Length > PageSize)
            {
                _backPages = (_snapshot.Length - 1) / PageSize;
                RenderPage(false);
            }
            else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.PageUp) Page(1);
            else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.PageDown) Page(-1);
            else return;
            e.Handled = true;
        };
        _logTextBox.SelectionChanged += (_, _) => _selectAll = false;
        _logTextBox.IsVisibleChanged += (_, args) =>
        {
            if (!(bool)args.NewValue)
            {
                _following = Following();
                _render.Stop();
            }
            else
            {
                _logTextBox.Dispatcher.InvokeAsync(() =>
                {
                    if (!_logTextBox.IsVisible) return;
                    if (_following && _dirty) RenderLatest();
                    else if (_following) _logTextBox.ScrollToEnd();
                    else UpdateNavigation();
                }, DispatcherPriority.Loaded);
            }
        };
        BindTextCommands();
    }

    public void Refresh()
    {
        // Theme switches must not throw away a selection or jump away from a history page.
        int index = PageStart;
        foreach (var block in _logTextBox.Document.Blocks)
        {
            if (index >= PageEnd) break;
            block.Foreground = LoggingModule.GetLevelBrush(_snapshot[index++].Level);
        }
    }

    public void HandleEntriesChanged(NotifyCollectionChangedEventArgs e)
    {
        if (Logger.Entries.Count == 0)
        {
            Reset();
            return;
        }
        int added = e.NewItems?.OfType<LogEntry>().Count(MatchesFilter) ?? 0;
        if (e.Action == NotifyCollectionChangedAction.Add && added == 0) return;
        _unread = Math.Min(Logger.MaxUiEntries, _unread + added);
        _dirty = true;
        // Hidden panels need data, not a RichTextBox layout. Do not restart
        // the timer on every entry or a continuous stream will starve rendering.
        if (_logTextBox.IsVisible && !_render.IsEnabled) _render.Start();
    }

    private void RenderLatest(bool rebuild = false)
    {
        _render.Stop();
        var latest = Logger.Entries.Where(MatchesFilter).ToArray();
        bool appended = !rebuild && _backPages == 0 && TryAppend(latest);
        _snapshot = latest;
        _backPages = 0;
        _dirty = false;
        _unread = 0;
        _following = true;
        if (appended) UpdateNavigation();
        else RenderPage(true);
    }

    // A normal trickle should not rebuild the page. Large bursts are cheaper to
    // replace as a detached document than to apply to a live text container.
    private bool TryAppend(LogEntry[] latest)
    {
        if (_snapshot.Length == 0 || latest.Length == 0 || !_logTextBox.Selection.IsEmpty) return false;
        int first = Math.Max(0, latest.Length - PageSize);
        int start = PageStart;
        int count = PageEnd - start;
        if (_logTextBox.Document.Blocks.Count != count) return false;
        int last = latest.Length - 1;
        while (last >= first && !ReferenceEquals(latest[last], _snapshot[^1])) --last;
        int added = latest.Length - last - 1;
        int removed = count + added - (latest.Length - first);
        if (last < first || added > 12 || removed < 0 || removed >= count ||
            !ReferenceEquals(_snapshot[start + removed], latest[first])) return false;
        if (added == 0 && removed == 0) return true;
        var blocks = _logTextBox.Document.Blocks;
        using (_logTextBox.DeclareChangeBlock())
        {
            for (int n = 0; n < removed; n++) blocks.Remove(blocks.FirstBlock);
            for (int i = last + 1; i < latest.Length; i++)
                blocks.Add(LogEntryDocumentRenderer.CreateBlock(latest[i], _logTextBox));
        }
        _logTextBox.ScrollToEnd();
        return true;
    }

    private int PageEnd => Math.Max(0, _snapshot.Length - _backPages * PageSize);
    private int PageStart => Math.Max(0, PageEnd - PageSize);

    private void RenderPage(bool atBottom)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = _logTextBox.FontFamily,
            FontSize = _logTextBox.FontSize,
        };
        int end = PageEnd;
        var widths = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = PageStart; i < end; i++)
            document.Blocks.Add(LogEntryDocumentRenderer.CreateBlock(_snapshot[i], _logTextBox, widths));
        _selectAll = false;
        _logTextBox.Document = document;
        UpdateNavigation();
        if (atBottom) _logTextBox.ScrollToEnd();
        else _logTextBox.ScrollToHome();
    }

    private void Page(int delta)
    {
        if (delta > 0 ? PageStart == 0 : _backPages == 0) return;
        _backPages += delta;
        _following = false;
        RenderPage(false);
    }

    public void ApplyFilterFromUi()
    {
        _level = _filterAllRadio.IsChecked == true ? null :
                                    _filterInfoRadio.IsChecked == true ? LogLevel.Info :
                                    _filterWarnRadio.IsChecked == true ? LogLevel.Warn :
                                    _filterErrorRadio.IsChecked == true ? LogLevel.Error : null;
        if (_logTextBox.IsVisible) RenderLatest(rebuild: true);
        else Reset();
    }

    // Entries are immutable. Weak keys do not keep evicted history alive.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<LogEntry, object> _hidden = new();
    internal void ClearView()
    {
        _hidden.Clear();
        foreach (var entry in Logger.Entries) _hidden.GetValue(entry, _ => new object());
        Reset();
    }

    public void Clear() => Logger.ClearUiEntries();

    private void Reset()
    {
        _render.Stop();
        _snapshot = [];
        _backPages = _unread = 0;
        _dirty = _following = true;
        _logTextBox.Document.Blocks.Clear();
        UpdateNavigation();
    }

    private bool Following()
    {
        if (_backPages > 0 || !_logTextBox.Selection.IsEmpty) return false;
        var viewer = FindVisualChild<System.Windows.Controls.ScrollViewer>(_logTextBox);
        return viewer is null || viewer.ScrollableHeight - viewer.VerticalOffset <= 24;
    }

    public void JumpToEnd()
    {
        if (!_logTextBox.IsVisible) return;
        if (_dirty || _backPages > 0) RenderLatest();
        else
        {
            var end = _logTextBox.Document.ContentEnd;
            _logTextBox.Selection.Select(end, end);
            _logTextBox.ScrollToEnd();
        }
    }

    private void UpdateNavigation() => _history.Update(PageStart, PageEnd, _snapshot.Length, _unread);

    internal static string CopyText(IEnumerable<LogEntry> entries) =>
        string.Join(Environment.NewLine, entries.Select(e => LogEntryDocumentRenderer.Prefix(e) + (e.Message ?? "").ReplaceLineEndings()));

    public void CopyAll() => ClipboardHelper.TrySetText(CopyText(Logger.Entries.Where(MatchesFilter)));

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } descendant) return descendant;
        }
        return null;
    }

    private void BindTextCommands()
    {
        _logTextBox.InputBindings.Add(new KeyBinding(ApplicationCommands.Copy, Key.C, ModifierKeys.Control));
        _logTextBox.InputBindings.Add(new KeyBinding(ApplicationCommands.SelectAll, Key.A, ModifierKeys.Control));

        _logTextBox.CommandBindings.Add(new CommandBinding(
            ApplicationCommands.Copy,
            (_, e) =>
            {
                string text = _selectAll ? CopyText(_snapshot) : _logTextBox.Selection.Text;
                if (!string.IsNullOrEmpty(text))
                    ClipboardHelper.TrySetText(text);
                e.Handled = true;
            },
            (_, e) => e.CanExecute = !_logTextBox.Selection.IsEmpty));

        _logTextBox.CommandBindings.Add(new CommandBinding(
            ApplicationCommands.SelectAll,
            (_, e) =>
            {
                _logTextBox.SelectAll();
                _selectAll = _snapshot.Length > PageSize;
                e.Handled = true;
            },
            (_, e) => e.CanExecute = true));
    }

    private bool MatchesFilter(LogEntry entry) => !_hidden.TryGetValue(entry, out _) && (_level is null || entry.Level == _level);
}
