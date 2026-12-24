namespace LumenMarkdown.Core;

/// <summary>What a block looks like to the reader. Search, selection and copying all count characters in this text.</summary>
public static class MarkdownDisplay
{
    /// <summary>The block's Markdown without the syntax that marks it as a heading, list item or quote.</summary>
    public static string Content(MarkdownLine line)
    {
        var text = line.Text.TrimStart();
        return line.Kind switch
        {
            >= MarkdownKind.Heading1 and <= MarkdownKind.Heading6 => MarkdownNavigation.HeadingText(line),
            MarkdownKind.Quote => text.TrimStart('>', ' '),
            MarkdownKind.Bullet => text.Length > 1 ? text[1..].TrimStart() : string.Empty,
            MarkdownKind.Task => text[(text.IndexOf(']') + 1)..].TrimStart(),
            MarkdownKind.Numbered => text[NumberLength(text)..].TrimStart(),
            MarkdownKind.Code or MarkdownKind.IndentedCode => line.Text,
            _ => text
        };
    }

    /// <summary>The visible text. Table cells are separated by '\n', which never occurs within a cell.</summary>
    public static string Text(MarkdownLine line, IReadOnlyDictionary<string, string>? references)
    {
        switch (line.Kind)
        {
            case MarkdownKind.Blank or MarkdownKind.Rule or MarkdownKind.Hidden or MarkdownKind.TableDelimiter or
                MarkdownKind.CodeFence or MarkdownKind.CodeFenceEnd:
                return string.Empty;
            case MarkdownKind.Code or MarkdownKind.IndentedCode:
                return line.Text;
            case MarkdownKind.Table or MarkdownKind.TableHeader:
                return string.Join('\n', MarkdownTableParser.ParseRow(line.Text).Select(cell => MarkdownInlines.PlainText(cell, references).Replace('\n', ' ')));
            default:
                return MarkdownInlines.PlainText(Content(line), references);
        }
    }

    public static bool IsCompletedTask(MarkdownLine line)
    {
        var box = line.Text.IndexOf('[') + 1;
        return line.Kind == MarkdownKind.Task && box > 0 && box < line.Text.Length && line.Text[box] is 'x' or 'X';
    }

    /// <summary>"12." or "12)" of a numbered item.</summary>
    public static string Number(MarkdownLine line)
    {
        var text = line.Text.TrimStart();
        return text[..NumberLength(text)];
    }

    private static int NumberLength(string text) => text.AsSpan().IndexOfAny('.', ')') + 1;

    /// <summary>Marker placed before a list item when several blocks are copied together.</summary>
    internal static string CopyPrefix(MarkdownLine line)
    {
        var marker = line.Kind switch
        {
            MarkdownKind.Bullet => "- ",
            MarkdownKind.Task => IsCompletedTask(line) ? "- [x] " : "- [ ] ",
            MarkdownKind.Numbered => Number(line) + " ",
            _ => string.Empty
        };
        return marker.Length == 0 ? marker : new string(' ', Math.Max(0, line.ListIndent - 1)) + marker;
    }
}
