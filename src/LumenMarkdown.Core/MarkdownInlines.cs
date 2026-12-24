using System.Buffers;
using System.Net;
using System.Text;

namespace LumenMarkdown.Core;

public enum InlineKind : byte { Text, Code, Bold, Italic, Strikethrough, Link, Image }

/// <param name="Text">Literal text, code, or an image's description. May contain '\n' for a line break.</param>
/// <param name="Target">Destination of a link or image.</param>
public sealed record InlineNode(InlineKind Kind, string Text, string Target, IReadOnlyList<InlineNode> Children)
{
    public static InlineNode Literal(string text) => new(InlineKind.Text, text, string.Empty, []);
}

/// <summary>Parses the formatting inside a block: emphasis, code, links, images, entities and simple HTML.</summary>
public static class MarkdownInlines
{
    // Emphasis matching is quadratic at worst, so an enormous single line is shown as it was written.
    private const int MaxParsedLength = 32 * 1024;
    private static readonly SearchValues<char> Syntax = SearchValues.Create("\\`*_~[!<&");

    /// <param name="references">Destinations of "[label]: url" definitions.</param>
    public static IReadOnlyList<InlineNode> Parse(string text, IReadOnlyDictionary<string, string>? references = null)
    {
        if (text.Length == 0) return [];
        if (text.Length > MaxParsedLength || (text.AsSpan().IndexOfAny(Syntax) < 0 &&
            !text.Contains("://", StringComparison.Ordinal) && !text.Contains("www.", StringComparison.OrdinalIgnoreCase)))
            return [InlineNode.Literal(text)];
        return new Parser(text, references).Parse(0, text.Length, insideLink: false);
    }

    /// <summary>The text a reader sees, without any formatting syntax.</summary>
    public static string PlainText(string text, IReadOnlyDictionary<string, string>? references = null)
    {
        if (text.Length > MaxParsedLength || text.AsSpan().IndexOfAny(Syntax) < 0) return text;
        var result = new StringBuilder(text.Length);
        AppendPlainText(Parse(text, references), result);
        return result.ToString();
    }

    private static void AppendPlainText(IReadOnlyList<InlineNode> nodes, StringBuilder result)
    {
        foreach (var node in nodes)
        {
            result.Append(node.Text);
            AppendPlainText(node.Children, result);
        }
    }

    public static bool IsEscapable(char value) => char.IsAscii(value) && (char.IsPunctuation(value) || char.IsSymbol(value));

    private sealed class Parser
    {
        private readonly string _text;
        private readonly IReadOnlyDictionary<string, string>? _references;
        private readonly Dictionary<int, (int ContentEnd, int End)> _codeSpans = [];
        private readonly Dictionary<int, int> _brackets = [];

        public Parser(string text, IReadOnlyDictionary<string, string>? references)
        {
            _text = text;
            _references = references;
            FindCodeSpansAndBrackets();
        }

        /// <summary>Code spans hide brackets, so both are paired in one pass before anything else is interpreted.</summary>
        private void FindCodeSpansAndBrackets()
        {
            var open = new Stack<int>();
            for (var i = 0; i < _text.Length; i++)
            {
                switch (_text[i])
                {
                    case '\\':
                        i++;
                        break;
                    case '`':
                        var length = RunLength(i, _text.Length);
                        var close = i + length;
                        while (close < _text.Length)
                        {
                            close = _text.IndexOf('`', close);
                            if (close < 0) break;
                            var closeLength = RunLength(close, _text.Length);
                            if (closeLength == length) break;
                            close += closeLength;
                        }
                        if (close >= 0 && close < _text.Length)
                        {
                            _codeSpans[i] = (close, close + length);
                            i = close;
                        }
                        i += length - 1;
                        break;
                    case '[':
                        open.Push(i);
                        break;
                    case ']' when open.Count > 0:
                        _brackets[open.Pop()] = i;
                        break;
                }
            }
        }

        public IReadOnlyList<InlineNode> Parse(int start, int end, bool insideLink)
        {
            var items = new List<Item>();
            var plain = new StringBuilder();
            void Add(InlineNode node)
            {
                Flush();
                items.Add(new Item(node));
            }
            void Flush()
            {
                if (plain.Length == 0) return;
                items.Add(new Item(InlineNode.Literal(plain.ToString())));
                plain.Clear();
            }

            var i = start;
            while (i < end)
            {
                var ch = _text[i];
                InlineNode? node;
                int next;
                switch (ch)
                {
                    case '\\' when i + 1 < end && IsEscapable(_text[i + 1]):
                        plain.Append(_text[i + 1]);
                        i += 2;
                        continue;
                    case '`':
                        var length = RunLength(i, end);
                        if (_codeSpans.TryGetValue(i, out var span) && span.End <= end)
                        {
                            Add(new InlineNode(InlineKind.Code, CodeText(_text[(i + length)..span.ContentEnd]), string.Empty, []));
                            i = span.End;
                        }
                        else
                        {
                            plain.Append('`', length);
                            i += length;
                        }
                        continue;
                    case '[' or '!' when TryLink(i, end, insideLink, out node, out next):
                        Add(node!);
                        i = next;
                        continue;
                    case '<' when TryHtml(i, end, insideLink, plain, out node, out next):
                        if (node is not null) Add(node);
                        i = next;
                        continue;
                    case '&' when TryEntity(i, end, plain, out next):
                        i = next;
                        continue;
                    case 'h' or 'H' or 'w' or 'W' when !insideLink && TryBareLink(i, end, out node, out next):
                        Add(node!);
                        i = next;
                        continue;
                    case '*' or '_' or '~':
                        var run = RunLength(i, end);
                        if (ch != '~' || run == 2)
                        {
                            Flush();
                            items.Add(Delimiter(i, run));
                        }
                        else plain.Append(ch, run);
                        i += run;
                        continue;
                }
                plain.Append(ch);
                i++;
            }
            Flush();
            MatchEmphasis(items);
            return ToNodes(items, 0, items.Count);
        }

        private int RunLength(int start, int end)
        {
            var i = start + 1;
            while (i < end && _text[i] == _text[start]) i++;
            return i - start;
        }

        private static string CodeText(string content)
        {
            content = content.Replace('\n', ' ');
            return content.Length > 2 && content[0] == ' ' && content[^1] == ' ' && content.AsSpan().Trim(' ').Length > 0
                ? content[1..^1]
                : content;
        }

        private bool TryLink(int start, int end, bool insideLink, out InlineNode? node, out int next)
        {
            node = null;
            next = start;
            var image = _text[start] == '!';
            var open = image ? start + 1 : start;
            if (open >= end || _text[open] != '[' || !_brackets.TryGetValue(open, out var close) || close >= end) return false;

            var label = _text[(open + 1)..close];
            if (close + 1 < end && _text[close + 1] == '(' && MarkdownLinkTarget.TryReadInline(_text, close + 1, end, out var target, out next)) { }
            else if (!TryReference(label, close, end, out target, out next)) return false;

            if (image)
            {
                var description = PlainText(label, _references).Replace('\n', ' ');
                node = new InlineNode(InlineKind.Image, description.Length > 0 ? description : target, target, []);
                return true;
            }
            var children = Parse(open + 1, close, insideLink: true);
            if (children.Count == 0) children = [InlineNode.Literal(target)];
            // A link can't contain another link; the inner one is shown as its text.
            node = new InlineNode(insideLink ? InlineKind.Text : InlineKind.Link, string.Empty, target, children);
            return true;
        }

        private bool TryReference(string label, int close, int end, out string target, out int next)
        {
            target = string.Empty;
            next = close + 1;
            if (_references is null || _references.Count == 0) return false;
            if (next < end && _text[next] == '[' && _brackets.TryGetValue(next, out var referenceClose) && referenceClose < end)
            {
                if (referenceClose > next + 1) label = _text[(next + 1)..referenceClose];
                next = referenceClose + 1;
            }
            return _references.TryGetValue(MarkdownLinkTarget.NormalizeLabel(label), out target!);
        }

        private bool TryEntity(int start, int end, StringBuilder plain, out int next)
        {
            next = start;
            var semicolon = _text.IndexOf(';', start, Math.Min(end - start, 34));
            if (semicolon < 0) return false;
            var entity = _text[start..(semicolon + 1)];
            var decoded = WebUtility.HtmlDecode(entity);
            if (decoded == entity) return false;
            plain.Append(decoded);
            next = semicolon + 1;
            return true;
        }

        private bool TryHtml(int start, int end, bool insideLink, StringBuilder plain, out InlineNode? node, out int next)
        {
            node = null;
            next = start;
            if (string.CompareOrdinal(_text, start, "<!--", 0, 4) == 0)
            {
                var commentEnd = _text.IndexOf("-->", start + 4, StringComparison.Ordinal);
                if (commentEnd < 0 || commentEnd + 3 > end) return false;
                next = commentEnd + 3;
                return true;
            }

            var close = _text.IndexOf('>', start + 1);
            if (close < 0 || close >= end) return false;
            var inner = _text[(start + 1)..close];
            next = close + 1;
            if (!inner.Any(char.IsWhiteSpace))
            {
                var isUrl = HasWebScheme(inner) || inner.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
                if (isUrl || (inner.IndexOf('@') is > 0 and var at && inner.IndexOf('.', at) > at + 1 && inner.IndexOfAny(['/', '"', '=']) < 0))
                {
                    node = LinkTo(inner, isUrl ? inner : "mailto:" + inner, insideLink);
                    return true;
                }
            }

            if (!MarkdownHtml.TryReadTag(inner, out var tag)) return false;
            if (tag.Name == "br")
            {
                plain.Append('\n');
                return true;
            }
            if (tag.Name == "img")
            {
                var source = tag.Attribute("src");
                var description = tag.Attribute("alt");
                if (source.Length > 0) node = new InlineNode(InlineKind.Image, description.Length > 0 ? description : source, source, []);
                return true;
            }
            if (tag.IsClosing || MarkdownHtml.KindOf(tag.Name) is not { } kind) return true; // Unstyled tags disappear; their text stays.

            var closing = $"</{tag.Name}>";
            var contentEnd = _text.IndexOf(closing, next, end - next, StringComparison.OrdinalIgnoreCase);
            var href = kind == InlineKind.Link ? tag.Attribute("href") : string.Empty;
            if (contentEnd < 0 || (kind == InlineKind.Link && (href.Length == 0 || insideLink))) return true;
            var children = Parse(next, contentEnd, insideLink || kind == InlineKind.Link);
            if (kind == InlineKind.Code)
            {
                var code = new StringBuilder();
                AppendPlainText(children, code);
                node = new InlineNode(InlineKind.Code, code.ToString(), string.Empty, []);
            }
            else node = new InlineNode(kind, string.Empty, href, children);
            next = contentEnd + closing.Length;
            return true;
        }

        private static bool HasWebScheme(string text) =>
            text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        private static InlineNode LinkTo(string label, string target, bool insideLink) =>
            insideLink ? InlineNode.Literal(label) : new InlineNode(InlineKind.Link, string.Empty, target, [InlineNode.Literal(label)]);

        private bool TryBareLink(int start, int end, out InlineNode? node, out int next)
        {
            node = null;
            next = start;
            if (start > 0 && (char.IsLetterOrDigit(_text[start - 1]) || _text[start - 1] is '/' or '.' or '_' or '-')) return false;
            var rest = _text.AsSpan(start, end - start);
            var prefix = rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
                : rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7
                : rest.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? 4 : 0;
            if (prefix == 0) return false;

            var length = prefix;
            while (length < rest.Length && !char.IsWhiteSpace(rest[length]) && rest[length] is not ('<' or '>' or '"' or '`' or '|')) length++;
            // Punctuation that ends the sentence, or closes a surrounding parenthesis, isn't part of the address.
            while (length > prefix)
            {
                var last = rest[length - 1];
                var unbalanced = last == ')' && rest[..length].Count(')') > rest[..length].Count('(');
                if (!unbalanced && last is not ('.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*' or '_' or '~' or ']')) break;
                length--;
            }
            if (length == prefix) return false;
            var url = rest[..length].ToString();
            node = LinkTo(url, prefix == 4 ? "https://" + url : url, insideLink: false);
            next = start + length;
            return true;
        }

        // Emphasis follows CommonMark's delimiter rules, so "***both***", "**a *b* c**" and snake_case all work.
        private sealed class Item(InlineNode? node)
        {
            public InlineNode? Node { get; } = node;
            public char Marker { get; init; }
            public int Count { get; set; }
            public int Original { get; init; }
            public bool CanOpen { get; init; }
            public bool CanClose { get; init; }
        }

        private Item Delimiter(int start, int length)
        {
            var before = start > 0 ? _text[start - 1] : ' ';
            var after = start + length < _text.Length ? _text[start + length] : ' ';
            bool IsMark(char value) => char.IsPunctuation(value) || char.IsSymbol(value);
            var opens = !char.IsWhiteSpace(after) && (!IsMark(after) || char.IsWhiteSpace(before) || IsMark(before));
            var closes = !char.IsWhiteSpace(before) && (!IsMark(before) || char.IsWhiteSpace(after) || IsMark(after));
            var underscore = _text[start] == '_';
            return new Item(null)
            {
                Marker = _text[start], Count = length, Original = length,
                CanOpen = opens && (!underscore || !closes || IsMark(before)),
                CanClose = closes && (!underscore || !opens || IsMark(after))
            };
        }

        private static void MatchEmphasis(List<Item> items)
        {
            var current = 0;
            while (current < items.Count)
            {
                var closer = items[current];
                var opener = closer.CanClose && closer.Count > 0 ? FindOpener(items, current) : -1;
                if (opener < 0)
                {
                    current++;
                    continue;
                }

                var opening = items[opener];
                var used = opening.Count >= 2 && closer.Count >= 2 ? 2 : 1;
                var kind = closer.Marker == '~' ? InlineKind.Strikethrough : used == 2 ? InlineKind.Bold : InlineKind.Italic;
                var node = new InlineNode(kind, string.Empty, string.Empty, ToNodes(items, opener + 1, current));
                items.RemoveRange(opener + 1, current - opener - 1);
                items.Insert(opener + 1, new Item(node));
                current = opener + 2;
                opening.Count -= used;
                closer.Count -= used;
                if (closer.Count == 0) items.RemoveAt(current);
                if (opening.Count == 0)
                {
                    items.RemoveAt(opener);
                    current--;
                }
            }
        }

        private static int FindOpener(List<Item> items, int closerIndex)
        {
            var closer = items[closerIndex];
            for (var i = closerIndex - 1; i >= 0; i--)
            {
                var item = items[i];
                if (item.Marker != closer.Marker || !item.CanOpen || item.Count == 0) continue;
                var ambiguous = (item.CanClose || closer.CanOpen) && (item.Original + closer.Original) % 3 == 0 &&
                                (item.Original % 3 != 0 || closer.Original % 3 != 0);
                if (!ambiguous) return i;
            }
            return -1;
        }

        private static List<InlineNode> ToNodes(List<Item> items, int start, int end)
        {
            var nodes = new List<InlineNode>(end - start);
            for (var i = start; i < end; i++)
            {
                var node = items[i].Node ?? InlineNode.Literal(new string(items[i].Marker, items[i].Count));
                if (node is { Kind: InlineKind.Text, Children.Count: 0 } && nodes.Count > 0 && nodes[^1] is { Kind: InlineKind.Text, Children.Count: 0 } previous)
                    nodes[^1] = InlineNode.Literal(previous.Text + node.Text);
                else nodes.Add(node);
            }
            return nodes;
        }
    }
}
