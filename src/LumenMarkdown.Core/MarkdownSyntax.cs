namespace LumenMarkdown.Core;

/// <summary>Stateless tests for how a single line (UTF-8, indentation already removed) can start a block.</summary>
internal static class MarkdownSyntax
{
    private static readonly HashSet<string> HtmlBlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "br", "center", "dd", "details", "div", "dl", "dt",
        "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header",
        "hr", "html", "iframe", "img", "li", "link", "main", "nav", "ol", "p", "picture", "pre", "script", "section",
        "source", "style", "summary", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul", "video"
    };

    /// <summary>Counts leading whitespace in columns (tabs advance to the next multiple of four).</summary>
    public static int MeasureIndent(ReadOnlySpan<byte> line, out int length)
    {
        var columns = 0;
        length = 0;
        while (length < line.Length && IsSpace(line[length]))
        {
            columns += line[length] == (byte)'\t' ? 4 - columns % 4 : 1;
            length++;
        }
        return columns;
    }

    public static bool IsSpace(byte value) => value is (byte)' ' or (byte)'\t';

    /// <summary>An opening fence is three or more ` or ~. A backtick fence cannot have backticks in its label ("```inline```" is text).</summary>
    public static bool IsFenceOpen(ReadOnlySpan<byte> line, out byte marker, out int length)
    {
        marker = line.IsEmpty ? (byte)0 : line[0];
        length = 0;
        if (marker is not ((byte)'`' or (byte)'~')) return false;
        while (length < line.Length && line[length] == marker) length++;
        return length >= 3 && (marker == (byte)'~' || line[length..].IndexOf((byte)'`') < 0);
    }

    /// <summary>A closing fence uses the opening character, is at least as long, and carries no label.</summary>
    public static bool IsFenceClose(ReadOnlySpan<byte> line, byte marker, int openLength)
    {
        var length = 0;
        while (length < line.Length && line[length] == marker) length++;
        return length >= openLength && line[length..].IndexOfAnyExcept((byte)' ', (byte)'\t') < 0;
    }

    public static int HeadingLevel(ReadOnlySpan<byte> line)
    {
        var level = 0;
        while (level < line.Length && line[level] == (byte)'#') level++;
        return level is >= 1 and <= 6 && level < line.Length && line[level] == (byte)' ' ? level : 0;
    }

    /// <summary>Heading level of a "====" or "----" underline, or 0.</summary>
    public static int SetextLevel(ReadOnlySpan<byte> line)
    {
        if (line.IsEmpty) return 0;
        if (line.IndexOfAnyExcept((byte)'=') < 0) return 1;
        return line.Length >= 2 && line.IndexOfAnyExcept((byte)'-') < 0 ? 2 : 0;
    }

    public static bool IsRule(ReadOnlySpan<byte> line)
    {
        if (line.Length < 3 || line[0] is not ((byte)'-' or (byte)'*' or (byte)'_')) return false;
        var count = 0;
        foreach (var value in line)
        {
            if (value == line[0]) count++;
            else if (!IsSpace(value)) return false;
        }
        return count >= 3;
    }

    /// <summary>
    /// Recognizes "- ", "* ", "+ ", "1. " and "1) ". <paramref name="contentOffset"/> is the number of columns from
    /// the marker to the item's text, which decides what later lines belong to the item.
    /// </summary>
    public static bool IsListMarker(ReadOnlySpan<byte> line, out MarkdownKind kind, out int contentOffset, out bool canInterruptParagraph)
    {
        kind = MarkdownKind.Bullet;
        contentOffset = 0;
        canInterruptParagraph = false;
        if (line.IsEmpty) return false;

        var marker = 0;
        if (line[0] is (byte)'-' or (byte)'*' or (byte)'+') marker = 1;
        else
        {
            while (marker < line.Length && marker < 9 && line[marker] is >= (byte)'0' and <= (byte)'9') marker++;
            if (marker == 0 || marker >= line.Length || line[marker] is not ((byte)'.' or (byte)')')) return false;
            marker++;
            kind = MarkdownKind.Numbered;
        }

        if (marker == line.Length)
        {
            contentOffset = marker + 1;
            return true;
        }
        if (!IsSpace(line[marker])) return false;

        var gap = MeasureIndent(line[marker..], out var gapLength);
        contentOffset = marker + (gap > 4 ? 1 : gap);
        // As in CommonMark, "...the year\n1985. It was" is prose: only a list starting at 1 may interrupt a paragraph.
        canInterruptParagraph = kind == MarkdownKind.Bullet || (marker == 2 && line[0] == (byte)'1');

        var content = line[(marker + gapLength)..];
        if (kind == MarkdownKind.Bullet && content.Length >= 4 && content[0] == (byte)'[' &&
            content[1] is (byte)' ' or (byte)'x' or (byte)'X' && content[2] == (byte)']' && IsSpace(content[3]))
            kind = MarkdownKind.Task;
        return true;
    }

    /// <summary>True when the line has a column separator: a pipe that is neither escaped nor inside a code span.</summary>
    public static bool HasPipe(ReadOnlySpan<byte> line)
    {
        if (line.IndexOf((byte)'|') < 0) return false;
        var escaped = false;
        var inCode = false;
        foreach (var value in line)
        {
            if (escaped) { escaped = false; continue; }
            if (value == (byte)'\\') escaped = true;
            else if (value == (byte)'`') inCode = !inCode;
            else if (value == (byte)'|' && !inCode) return true;
        }
        return false;
    }

    public static bool IsTableDelimiter(ReadOnlySpan<byte> line) =>
        line.IndexOf((byte)'|') >= 0 && line.IndexOfAnyExcept("|-: \t"u8) < 0 &&
        MarkdownTableParser.IsDelimiterRow(System.Text.Encoding.UTF8.GetString(line));

    public static bool IsHtmlBlock(ReadOnlySpan<byte> line)
    {
        if (line.Length < 2 || line[0] != (byte)'<') return false;
        if (line[1] == (byte)'!') return true;
        var start = line[1] == (byte)'/' ? 2 : 1;
        var end = start;
        while (end < line.Length && end - start < 12 && char.IsAsciiLetterOrDigit((char)line[end])) end++;
        return end > start && MarkdownHtml.IsBlockTag(System.Text.Encoding.ASCII.GetString(line[start..end]));
    }

    /// <summary>"[label]: destination" definitions stay on their own line.</summary>
    public static bool IsLinkDefinition(ReadOnlySpan<byte> line)
    {
        if (line.Length < 4 || line[0] != (byte)'[') return false;
        var close = line.IndexOf("]:"u8);
        return close > 1 && close == line.IndexOf((byte)']');
    }

    /// <summary>
    /// Counts the lines of a YAML front matter block ("---", "key: value", ..., "---") at the start of a file, or 0.
    /// Requiring a key and a closing line keeps a document that merely opens with a rule intact.
    /// </summary>
    public static int FrontMatterLines(ReadOnlySpan<byte> start)
    {
        if (start.Length > 64 * 1024) start = start[..(64 * 1024)];
        var lines = 0;
        while (!start.IsEmpty)
        {
            var newline = start.IndexOf((byte)'\n');
            var line = (newline < 0 ? start : start[..newline]).TrimEnd(" \t\r"u8);
            lines++;
            if (lines == 1)
            {
                if (!line.SequenceEqual("---"u8)) return 0;
            }
            else if (lines == 2)
            {
                if (line.IsEmpty || !char.IsAsciiLetter((char)line[0]) || line.IndexOf((byte)':') < 0) return 0;
            }
            else if (line.SequenceEqual("---"u8) || line.SequenceEqual("..."u8)) return lines;
            if (newline < 0) return 0;
            start = start[(newline + 1)..];
        }
        return 0;
    }
}
