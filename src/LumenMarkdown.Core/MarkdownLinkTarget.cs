using System.Text;

namespace LumenMarkdown.Core;

/// <summary>Reads link destinations: "(url "title")" after a label, and "[label]: url "title"" definitions.</summary>
internal static class MarkdownLinkTarget
{
    /// <param name="open">Position of the opening parenthesis.</param>
    public static bool TryReadInline(string text, int open, int end, out string target, out int next)
    {
        target = string.Empty;
        next = open;
        var i = SkipSpace(text, open + 1, end);
        if (i < end && TryReadDestination(text, ref i, end, out target))
        {
            i = SkipTitle(text, SkipSpace(text, i, end), end);
            if (i < end && text[i] == ')')
            {
                next = i + 1;
                return true;
            }
        }

        // "(my file.md)" isn't strictly valid, but the intent is clear: use everything up to the matching parenthesis.
        var depth = 0;
        for (i = open; i < end; i++)
        {
            if (text[i] == '\\') i++;
            else if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0)
            {
                target = Unescape(text.AsSpan(open + 1, i - open - 1).Trim());
                next = i + 1;
                return true;
            }
        }
        return false;
    }

    /// <summary>Footnotes ("[^1]: text") and prose such as "[Note]: read this first" are not definitions.</summary>
    public static bool TryReadDefinition(string line, out string label, out string target)
    {
        label = target = string.Empty;
        line = line.Trim();
        if (line.Length < 5 || line[0] != '[' || line[1] == '^') return false;
        var close = line.IndexOf("]:", StringComparison.Ordinal);
        if (close < 2 || line.IndexOf('[', 1, close - 1) >= 0) return false;
        var i = SkipSpace(line, close + 2, line.Length);
        if (i >= line.Length || !TryReadDestination(line, ref i, line.Length, out target)) return false;
        if (SkipTitle(line, SkipSpace(line, i, line.Length), line.Length) < line.Length) return false;
        label = NormalizeLabel(line[1..close]);
        return label.Length > 0;
    }

    /// <summary>Labels ignore case and differences in spacing.</summary>
    public static string NormalizeLabel(string label) =>
        string.Join(' ', label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static bool TryReadDestination(string text, ref int i, int end, out string target)
    {
        target = string.Empty;
        var start = i;
        if (text[i] == '<')
        {
            var close = text.IndexOf('>', i);
            if (close < 0 || close >= end) return false;
            target = Unescape(text.AsSpan(i + 1, close - i - 1));
            i = close + 1;
            return true;
        }

        var depth = 0;
        for (; i < end && !char.IsWhiteSpace(text[i]); i++)
        {
            if (text[i] == '\\' && i + 1 < end) i++;
            else if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth < 0) break;
        }
        target = Unescape(text.AsSpan(start, i - start));
        return true;
    }

    private static int SkipSpace(string text, int i, int end)
    {
        while (i < end && char.IsWhiteSpace(text[i])) i++;
        return i;
    }

    private static int SkipTitle(string text, int i, int end)
    {
        if (i >= end || text[i] is not ('"' or '\'' or '(')) return i;
        var quote = text[i] == '(' ? ')' : text[i];
        for (var close = i + 1; close < end; close++)
        {
            if (text[close] == '\\') close++;
            else if (text[close] == quote) return SkipSpace(text, close + 1, end);
        }
        return i;
    }

    private static string Unescape(ReadOnlySpan<char> text)
    {
        if (text.IndexOfAny('\\', '&') < 0) return text.ToString();
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            // Windows paths use '\' too, so only escapes that matter in a destination are undone.
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '(' or ')' or '<' or '>' or '_' or '*' or '[' or ']' or '#') continue;
            result.Append(text[i]);
        }
        return System.Net.WebUtility.HtmlDecode(result.ToString());
    }
}
