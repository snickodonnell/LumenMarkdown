using System.Net;

namespace LumenMarkdown.Core;

/// <summary>The small part of HTML that shows up in Markdown files. Unknown tags, such as "List&lt;T&gt;", are left as text.</summary>
internal static class MarkdownHtml
{
    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "br", "center", "dd", "details", "div", "dl", "dt",
        "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header",
        "hr", "html", "iframe", "img", "li", "link", "main", "nav", "ol", "p", "picture", "pre", "script", "section",
        "source", "style", "summary", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul", "video"
    };

    private static readonly Dictionary<string, InlineKind?> InlineTags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = InlineKind.Link, ["b"] = InlineKind.Bold, ["strong"] = InlineKind.Bold, ["i"] = InlineKind.Italic,
        ["em"] = InlineKind.Italic, ["s"] = InlineKind.Strikethrough, ["del"] = InlineKind.Strikethrough,
        ["code"] = InlineKind.Code, ["kbd"] = InlineKind.Code, ["samp"] = InlineKind.Code, ["tt"] = InlineKind.Code,
        ["u"] = null, ["ins"] = null, ["sub"] = null, ["sup"] = null, ["span"] = null, ["small"] = null, ["mark"] = null,
        ["font"] = null, ["abbr"] = null, ["cite"] = null, ["q"] = null, ["var"] = null, ["wbr"] = null, ["time"] = null
    };

    public static bool IsBlockTag(string name) => BlockTags.Contains(name);

    /// <summary>How the content of a tag is styled, or null when the tag only groups it.</summary>
    public static InlineKind? KindOf(string name) => InlineTags.GetValueOrDefault(name);

    /// <param name="inner">Everything between the angle brackets.</param>
    public static bool TryReadTag(string inner, out HtmlTag tag)
    {
        var closing = inner.StartsWith('/');
        var start = closing ? 1 : 0;
        var end = start;
        while (end < inner.Length && char.IsAsciiLetterOrDigit(inner[end])) end++;
        var name = inner[start..end].ToLowerInvariant();
        tag = new HtmlTag(name, closing, inner[end..]);
        return name.Length > 0 && (end == inner.Length || char.IsWhiteSpace(inner[end]) || inner[end] == '/') &&
               (BlockTags.Contains(name) || InlineTags.ContainsKey(name));
    }
}

internal readonly record struct HtmlTag(string Name, bool IsClosing, string Attributes)
{
    /// <summary>Value of an attribute, or an empty string.</summary>
    public string Attribute(string name)
    {
        var text = Attributes;
        for (var i = 0; (i = text.IndexOf(name, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += name.Length)
        {
            if (i == 0 || !char.IsWhiteSpace(text[i - 1])) continue;
            var rest = text.AsSpan(i + name.Length).TrimStart();
            if (rest.IsEmpty || rest[0] != '=') continue;
            rest = rest[1..].TrimStart();
            if (rest.IsEmpty) return string.Empty;
            var quoted = rest[0] is '"' or '\'';
            var end = quoted ? rest[1..].IndexOf(rest[0]) : rest.IndexOfAny(" \t/");
            var value = quoted ? (end < 0 ? rest[1..] : rest.Slice(1, end)) : (end < 0 ? rest : rest[..end]);
            return WebUtility.HtmlDecode(value.ToString()).Trim();
        }
        return string.Empty;
    }
}
