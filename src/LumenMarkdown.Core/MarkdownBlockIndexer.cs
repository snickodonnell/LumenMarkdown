namespace LumenMarkdown.Core;

/// <summary>One displayed block: a byte range that covers one source line, or several that flow together.</summary>
/// <param name="Line">Source line the block starts on, counted from zero.</param>
/// <param name="ListIndent">0 outside lists; otherwise one more than the column of the owning list marker.</param>
/// <param name="Strip">Columns of indentation to remove from code.</param>
internal readonly record struct BlockDescriptor(
    long Offset, int Length, int Line, MarkdownKind Kind, byte ListIndent, byte Strip, bool MultiLine);

/// <summary>
/// Turns source lines into display blocks in a single forward pass. Wrapped lines join the paragraph, list item or
/// quote they belong to; code and table rows stay one block per line so very large ones remain virtualized.
/// </summary>
internal sealed class MarkdownBlockIndexer(int capacity)
{
    // Bounds one text element, so a huge file with no blank lines still scrolls smoothly.
    private const int MaxBlockLines = 100;
    private const int MaxBlockBytes = 16 * 1024;

    private enum OpenText : byte { None, Paragraph, ListItem, Quote }
    private enum TableState : byte { None, Candidate, Body }
    private readonly record struct ListLevel(int Marker, int Content);

    private readonly List<BlockDescriptor> _blocks = new(capacity);
    private readonly List<ListLevel> _lists = [];
    private OpenText _open;
    private int _openLines;
    private int _quoteDepth;
    private byte _fenceMarker;
    private int _fenceLength;
    private byte _fenceStrip;
    private byte _fenceIndent;
    private byte _quoteFenceMarker;
    private int _quoteFenceLength;
    private TableState _table;
    private bool _candidateContinuesText;
    private bool _html;
    private bool _comment;
    private int _frontMatterLines;

    public int LineCount { get; private set; }

    public bool HasInvalidUtf8 { get; set; }

    /// <summary>Destinations of "[label]: url" definitions, by normalized label.</summary>
    public Dictionary<string, string> References { get; } = [];

    public void ExpectFrontMatter(int lines) => _frontMatterLines = lines;

    public BlockDescriptor[] Complete()
    {
        ResolveTableCandidate();
        if (_blocks.Count == 0)
        {
            LineCount = 1;
            _blocks.Add(new BlockDescriptor(0, 0, 0, MarkdownKind.Blank, 0, 0, false));
        }
        return _blocks.ToArray();
    }

    /// <param name="line">The line without its line ending.</param>
    public void AddLine(ReadOnlySpan<byte> line, long offset)
    {
        LineCount++;
        if (LineCount <= _frontMatterLines)
        {
            Emit(LineCount == 1 ? MarkdownKind.CodeFence : LineCount == _frontMatterLines ? MarkdownKind.CodeFenceEnd : MarkdownKind.Code,
                offset, line.Length);
            return;
        }

        var columns = MarkdownSyntax.MeasureIndent(line, out var indentLength);
        var text = line[indentLength..].TrimEnd(" \t"u8);

        if (_fenceLength > 0)
        {
            var closes = MarkdownSyntax.IsFenceClose(text, _fenceMarker, _fenceLength);
            Emit(closes ? MarkdownKind.CodeFenceEnd : MarkdownKind.Code, offset, line.Length, _fenceIndent, _fenceStrip);
            if (closes) _fenceLength = 0;
            return;
        }

        if (_comment)
        {
            _comment = text.IndexOf("-->"u8) < 0;
            Emit(MarkdownKind.Hidden, offset, 0);
            return;
        }

        if (_table == TableState.Candidate)
        {
            if (MarkdownSyntax.IsTableDelimiter(text))
            {
                _blocks[^1] = _blocks[^1] with { Kind = MarkdownKind.TableHeader };
                Emit(MarkdownKind.TableDelimiter, offset, line.Length);
                _table = TableState.Body;
                return;
            }
            ResolveTableCandidate();
        }

        var inTable = _table == TableState.Body;
        _table = TableState.None;

        if (text.IsEmpty)
        {
            _html = false;
            _quoteFenceLength = 0;
            Emit(MarkdownKind.Blank, offset, 0);
            return;
        }

        if (text[0] != (byte)'>') _quoteFenceLength = 0;
        var relative = columns - ContentColumn(columns);
        var isList = MarkdownSyntax.IsListMarker(text, out var listKind, out var contentOffset, out var interrupts);

        if ((relative < 4 || _lists.Count > 0) && MarkdownSyntax.IsFenceOpen(text, out _fenceMarker, out var fenceLength))
        {
            CloseListsAfter(columns);
            _fenceLength = fenceLength;
            _fenceIndent = CurrentListIndent;
            _fenceStrip = ToByte(columns);
            Emit(MarkdownKind.CodeFence, offset, line.Length, _fenceIndent);
            return;
        }

        // Deeply indented list markers are treated as nested items rather than code.
        if (relative >= 4 && !isList)
        {
            if (TryContinue(offset, line.Length)) return;
            CloseListsAfter(columns);
            Emit(MarkdownKind.IndentedCode, offset, line.Length, CurrentListIndent, ToByte(columns - relative + 4));
            return;
        }

        if (_open == OpenText.Paragraph && MarkdownSyntax.SetextLevel(text) is > 0 and var setext)
        {
            _blocks[^1] = _blocks[^1] with { Kind = MarkdownKind.Heading1 + (byte)(setext - 1), ListIndent = 0 };
            _open = OpenText.None;
            return;
        }

        if (MarkdownSyntax.IsRule(text))
        {
            CloseListsAfter(columns);
            Emit(MarkdownKind.Rule, offset, line.Length);
            return;
        }

        if (MarkdownSyntax.HeadingLevel(text) is > 0 and var level)
        {
            CloseListsAfter(columns);
            Emit(MarkdownKind.Heading1 + (byte)(level - 1), offset, line.Length);
            return;
        }

        if (text[0] == (byte)'>')
        {
            AddQuote(text, offset, line.Length, columns);
            return;
        }

        if (isList && (interrupts || _open != OpenText.Paragraph || _lists.Count > 0))
        {
            CloseListsAfter(columns);
            _lists.Add(new ListLevel(columns, columns + contentOffset));
            Emit(listKind, offset, line.Length, CurrentListIndent);
            Open(OpenText.ListItem);
            return;
        }

        if (text.StartsWith("<!--"u8) && (text.IndexOf("-->"u8) is var commentEnd && (commentEnd < 0 || commentEnd == text.Length - 3)))
        {
            _comment = commentEnd < 0;
            Emit(MarkdownKind.Hidden, offset, 0);
            return;
        }

        if (_open == OpenText.None && text[0] == (byte)'[' &&
            MarkdownLinkTarget.TryReadDefinition(System.Text.Encoding.UTF8.GetString(text), out var label, out var target))
        {
            References.TryAdd(label, target);
            Emit(MarkdownKind.Hidden, offset, 0);
            return;
        }

        if (MarkdownSyntax.HasPipe(text))
        {
            if (inTable)
            {
                Emit(MarkdownKind.Table, offset, line.Length);
                _table = TableState.Body;
                return;
            }
            // Only the next line tells a table header from prose, so remember how to undo this.
            _candidateContinuesText = CanContinue(offset, line.Length);
            if (!_candidateContinuesText) CloseListsAfter(columns);
            _blocks.Add(new BlockDescriptor(offset, line.Length, LineCount - 1, MarkdownKind.Table, CurrentListIndent, 0, false));
            _table = TableState.Candidate;
            return;
        }

        if (MarkdownSyntax.IsHtmlBlock(text)) _html = true;
        if (!_html && TryContinue(offset, line.Length)) return;
        CloseListsAfter(columns);
        Emit(MarkdownKind.Paragraph, offset, line.Length, CurrentListIndent);
        if (!_html) Open(OpenText.Paragraph);
    }

    private void AddQuote(ReadOnlySpan<byte> text, long offset, int length, int columns)
    {
        var depth = 0;
        while (!text.IsEmpty && text[0] == (byte)'>')
        {
            depth++;
            text = text[1..];
            if (!text.IsEmpty && text[0] == (byte)' ' && text.Length > 1 && text[1] == (byte)'>') text = text[1..];
        }
        var indent = MarkdownSyntax.MeasureIndent(text, out var indentLength);
        text = text[indentLength..];

        var opensFence = false;
        var plain = false;
        var item = false;
        if (_quoteFenceLength > 0)
        {
            if (MarkdownSyntax.IsFenceClose(text, _quoteFenceMarker, _quoteFenceLength)) _quoteFenceLength = 0;
        }
        else if (MarkdownSyntax.IsFenceOpen(text, out var marker, out var fenceLength))
        {
            opensFence = true;
            _quoteFenceMarker = marker;
            _quoteFenceLength = fenceLength;
        }
        else if (!text.IsEmpty)
        {
            item = MarkdownSyntax.IsListMarker(text, out _, out _, out _) && !MarkdownSyntax.IsRule(text);
            plain = !item && !MarkdownSyntax.IsRule(text) && !text.StartsWith("[!"u8) &&
                    MarkdownSyntax.HeadingLevel(text) == 0 && MarkdownSyntax.SetextLevel(text) == 0 &&
                    !MarkdownSyntax.HasPipe(text) && !MarkdownSyntax.IsHtmlBlock(text) &&
                    (indent < 5 || _open == OpenText.Quote);
        }

        if (plain && _open == OpenText.Quote && _quoteDepth == depth && TryContinue(offset, length)) return;
        CloseListsAfter(columns);
        Emit(MarkdownKind.Quote, offset, length, CurrentListIndent);
        if (!opensFence && (plain || item))
        {
            Open(OpenText.Quote);
            _quoteDepth = depth;
        }
    }

    private void ResolveTableCandidate()
    {
        if (_table != TableState.Candidate) return;
        _table = TableState.None;
        var row = _blocks[^1];
        if (_candidateContinuesText)
        {
            _blocks.RemoveAt(_blocks.Count - 1);
            TryContinue(row.Offset, row.Length);
            return;
        }
        _blocks[^1] = row with { Kind = MarkdownKind.Paragraph };
        Open(OpenText.Paragraph);
    }

    private bool CanContinue(long offset, int length) =>
        _open != OpenText.None && _openLines < MaxBlockLines && offset + length - _blocks[^1].Offset <= MaxBlockBytes;

    private bool TryContinue(long offset, int length)
    {
        if (!CanContinue(offset, length)) return false;
        var block = _blocks[^1];
        _blocks[^1] = block with { Length = (int)(offset + length - block.Offset), MultiLine = true };
        _openLines++;
        return true;
    }

    private void Emit(MarkdownKind kind, long offset, int length, byte listIndent = 0, byte strip = 0)
    {
        _open = OpenText.None;
        _blocks.Add(new BlockDescriptor(offset, length, LineCount - 1, kind, listIndent, strip, false));
    }

    private void Open(OpenText kind)
    {
        _open = kind;
        _openLines = 1;
    }

    /// <summary>Column where the text of the deepest list item containing this indentation starts.</summary>
    private int ContentColumn(int columns)
    {
        for (var i = _lists.Count - 1; i >= 0; i--)
            if (_lists[i].Content <= columns) return _lists[i].Content;
        return 0;
    }

    private void CloseListsAfter(int columns)
    {
        while (_lists.Count > 0 && _lists[^1].Content > columns) _lists.RemoveAt(_lists.Count - 1);
    }

    private byte CurrentListIndent => _lists.Count == 0 ? (byte)0 : ToByte(_lists[^1].Marker + 1);
    private static byte ToByte(int value) => (byte)Math.Min(value, byte.MaxValue);
}
