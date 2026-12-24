using System.Text;

namespace LumenMarkdown.Core;

public static class MarkdownNavigation
{
    /// <summary>A heading's Markdown without its '#' markers.</summary>
    public static string HeadingText(MarkdownLine line)
    {
        if (line.Kind is not (>= MarkdownKind.Heading1 and <= MarkdownKind.Heading6)) return line.Text;
        var level = (int)line.Kind - (int)MarkdownKind.Heading1 + 1;
        var text = line.Text.TrimStart();
        // Underlined headings have no '#' prefix to remove.
        if (text.Length <= level || text[level] != ' ' || text.AsSpan(0, level).IndexOfAnyExcept('#') >= 0) return text.Trim();
        text = text[(level + 1)..].Trim();
        // An optional closing sequence of '#' only counts when separated by a space ("## C#" keeps its '#').
        var closing = text.TrimEnd('#');
        if (closing.Length == 0) return string.Empty;
        return closing.Length < text.Length && closing[^1] == ' ' ? closing.TrimEnd() : text;
    }

    /// <summary>GitHub's anchor for a heading: punctuation is dropped and every space becomes a dash, so "A &amp; B" is "a--b".</summary>
    public static string HeadingSlug(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_' ||
                char.GetUnicodeCategory(character) is System.Globalization.UnicodeCategory.NonSpacingMark) result.Append(character);
            else if (char.IsWhiteSpace(character)) result.Append('-');
        }
        return result.ToString();
    }

    /// <summary>Anchors for a document's headings in order. Repeats get "-1", "-2" and so on, as on GitHub.</summary>
    public static string[] UniqueSlugs(IEnumerable<string> headings)
    {
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        return headings.Select(heading =>
        {
            var slug = HeadingSlug(heading);
            var unique = slug;
            if (used.TryGetValue(slug, out var count))
            {
                do unique = $"{slug}-{++count}"; while (used.ContainsKey(unique));
                used[slug] = count;
            }
            used.TryAdd(unique, 0);
            return unique;
        }).ToArray();
    }

    /// <summary>Finds the heading a link fragment means, or -1. Other tools build anchors slightly differently, so near matches count.</summary>
    public static int FindHeading(IReadOnlyList<string> slugs, string fragment)
    {
        var wanted = Uri.UnescapeDataString(fragment).Trim().ToLowerInvariant();
        for (var i = 0; i < slugs.Count; i++)
            if (slugs[i] == wanted) return i;
        wanted = Loosen(HeadingSlug(wanted));
        if (wanted.Length == 0) return -1;
        for (var i = 0; i < slugs.Count; i++)
            if (Loosen(slugs[i]) == wanted) return i;
        return -1;
    }

    private static string Loosen(string slug) => string.Join('-', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
}
