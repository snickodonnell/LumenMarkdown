using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using LumenMarkdown.Core;

namespace LumenMarkdown;

internal sealed class DocumentTab : INotifyPropertyChanged, IDisposable
{
    private MarkdownDocumentSource? _source;
    private DateTime _sourceStamp;
    private IList? _lines;
    private string _status = "Opening…";
    private string? _problem;
    private bool _isLoading = true;
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _changeTimer;
    private int _loadVersion;
    private int _readFailed;
    private string _searchQuery = string.Empty;
    private int[] _searchMatches = [];
    private int _currentSearchMatch = -1;
    private HeadingItem[]? _headings;
    private TableLayoutCache? _tableLayouts;
    private double _viewportWidth;

    public DocumentTab(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        Title = System.IO.Path.GetFileName(path);
        _changeTimer = new Timer(_ => ExternalChanged?.Invoke(this, EventArgs.Empty));
        _watcher = new FileSystemWatcher(System.IO.Path.GetDirectoryName(Path)!, "*")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime
        };
        _watcher.Changed += Watcher_Changed;
        _watcher.Created += Watcher_Changed;
        _watcher.Deleted += Watcher_Changed;
        _watcher.Renamed += Watcher_Renamed;
    }

    public string Path { get; }
    public string Title { get; }
    public CancellationTokenSource Cancellation { get; } = new();
    public IList? Lines { get => _lines; private set { _lines = value; OnPropertyChanged(); } }
    public string Status { get => _status; set { _status = value; OnPropertyChanged(); } }
    /// <summary>Why the file can't be read right now, shown above the document; null when it can.</summary>
    public string? Problem { get => _problem; private set { if (_problem == value) return; _problem = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasProblem)); } }
    public bool HasProblem => _problem is not null;
    public bool IsLoading { get => _isLoading; private set { _isLoading = value; OnPropertyChanged(); } }
    public string SearchQuery { get => _searchQuery; private set { _searchQuery = value; OnPropertyChanged(); } }
    public IReadOnlyList<int> SearchMatches => _searchMatches;
    public int CurrentSearchMatch => _currentSearchMatch;
    public double ScrollOffset { get; set; }

    /// <summary>Width of the visible document area, used to wrap text and size tables consistently across rows.</summary>
    public double ViewportWidth
    {
        get => _viewportWidth;
        set
        {
            if (Math.Abs(_viewportWidth - value) < 0.5) return;
            _viewportWidth = value;
            OnPropertyChanged();
        }
    }

    public TableLayout? GetTableLayout(int lineIndex) => _tableLayouts?.Get(lineIndex);

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? ExternalChanged;
    public event Action<DocumentTab, string>? LinkRequested;

    /// <summary>Starts a load and returns its version. Only the newest load may attach, so overlapping reloads can't go backwards.</summary>
    public int BeginLoad(string status)
    {
        Status = status;
        if (Lines is null) IsLoading = true;
        try { _watcher.EnableRaisingEvents = true; }
        catch (Exception ex) when (ex is IOException or ArgumentException) { } // Some network locations can't be watched.
        return ++_loadVersion;
    }

    public bool IsCurrentLoad(int version) => version == _loadVersion;

    /// <summary>Shows a newly indexed document. Returns true when the file differs from what was shown before.</summary>
    public bool Attach(MarkdownDocumentSource source, DateTime stamp)
    {
        var changed = _source is null || _source.SizeBytes != source.SizeBytes || _sourceStamp != stamp;
        _source?.Dispose();
        _source = source;
        _sourceStamp = stamp;
        _readFailed = 0;
        _tableLayouts = new TableLayoutCache(source, index => ReadLine(source, index));
        _headings = null;
        Lines = new MarkdownLineList(this, source);
        _searchMatches = [];
        _currentSearchMatch = -1;
        IsLoading = false;
        Problem = null;
        return changed;
    }

    public void Fail(string status, string problem)
    {
        Status = status;
        Problem = problem;
        IsLoading = false;
    }

    /// <summary>
    /// Reads a block for display. The file can be deleted or locked at any moment, and an exception here would surface
    /// in the middle of WPF layout, so an unreadable block shows as empty while the tab reloads.
    /// </summary>
    public MarkdownLine ReadLine(MarkdownDocumentSource source, int index)
    {
        try { return source.GetLine(index); }
        catch (Exception ex) when (IsFileUnavailable(ex))
        {
            if (Interlocked.Exchange(ref _readFailed, 1) == 0) ScheduleChange(0);
            return new MarkdownLine(source.KindAt(index), string.Empty);
        }
    }

    public static bool IsFileUnavailable(Exception ex) => ex is IOException or UnauthorizedAccessException;

    /// <summary>Finds matching blocks. Returns false when the file couldn't be read.</summary>
    public async Task<bool> SearchAsync(string query, CancellationToken cancellationToken)
    {
        SearchQuery = query;
        var source = _source;
        int[] matches = [];
        var completed = true;
        if (source is not null && !string.IsNullOrWhiteSpace(query))
        {
            try
            {
                matches = await Task.Run(() =>
                {
                    var found = new List<int>();
                    for (var i = 0; i < source.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (source.GetLine(i).Text.Contains(query, StringComparison.OrdinalIgnoreCase)) found.Add(i);
                    }
                    return found.ToArray();
                }, cancellationToken);
            }
            catch (Exception ex) when (IsFileUnavailable(ex)) { completed = false; }
            if (!ReferenceEquals(source, _source)) return true;
        }
        _searchMatches = matches;
        _currentSearchMatch = matches.Length > 0 ? 0 : -1;
        OnPropertyChanged(nameof(SearchMatches));
        OnPropertyChanged(nameof(CurrentSearchMatch));
        return completed;
    }

    public int MoveSearch(bool previous)
    {
        if (_searchMatches.Length == 0) return -1;
        _currentSearchMatch = previous
            ? (_currentSearchMatch - 1 + _searchMatches.Length) % _searchMatches.Length
            : (_currentSearchMatch + 1) % _searchMatches.Length;
        OnPropertyChanged(nameof(CurrentSearchMatch));
        return _searchMatches[_currentSearchMatch];
    }

    public int CurrentSearchLine => _currentSearchMatch >= 0 && _currentSearchMatch < _searchMatches.Length
        ? _searchMatches[_currentSearchMatch] : -1;

    /// <summary>Lists the headings. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file is unavailable.</summary>
    public async Task<IReadOnlyList<HeadingItem>> GetHeadingsAsync(CancellationToken cancellationToken = default)
    {
        if (_headings is not null) return _headings;
        if (_source is null) return [];
        var source = _source;
        var headings = await Task.Run(() =>
        {
            var found = new List<HeadingItem>();
            for (var i = 0; i < source.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (source.KindAt(i) is not (>= MarkdownKind.Heading1 and <= MarkdownKind.Heading6)) continue;
                var line = source.GetLine(i);
                var level = (int)line.Kind - (int)MarkdownKind.Heading1 + 1;
                found.Add(new HeadingItem(i, level, MarkdownNavigation.HeadingText(line)));
            }
            return found.ToArray();
        }, cancellationToken);
        if (ReferenceEquals(source, _source)) _headings = headings;
        return headings;
    }

    public void RequestLink(string target) => LinkRequested?.Invoke(this, target);

    /// <summary>Asks for a fresh load, for example from the Retry button.</summary>
    public void RequestReload() => ScheduleChange(0);

    public void Dispose()
    {
        Cancellation.Cancel();
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _changeTimer.Dispose();
        Cancellation.Dispose();
        _source?.Dispose();
    }

    private void ScheduleChange(int delay)
    {
        try { _changeTimer.Change(delay, Timeout.Infinite); }
        catch (ObjectDisposedException) { } // A late file event can arrive while the tab is closing.
    }

    private void Watcher_Changed(object sender, FileSystemEventArgs e)
    {
        if (IsWatchedPath(e.FullPath)) ScheduleChange(300);
    }

    private void Watcher_Renamed(object sender, RenamedEventArgs e)
    {
        if (IsWatchedPath(e.FullPath) || IsWatchedPath(e.OldFullPath)) ScheduleChange(300);
    }

    private bool IsWatchedPath(string path) => string.Equals(System.IO.Path.GetFullPath(path), Path, StringComparison.OrdinalIgnoreCase);

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private sealed class MarkdownLineList(DocumentTab owner, MarkdownDocumentSource source) : IList
    {
        public int Count => source.Count;
        public object? this[int index] { get => new DocumentLineItem(owner, source, index); set => throw new NotSupportedException(); }
        public bool IsReadOnly => true; public bool IsFixedSize => true; public bool IsSynchronized => false; public object SyncRoot => this;
        public int Add(object? value) => throw new NotSupportedException(); public void Clear() => throw new NotSupportedException();
        // ListBox.ScrollIntoView finds its target through IndexOf, so this must answer for items that aren't realized.
        public int IndexOf(object? value) =>
            value is DocumentLineItem item && ReferenceEquals(item.Source, source) ? item.Index : -1;
        public bool Contains(object? value) => IndexOf(value) >= 0;
        public void Insert(int index, object? value) => throw new NotSupportedException(); public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
        public void CopyTo(Array array, int index) { for (var i = 0; i < Count; i++) array.SetValue(this[i], index + i); }
        public IEnumerator GetEnumerator() { for (var i = 0; i < Count; i++) yield return this[i]; }
    }
}

/// <summary>
/// Identifies one block for the list. When row heights differ, WPF walks every item in the document on each layout pass,
/// so creating an item must stay cheap: text is only read when a block is actually drawn.
/// </summary>
internal sealed class DocumentLineItem(DocumentTab owner, MarkdownDocumentSource source, int index) : IEquatable<DocumentLineItem>
{
    public DocumentTab Owner => owner;
    public MarkdownDocumentSource Source => source;
    public int Index => index;
    public MarkdownKind Kind => Source.KindAt(Index);
    public MarkdownLine ReadLine() => Owner.ReadLine(Source, Index);
    public bool Equals(DocumentLineItem? other) => other is not null && other.Index == Index && ReferenceEquals(other.Source, Source);
    public override bool Equals(object? obj) => Equals(obj as DocumentLineItem);
    public override int GetHashCode() => Index;
}

internal sealed record HeadingItem(int LineIndex, int Level, string Title)
{
    public string Display => $"{new string(' ', Math.Max(0, Level - 1) * 3)}{Title}";
    public string Slug => MarkdownNavigation.HeadingSlug(Title);
}
