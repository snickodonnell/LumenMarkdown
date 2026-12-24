using System.Buffers;
using System.Text;

namespace LumenMarkdown.Core;

/// <summary>A document as an indexed list of display blocks whose text is decoded on demand.</summary>
public abstract class MarkdownDocumentSource : IDisposable
{
    private const int ReadAheadBlocks = 128;
    private const int MaxReadAheadBytes = 1024 * 1024;
    private const int MaxCachedBlocks = 2048;
    private const int MaxCachedCharacters = 4 * 1024 * 1024;
    private readonly BlockDescriptor[] _blocks;
    private readonly Dictionary<int, string> _cache = [];
    private readonly Queue<int> _cacheOrder = [];
    private readonly object _cacheGate = new();
    private long _cachedCharacters;

    private protected MarkdownDocumentSource(long size, MarkdownBlockIndexer index)
    {
        SizeBytes = size;
        _blocks = index.Complete();
        LineCount = index.LineCount;
        References = index.References;
    }

    /// <summary>Number of display blocks.</summary>
    public int Count => _blocks.Length;
    /// <summary>Number of lines in the source file.</summary>
    public int LineCount { get; }
    public long SizeBytes { get; }
    public int CachedLineCount { get { lock (_cacheGate) return _cache.Count; } }
    public long CachedTextCharacters { get { lock (_cacheGate) return _cachedCharacters; } }

    /// <summary>Destinations of "[label]: url" definitions, by normalized label.</summary>
    public IReadOnlyDictionary<string, string> References { get; }

    /// <summary>Source line a block starts on, counted from zero.</summary>
    public int LineAt(int index) => _blocks[index].Line;

    /// <summary>The block containing a source line.</summary>
    public int BlockAtLine(int line)
    {
        int low = 0, high = _blocks.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_blocks[middle].Line <= line) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>The text a reader sees for a block. Throws like <see cref="GetLine"/> when the file is unavailable.</summary>
    public string DisplayText(int index) => MarkdownDisplay.Text(GetLine(index), References);

    /// <summary>The kind of a block, without reading its text.</summary>
    public MarkdownKind KindAt(int index) => _blocks[index].Kind;

    /// <summary>Reads one block. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file is unavailable.</summary>
    public MarkdownLine GetLine(int index)
    {
        if ((uint)index >= (uint)_blocks.Length) throw new ArgumentOutOfRangeException(nameof(index));
        var block = _blocks[index];
        if (block.Length == 0) return new MarkdownLine(block.Kind, string.Empty, block.ListIndent);

        lock (_cacheGate)
        {
            if (!_cache.TryGetValue(index, out var text)) text = LoadBatch(index);
            return new MarkdownLine(block.Kind, text, block.ListIndent);
        }
    }

    /// <summary>Fills the buffer from the given position and returns the bytes read, fewer only at the end of the document.</summary>
    protected abstract int Read(long offset, Span<byte> buffer);

    private string LoadBatch(int requestedIndex)
    {
        var first = _blocks[requestedIndex];
        var endIndex = requestedIndex + 1;
        while (endIndex < _blocks.Length && endIndex - requestedIndex < ReadAheadBlocks &&
               _blocks[endIndex].Offset + _blocks[endIndex].Length - first.Offset <= MaxReadAheadBytes)
            endIndex++;

        var last = _blocks[endIndex - 1];
        var byteCount = checked((int)(last.Offset + last.Length - first.Offset));
        var rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var total = Read(first.Offset, rented.AsSpan(0, byteCount));
            var requestedText = string.Empty;
            for (var index = requestedIndex; index < endIndex; index++)
            {
                var block = _blocks[index];
                var start = (int)(block.Offset - first.Offset);
                var length = Math.Clamp(total - start, 0, block.Length);
                var text = length == 0 ? string.Empty : MarkdownBlockText.Decode(block, rented.AsSpan(start, length));
                AddToCache(index, text);
                if (index == requestedIndex) requestedText = text;
            }
            return requestedText;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private void AddToCache(int index, string text)
    {
        if (!_cache.TryAdd(index, text)) return;
        _cacheOrder.Enqueue(index);
        _cachedCharacters += text.Length;

        while ((_cache.Count > MaxCachedBlocks || _cachedCharacters > MaxCachedCharacters) && _cacheOrder.Count > 1)
        {
            if (_cache.Remove(_cacheOrder.Dequeue(), out var removed)) _cachedCharacters -= removed.Length;
        }
    }

    public void Dispose()
    {
        lock (_cacheGate)
        {
            _cache.Clear();
            _cacheOrder.Clear();
            _cachedCharacters = 0;
        }
        GC.SuppressFinalize(this);
    }

    public static MarkdownDocumentSource FromText(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new MemoryMarkdownSource(bytes, bytes.Length, IndexAsync(new MemoryStream(bytes), 0, bytes.Length, null, default).GetAwaiter().GetResult());
    }

    public static async Task<MarkdownDocumentSource> OpenAsync(
        string path,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var size = stream.Length;
        var bom = new byte[3];
        var read = await stream.ReadAtLeastAsync(bom, bom.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);

        if (read >= 2 && ((bom[0] == 0xFF && bom[1] == 0xFE) || (bom[0] == 0xFE && bom[1] == 0xFF)))
        {
            // UTF-16 files are transcoded once so every document shares the same UTF-8 index.
            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.Unicode, detectEncodingFromByteOrderMarks: true, bufferSize: 1024 * 1024);
            var bytes = Encoding.UTF8.GetBytes(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
            var memoryIndex = await IndexAsync(new MemoryStream(bytes), 0, bytes.Length, progress, cancellationToken).ConfigureAwait(false);
            return new MemoryMarkdownSource(bytes, size, memoryIndex);
        }

        var start = read == 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF ? 3 : 0;
        stream.Position = start;
        var index = await IndexAsync(stream, start, size, progress, cancellationToken).ConfigureAwait(false);
        if (index.HasInvalidUtf8 && size <= LegacyText.MaxBytes)
        {
            var bytes = await LegacyText.ReadAllBytesAsync(stream, cancellationToken).ConfigureAwait(false);
            if (LegacyText.IsWindows1252(bytes))
            {
                bytes = Encoding.Convert(LegacyText.Windows1252, Encoding.UTF8, bytes);
                var legacyIndex = await IndexAsync(new MemoryStream(bytes), 0, bytes.Length, progress, cancellationToken).ConfigureAwait(false);
                return new MemoryMarkdownSource(bytes, size, legacyIndex);
            }
        }
        return new FileMarkdownSource(path, size, index);
    }

    private static async Task<MarkdownBlockIndexer> IndexAsync(
        Stream stream, long position, long size, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var index = new MarkdownBlockIndexer((int)Math.Clamp(size / 64, 16, 2_000_000));
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        var filled = 0;
        var first = true;
        var nextReport = 8L * 1024 * 1024;
        try
        {
            while (true)
            {
                if (filled == buffer.Length)
                {
                    // One line is longer than the buffer; tables and fences need to see all of it.
                    var larger = ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
                    buffer.AsSpan(0, filled).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }

                var read = await stream.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                filled += read;
                if (first) index.ExpectFrontMatter(MarkdownSyntax.FrontMatterLines(buffer.AsSpan(0, filled)));
                first = false;

                var consumed = AddCompleteLines(index, buffer.AsSpan(0, filled), position);
                if (!System.Text.Unicode.Utf8.IsValid(buffer.AsSpan(0, consumed))) index.HasInvalidUtf8 = true;
                buffer.AsSpan(consumed, filled - consumed).CopyTo(buffer);
                filled -= consumed;
                position += consumed;
                if (position >= nextReport)
                {
                    progress?.Report(Math.Min(1, (double)position / size));
                    nextReport = position + 8L * 1024 * 1024;
                }
            }
            if (filled > 0) index.AddLine(TrimCarriageReturn(buffer.AsSpan(0, filled)), position);
            if (!System.Text.Unicode.Utf8.IsValid(buffer.AsSpan(0, filled))) index.HasInvalidUtf8 = true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        progress?.Report(1);
        return index;
    }

    private static int AddCompleteLines(MarkdownBlockIndexer index, ReadOnlySpan<byte> buffer, long position)
    {
        var start = 0;
        while (buffer[start..].IndexOf((byte)'\n') is >= 0 and var length)
        {
            index.AddLine(TrimCarriageReturn(buffer.Slice(start, length)), position + start);
            start += length + 1;
        }
        return start;
    }

    private static ReadOnlySpan<byte> TrimCarriageReturn(ReadOnlySpan<byte> line) =>
        !line.IsEmpty && line[^1] == (byte)'\r' ? line[..^1] : line;
}

/// <summary>Reads text from disk on demand. No handle is kept, so other programs can save, replace or delete the file.</summary>
internal sealed class FileMarkdownSource(string path, long size, MarkdownBlockIndexer index) : MarkdownDocumentSource(size, index)
{
    protected override int Read(long offset, Span<byte> buffer)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        var total = 0;
        while (total < buffer.Length)
        {
            var read = RandomAccess.Read(handle, buffer[total..], offset + total);
            if (read == 0) break;
            total += read;
        }
        return total;
    }
}

internal sealed class MemoryMarkdownSource(byte[] bytes, long size, MarkdownBlockIndexer index) : MarkdownDocumentSource(size, index)
{
    protected override int Read(long offset, Span<byte> buffer)
    {
        bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        return buffer.Length;
    }
}
