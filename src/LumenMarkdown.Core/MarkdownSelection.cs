using System.Text;

namespace LumenMarkdown.Core;

/// <summary>A place in a document: a block, and a character within its <see cref="MarkdownDisplay.Text"/>.</summary>
public readonly record struct TextPosition(int Block, int Offset) : IComparable<TextPosition>
{
    public int CompareTo(TextPosition other) => Block != other.Block ? Block.CompareTo(other.Block) : Offset.CompareTo(other.Offset);
}

public static class MarkdownSelection
{
    /// <summary>Text between two positions as it should reach the clipboard: tabs between cells, markers on list items.</summary>
    public static string Copy(MarkdownDocumentSource source, TextPosition start, TextPosition end)
    {
        var result = new StringBuilder();
        var first = true;
        for (var index = Math.Max(0, start.Block); index <= Math.Min(end.Block, source.Count - 1); index++)
        {
            if (source.KindAt(index) is MarkdownKind.Hidden or MarkdownKind.TableDelimiter or MarkdownKind.CodeFence or MarkdownKind.CodeFenceEnd) continue;
            var line = source.GetLine(index);
            var text = MarkdownDisplay.Text(line, source.References);
            var from = index == start.Block ? Math.Clamp(start.Offset, 0, text.Length) : 0;
            var to = index == end.Block ? Math.Clamp(end.Offset, from, text.Length) : text.Length;
            if (index == end.Block && to == 0 && start.Block != end.Block) break;
            if (!first) result.Append("\r\n");
            first = false;
            if (from == 0 && start.Block != end.Block) result.Append(MarkdownDisplay.CopyPrefix(line));
            result.Append(line.Kind is MarkdownKind.Table or MarkdownKind.TableHeader
                ? text[from..to].Replace('\n', '\t')
                : text[from..to].Replace("\n", "\r\n"));
        }
        return result.ToString();
    }

    /// <summary>Bounds of the word at an offset, for double-click selection.</summary>
    public static (int Start, int End) WordAt(string text, int offset)
    {
        if (text.Length == 0) return (0, 0);
        offset = Math.Clamp(offset, 0, text.Length - 1);
        static int Class(char ch) => char.IsLetterOrDigit(ch) || ch == '_' ? 0 : char.IsWhiteSpace(ch) ? 1 : 2;
        var kind = Class(text[offset]);
        int start = offset, end = offset + 1;
        while (start > 0 && Class(text[start - 1]) == kind) start--;
        while (end < text.Length && Class(text[end]) == kind) end++;
        return (start, end);
    }
}
