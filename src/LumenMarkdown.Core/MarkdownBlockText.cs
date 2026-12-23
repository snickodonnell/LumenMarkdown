using System.Text;

namespace LumenMarkdown.Core;

internal static class MarkdownBlockText
{
    public static string Decode(BlockDescriptor block, ReadOnlySpan<byte> bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        if (block.Kind is MarkdownKind.Code or MarkdownKind.IndentedCode) return Unindent(text, block.Strip);
        return block.MultiLine ? JoinLines(text, block.Kind == MarkdownKind.Quote) : text;
    }

    /// <summary>Joins wrapped lines with spaces. Two trailing spaces or a trailing backslash keep a line break.</summary>
    private static string JoinLines(string text, bool quote)
    {
        var result = new StringBuilder(text.Length);
        var first = true;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan(range).TrimEnd('\r');
            if (!first)
            {
                line = line.TrimStart(" \t");
                if (quote) line = line.TrimStart("> \t");
            }
            first = false;

            var trimmed = line.TrimEnd(" \t");
            var hardBreak = line.Length - trimmed.Length >= 2;
            var slashes = trimmed.Length - trimmed.TrimEnd('\\').Length;
            if (slashes % 2 == 1)
            {
                trimmed = trimmed[..^1];
                hardBreak = true;
            }
            result.Append(trimmed).Append(hardBreak ? '\n' : ' ');
        }
        result.Length--;
        return result.ToString();
    }

    private static string Unindent(string text, int columns)
    {
        if (text.Contains('\t'))
        {
            var expanded = new StringBuilder(text.Length + 16);
            foreach (var ch in text)
            {
                if (ch == '\t') expanded.Append(' ', 4 - expanded.Length % 4);
                else expanded.Append(ch);
            }
            text = expanded.ToString();
        }
        var remove = 0;
        while (remove < columns && remove < text.Length && text[remove] == ' ') remove++;
        return text[remove..];
    }
}
