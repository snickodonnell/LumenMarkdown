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
    private string _folder = string.Empty;
    private string? _problem;
    private bool _isLoading = true;
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _changeTimer;
    private int _loadVersion;
    private int _readFailed;
    private string _searchQuery = string.Empty;
    private const int MaxMatches = 100_000;
    private TextPosition[] _searchMatches = [];
    private int _currentSearchMatch = -1;
    private HeadingItem[]? _headings;
    private TableLayoutCache? _tableLayouts;
    private double _viewportWidth;
    private (TextPosition Start, TextPosition End)? _selection;

    public DocumentTab(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        Title = System.IO.Path.GetFileName(path);
        Images = new DocumentImages(Path);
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
    /// <summary>Folder that tells this tab from others with the same file name; empty when the name is enough.</summary>
    public string Folder { get => _folder; set { if (_folder == value) return; _folder = value; OnPropertyChanged(); OnPropertyChanged(nameof(FullTitle)); } }
    public string FullTitle => Folder.Length == 0 ? Title : $"{Title} ({Folder})";
    public CancellationTokenSource Cancellation { get; } = new();
    public IList? Lines { get => _lines; private set { _lines = value; OnPropertyChanged(); } }
    public string Status { get => _status; set { _status = value; OnPropertyChanged(); } }
    /// <summary>Why the file can't be read right now, shown above the document; null when it can.</summary>
    public string? Problem { get => _problem; private set { if (_problem == value) return; _problem = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasProblem)); } }
    public bool HasProblem => _problem is not null;
    public bool IsLoading { get => _isLoading; private set { _isLoading = value; OnPropertyChanged(); } }
    public string SearchQuery { get => _searchQuery; private set { _searchQuery = value; OnPropertyChanged(); } }
    public DocumentImages Images { get; }
    public int SearchMatchCount => _searchMatches.Length;
    /// <summary>True when the search stopped early because nearly everything matched.</summary>
    public bool HasMoreMatches => _searchMatches.Length >= MaxMatches;
    public int CurrentSearchMatch => _currentSearchMatch;
    public TextPosition? CurrentMatch => _currentSearchMatch >= 0 && _currentSearchMatch < _searchMatches.Length ? _searchMatches[_currentSearchMatch] : null;
    public ReadingPosition Position { get; set; } = ReadingPosition.Start;

    /// <summary>Selected text with its ends in document order, or null.</summary>
    public (TextPosition Start, TextPosition End)? Selection { get => _selection; private set { _selection = value; OnPropertyChanged(); } }

    public void Select(TextPosition anchor, TextPosition caret)
    {
        var range = anchor.CompareTo(caret) <= 0 ? (anchor, caret) : (caret, anchor);
        (TextPosition, TextPosition)? selection = anchor == caret ? null : range;
        if (selection != Selection) Selection = selection;
    }

    public void SelectAll()
    {
        if (_source is not null) Select(default, new TextPosition(_source.Count, 0));
    }

    /// <summary>The selected text. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file is unavailable.</summary>
    public Task<string> GetSelectedTextAsync() => _source is { } source && Selection is { } selection
        ? Task.Run(() => MarkdownSelection.Copy(source, selection.Start, selection.End))
        : Task.FromResult(string.Empty);

    /// <summary>The contents of a fenced block, given its opening line.</summary>
    public Task<string> GetCodeAsync(int fence)
    {
        if (_source is not { } source) return Task.FromResult(string.Empty);
        return Task.Run(() =>
        {
            var lines = new List<string>();
            for (var i = fence + 1; i < source.Count && source.KindAt(i) == MarkdownKind.Code; i++) lines.Add(source.GetLine(i).Text);
            return string.Join("\r\n", lines);
        });
    }

    public int BlockAtLine(int line) => _source?.BlockAtLine(line) ?? 0;
    public int LineAt(int block) => _source is { } source && block < source.Count ? source.LineAt(block) : 0;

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
    public event Action<DocumentTab, int>? CodeCopyRequested;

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
        Selection = null;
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
        TextPosition[] matches = [];
        var completed = true;
        if (source is not null && !string.IsNullOrWhiteSpace(query))
        {
            try
            {
                matches = await Task.Run(() =>
                {
                    var found = new List<TextPosition>();
                    for (var i = 0; i < source.Count && found.Count < MaxMatches; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var text = source.DisplayText(i);
                        for (var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0 && found.Count < MaxMatches;
                             at = text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
                            found.Add(new TextPosition(i, at));
                    }
                    return found.ToArray();
                }, cancellationToken);
            }
            catch (Exception ex) when (IsFileUnavailable(ex)) { completed = false; }
            if (!ReferenceEquals(source, _source)) return true;
        }
        _searchMatches = matches;
        _currentSearchMatch = matches.Length > 0 ? 0 : -1;
        OnPropertyChanged(nameof(CurrentMatch));
        return completed;
    }

    public void MoveSearch(bool previous)
    {
        if (_searchMatches.Length == 0) return;
        _currentSearchMatch = previous
            ? (_currentSearchMatch - 1 + _searchMatches.Length) % _searchMatches.Length
            : (_currentSearchMatch + 1) % _searchMatches.Length;
        OnPropertyChanged(nameof(CurrentMatch));
    }

    /// <summary>Lists the headings. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file is unavailable.</summary>
    public async Task<IReadOnlyList<HeadingItem>> GetHeadingsAsync(CancellationToken cancellationToken = default)
    {
        if (_headings is not null) return _headings;
        if (_source is null) return [];
        var source = _source;
        var headings = await Task.Run(() =>
        {
            var found = new List<(int Index, int Level, string Title)>();
            for (var i = 0; i < source.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (source.KindAt(i) is not (>= MarkdownKind.Heading1 and <= MarkdownKind.Heading6)) continue;
                found.Add((i, (int)source.KindAt(i) - (int)MarkdownKind.Heading1 + 1, source.DisplayText(i).Replace('\n', ' ')));
            }
            var slugs = MarkdownNavigation.UniqueSlugs(found.Select(heading => heading.Title));
            return found.Select((heading, i) => new HeadingItem(heading.Index, heading.Level, heading.Title, slugs[i])).ToArray();
        }, cancellationToken);
        if (ReferenceEquals(source, _source)) _headings = headings;
        return headings;
    }

    public void RequestLink(string target) => LinkRequested?.Invoke(this, target);
    public void RequestCodeCopy(int fence) => CodeCopyRequested?.Invoke(this, fence);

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
    /// <summary>What screen readers announce for the block.</summary>
    public override string ToString() => MarkdownDisplay.Text(ReadLine(), Source.References);
    public bool Equals(DocumentLineItem? other) => other is not null && other.Index == Index && ReferenceEquals(other.Source, Source);
    public override bool Equals(object? obj) => Equals(obj as DocumentLineItem);
    public override int GetHashCode() => Index;
}

/// <summary>What was at the top of the window: a source line, and how far down its block's top edge was (negative when scrolled past).</summary>
public sealed record ReadingPosition(int Line, double Top)
{
    public static readonly ReadingPosition Start = new(0, 0);
}

internal sealed record HeadingItem(int LineIndex, int Level, string Title, string Slug)
{
    public string Display => $"{new string(' ', Math.Max(0, Level - 1) * 3)}{Title}";
    /// <summary>What screen readers announce, and what typing a letter in the outline searches.</summary>
    public override string ToString() => Title;
}
