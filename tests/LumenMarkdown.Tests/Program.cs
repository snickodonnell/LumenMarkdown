using System.Diagnostics;
using System.Text;
using LumenMarkdown.Core;

var failures = new List<string>();
void Check(bool condition, string name, object? actual = null) { if (!condition) failures.Add(actual is null ? name : $"{name} (was {actual})"); }

// Compares the displayed blocks of a document with "Kind" or "Kind:text" expectations.
void Blocks(string name, string markdown, params string[] expected)
{
    foreach (var newline in new[] { "\n", "\r\n" })
    {
        using var source = MarkdownDocumentSource.FromText(markdown.Replace("\n", newline));
        var actual = Enumerable.Range(0, source.Count).Select(source.GetLine).ToArray();
        var matches = actual.Length == expected.Length && actual.Zip(expected).All(pair =>
            pair.Second.Split(':', 2) is var parts && pair.First.Kind.ToString() == parts[0] && (parts.Length == 1 || pair.First.Text == parts[1]));
        if (!matches) failures.Add($"{name}{(newline.Length == 2 ? " (CRLF)" : "")}: got [{string.Join(" | ", actual.Select(line => $"{line.Kind}:{line.Text}"))}]");
    }
}

// Single lines
Blocks("headings", "# One\n### Three", "Heading1", "Heading3");
Blocks("heading needs a space", "#hashtag", "Paragraph");
Blocks("task, numbered, rule", "- [x] done\n42. item\n\n---", "Task", "Numbered", "Blank", "Rule");
Blocks("spaced rules are not bullets", "* * *\n- - -\n___", "Rule", "Rule", "Rule");
Blocks("indented code", "    code\n\n\tby tab", "IndentedCode:code", "Blank", "IndentedCode:by tab");
Blocks("whitespace-only line is blank", "      ", "Blank");
Blocks("empty document", "", "Blank");

// Fences
Blocks("fence", "```csharp\n# not a heading\n    indented\n\n```\nafter", "CodeFence", "Code:# not a heading", "Code:    indented", "Code", "CodeFenceEnd", "Paragraph:after");
Blocks("longer fence contains shorter one", "````md\n```js\nx\n```\n````\n# After", "CodeFence", "Code:```js", "Code:x", "Code:```", "CodeFenceEnd", "Heading1");
Blocks("tilde fence contains backticks", "~~~\n```\nx\n~~~\n# After", "CodeFence", "Code:```", "Code:x", "CodeFenceEnd", "Heading1");
Blocks("closing fence has no label", "```\n```js\n```\n# After", "CodeFence", "Code:```js", "CodeFenceEnd", "Heading1");
Blocks("inline triple backticks", "```inline``` text\n\n# After", "Paragraph", "Blank", "Heading1");

// Paragraphs
Blocks("wrapped paragraph", "one **two\nthree** four\n  five\n\nnext", "Paragraph:one **two three** four five", "Blank", "Paragraph:next");
Blocks("hard breaks", "a  \nb\\\nc", "Paragraph:a\nb\nc");
Blocks("blocks end a paragraph", "text\n# H\ntext\n- b\n\ntext\n> q\n\ntext\n```\nx\n```", "Paragraph:text", "Heading1", "Paragraph:text", "Bullet", "Blank",
    "Paragraph:text", "Quote", "Blank", "Paragraph:text", "CodeFence", "Code", "CodeFenceEnd");
Blocks("indented line continues a paragraph", "text\n      more", "Paragraph:text more");
Blocks("a number does not start a list mid-paragraph", "in the year\n1985. It was", "Paragraph:in the year 1985. It was");
Blocks("underlined headings", "A title\n===\n\nSub\n---\ntext", "Heading1:A title", "Blank", "Heading2:Sub", "Paragraph:text");
Blocks("HTML lines and link definitions stay separate", "<details>\n<summary>x</summary>\n\n[a]: http://a\n[b]: http://b", "Paragraph", "Paragraph", "Blank", "Hidden", "Hidden");
Blocks("front matter", "---\ntitle: x\ntags: y\n---\n# H", "CodeFence", "Code:title: x", "Code:tags: y", "CodeFenceEnd", "Heading1");
Blocks("opening rule is not front matter", "---\nplain text\n\n# H", "Rule", "Paragraph", "Blank", "Heading1");

// Lists
Blocks("wrapped item", "- one\n  two\nthree\n- four", "Bullet:- one two three", "Bullet:- four");
Blocks("nested items", "- a\n    - b\n    2. c", "Bullet", "Bullet", "Numbered");
Blocks("parenthesis numbers", "1) a\n2) b", "Numbered", "Numbered");
Blocks("item paragraph is not code", "1. First\n\n    More\n\n2. Second", "Numbered", "Blank", "Paragraph", "Blank", "Numbered");
Blocks("code inside an item", "- a\n\n      code\n\nout", "Bullet", "Blank", "IndentedCode:code", "Blank", "Paragraph:out");
Blocks("fence inside an item", "1. a\n\n   ```\n   x\n     y\n   ```\n2. b", "Numbered", "Blank", "CodeFence", "Code:x", "Code:  y", "CodeFenceEnd", "Numbered");
using (var list = MarkdownDocumentSource.FromText("- a\n  - b\n\n    more b\n\nout"))
    Check(new[] { 0, 1, 3, 5 }.Select(index => list.GetLine(index).ListIndent).SequenceEqual([1, 3, 3, 0]), "list indentation follows the item");

// Quotes
Blocks("wrapped quote", "> a\n> b\nlazy", "Quote:> a b lazy");
Blocks("quote structure", "> [!NOTE]\n> text\n> more\n> - item\n>\n> last", "Quote:> [!NOTE]", "Quote:> text more", "Quote:> - item", "Quote:>", "Quote:> last");
Blocks("quoted code keeps its lines", "> ```\n> a\n> b\n> ```\n> text", "Quote", "Quote:> a", "Quote:> b", "Quote", "Quote:> text");

// Tables
Blocks("table", "| A | B |\n| --- | ---: |\n| 1 | 2 |\n\nend", "TableHeader", "TableDelimiter", "Table", "Blank", "Paragraph");
Blocks("table without outer pipes", "A | B\n-|-\n1 | 2", "TableHeader", "TableDelimiter", "Table");
Blocks("short dashes", "|A|B|\n|--|:-:|\n|1|2|", "TableHeader", "TableDelimiter", "Table");
Blocks("single column", "| A |\n| --- |\n| 1 |", "TableHeader", "TableDelimiter", "Table");
Blocks("prose with a pipe", "this | that\nand more", "Paragraph:this | that and more");
Blocks("prose with a pipe inside a paragraph", "one\ntwo | three\nfour", "Paragraph:one two | three four");
Blocks("table directly after a paragraph", "text\n| A |\n|---|\n| 1 |", "Paragraph:text", "TableHeader", "TableDelimiter", "Table");
Blocks("long first cell", $"| A | B |\n| --- | --- |\n| {new string('x', 300)} | y |\n| c | d |", "TableHeader", "TableDelimiter", "Table", "Table");
Blocks("very wide table", $"|{string.Concat(Enumerable.Repeat(" name |", 90))}\n|{string.Concat(Enumerable.Repeat("--|", 90))}\n| x |", "TableHeader", "TableDelimiter", "Table");

// Links never start programs
foreach (var (path, action) in new[]
         {
             (@"C:\a\b.md", LinkedFileAction.OpenInReader), (@"C:\a\B.MARKDOWN", LinkedFileAction.OpenInReader),
             (@"C:\a\b.pdf", LinkedFileAction.OpenWithDefaultApp), (@"C:\a\b.png", LinkedFileAction.OpenWithDefaultApp),
             (@"C:\a\b.exe", LinkedFileAction.RevealOnly), (@"C:\a\b.cmd", LinkedFileAction.RevealOnly), (@"C:\a\b.pdf.lnk", LinkedFileAction.RevealOnly),
             (@"C:\a\b.html", LinkedFileAction.RevealOnly), (@"C:\a\b.docm", LinkedFileAction.RevealOnly), (@"C:\a\LICENSE", LinkedFileAction.RevealOnly)
         })
    Check(MarkdownLinkPolicy.ActionFor(path) == action, $"link action for {path}");
Check(MarkdownLinkPolicy.NeedsNetworkConsent(@"C:\a.md", @"\\server\share\b.md"), "network link from a local file asks first");
Check(MarkdownLinkPolicy.NeedsNetworkConsent(@"\\one\share\a.md", @"\\two\share\b.md"), "link to another server asks first");
Check(!MarkdownLinkPolicy.NeedsNetworkConsent(@"\\one\share\a.md", @"\\one\share\docs\b.md"), "link within the same share");
Check(!MarkdownLinkPolicy.NeedsNetworkConsent(@"C:\a.md", @"D:\b.md"), "local link");

Check(MarkdownTableParser.ParseRow("| one \\| two | `a|b` |").SequenceEqual(["one | two", "`a|b`"]), "table escaped and code pipes");
Check(MarkdownTableParser.GetAlignments("| :--- | ---: | :---: |").SequenceEqual([
    MarkdownColumnAlignment.Left, MarkdownColumnAlignment.Right, MarkdownColumnAlignment.Center]), "table alignments");
Check(MarkdownNavigation.HeadingText(new MarkdownLine(MarkdownKind.Heading2, "## Fast reader ##")) == "Fast reader", "heading display text");
Check(MarkdownNavigation.HeadingText(new MarkdownLine(MarkdownKind.Heading2, "## Learn C#")) == "Learn C#", "heading keeps trailing hash in text");
Check(MarkdownInlines.PlainText("**Bold** [link](https://x.y) `code` snake_case \\| ~~old~~") == "Bold link code snake_case | old",
    "table cell plain text");
Check(MarkdownTableLayout.ResolveColumnWidths([50, 80], [30, 40], 500).SequenceEqual([50d, 80d]), "compact table keeps natural widths");
var shared = MarkdownTableLayout.ResolveColumnWidths([100, 900], [60, 100], 500);
Check(shared.Sum() <= 500 && shared[0] >= 60 && shared[1] > shared[0], "wide table shares available space");
Check(MarkdownTableLayout.ResolveColumnWidths([400, 400], [300, 300], 500).SequenceEqual([300d, 300d]), "overflowing table keeps minimum widths");
Check(MarkdownNavigation.HeadingSlug("Fast & Friendly Reader!") == "fast--friendly-reader", "heading anchor slug");
var slugs = MarkdownNavigation.UniqueSlugs(["Setup", "Foo - Bar", "Setup", "Setup 1", "Setup"]);
Check(slugs is ["setup", "foo---bar", "setup-1", "setup-1-1", "setup-2"], "repeated headings are numbered", string.Join(",", slugs));
Check(MarkdownNavigation.FindHeading(slugs, "setup-2") == 4 && MarkdownNavigation.FindHeading(slugs, "Foo-Bar") == 1 && MarkdownNavigation.FindHeading(slugs, "none") == -1, "heading lookup, exact and loose");

// Inline formatting, written as a compact tree.
var references = new Dictionary<string, string> { ["DOCS"] = "https://d.example/a" };
foreach (var (markdown, expected) in new[]
{
    ("**[bold link](a.md)**", "<b><a=a.md>bold link</></>"),
    ("[**bold** `code`](a.md)", "<a=a.md><b>bold</> <code>code</></>"),
    ("***both***", "<i><b>both</></>"),
    ("**a *b* c**", "<b>a <i>b</> c</>"),
    ("*a **b** c*", "<i>a <b>b</> c</>"),
    ("~~old **x**~~ ~single~", "<s>old <b>x</></> ~single~"),
    ("snake_case_name and __init__", "snake_case_name and <b>init</>"),
    ("2 * 3 * 4 and a*b", "2 * 3 * 4 and a*b"),
    ("[wiki](https://en.example/Foo_(bar)) x", "<a=https://en.example/Foo_(bar)>wiki</> x"),
    ("[t](a.md \"title (x)\")", "<a=a.md>t</>"),
    ("[t](<my file.md>) [u](my file.md)", "<a=my file.md>t</> <a=my file.md>u</>"),
    ("[![Build](b.svg)](https://ci.example)", "<a=https://ci.example><img=b.svg>Build</></>"),
    ("[Docs] and [the docs][docs] and [x][nope]", "<a=https://d.example/a>Docs</> and <a=https://d.example/a>the docs</> and [x][nope]"),
    ("see https://x.example/a_b_c. (www.y.example)", "see <a=https://x.example/a_b_c>https://x.example/a_b_c</>. (<a=https://www.y.example>www.y.example</>)"),
    ("<https://x.example> <me@x.example>", "<a=https://x.example>https://x.example</> <a=mailto:me@x.example>me@x.example</>"),
    ("a<br>b<br/>c", "a\nb\nc"),
    ("&copy; &amp; &nope; AT&T", "© & &nope; AT&T"),
    ("a <!-- hidden --> b", "a  b"),
    ("<b>x</b> <kbd>Ctrl</kbd> List<T> <a href=\"q.md\">q</a>", "<b>x</> <code>Ctrl</> List<T> <a=q.md>q</>"),
    ("`a **b**` \\*c\\* `` ` ``", "<code>a **b**</> *c* <code>`</>"),
    ("**unclosed and `tick", "**unclosed and `tick"),
    ("[a](b", "[a](b"), ("![", "!["), ("<", "<"), ("&", "&"), ("\\", "\\"), ("**", "**"), ("[]()", "<a=></>")
})
{
    var actual = Show(MarkdownInlines.Parse(markdown, references));
    Check(actual == expected, $"inline {markdown}", actual);
}

static string Show(IEnumerable<InlineNode> nodes) => string.Concat(nodes.Select(node => node.Kind switch
{
    InlineKind.Text => node.Text + Show(node.Children),
    InlineKind.Code => $"<code>{node.Text}</>",
    InlineKind.Bold => $"<b>{Show(node.Children)}</>",
    InlineKind.Italic => $"<i>{Show(node.Children)}</>",
    InlineKind.Strikethrough => $"<s>{Show(node.Children)}</>",
    InlineKind.Image => $"<img={node.Target}>{node.Text}</>",
    _ => $"<a={node.Target}>{Show(node.Children)}</>"
}));

// Hostile input must neither fail nor take noticeable time.
var hostileTimer = Stopwatch.StartNew();
foreach (var piece in new[] { "*", "_a", "[", "![", "**a", "`", "<", "&", "[a](", "*a_", "``a`", "<b>", "~~" })
    _ = MarkdownInlines.Parse(string.Concat(Enumerable.Repeat(piece, 30_000 / piece.Length)), references);
Check(hostileTimer.Elapsed < TimeSpan.FromSeconds(5), "pathological inline input", hostileTimer.ElapsedMilliseconds);

using (var linked = MarkdownDocumentSource.FromText("Intro\n\n[Docs]: https://d.example \"T\"\n[^1]: note\n[Note]: read this first\n<!-- a\nb -->\nEnd\n"))
{
    Check(linked.References.Count == 1 && linked.References["DOCS"] == "https://d.example", "link definitions", linked.References.Count);
    Check(linked.KindAt(2) == MarkdownKind.Hidden && linked.DisplayText(2).Length == 0, "definitions are hidden");
    Check(Enumerable.Range(0, linked.Count).Count(i => linked.KindAt(i) == MarkdownKind.Hidden) == 3, "comments are hidden");
    Check(linked.DisplayText(linked.Count - 1) == "End" && linked.BlockAtLine(7) == linked.Count - 1 && linked.LineAt(linked.Count - 1) == 7, "source line of a block", linked.LineAt(linked.Count - 1));
}

using (var copyable = MarkdownDocumentSource.FromText("# Title\n\nSome **bold** text\n\n- one\n- [x] two\n\n| A | B |\n| - | - |\n| 1 | `2` |\n"))
{
    var everything = MarkdownSelection.Copy(copyable, default, new TextPosition(copyable.Count, 0));
    Check(everything == "Title\r\n\r\nSome bold text\r\n\r\n- one\r\n- [x] two\r\n\r\nA\tB\r\n1\t2", "copy everything", everything);
    Check(MarkdownSelection.Copy(copyable, new TextPosition(2, 5), new TextPosition(2, 9)) == "bold", "copy part of a block");
}
Check(MarkdownSelection.WordAt("one two_3, x", 5) == (4, 9), "word bounds");
Check(MarkdownNavigation.HeadingSlug("Café déjà vu") == "café-déjà-vu", "unicode heading anchor slug");

var temp = Path.Combine(Path.GetTempPath(), $"lumen-{Guid.NewGuid():N}.md");
var tempCopy = temp + ".copy.md";
var tableTemp = temp + ".table.md";
var rawTextTemp = temp + ".raw.md";
var utf16Temp = temp + ".utf16.md";
try
{
    const string rawMarkdown = "# Raw title\r\n\r\n| **Name** | [Link](https://example.com) |\r\n| --- | --- |\r\n| `code` | value |\r\n";
    await File.WriteAllTextAsync(rawTextTemp, rawMarkdown, new UTF8Encoding(false));
    Check(await MarkdownFileOperations.ReadAllTextAsync(rawTextTemp) == rawMarkdown, "raw Markdown clipboard source fidelity");

    await File.WriteAllTextAsync(tableTemp, "Name | Value\n--- | ---:\nAlpha | **42**\n\nThis | remains prose\n");
    using (var tableSource = await MarkdownDocumentSource.OpenAsync(tableTemp))
    {
        Check(tableSource.GetLine(0).Kind == MarkdownKind.TableHeader, "table header metadata");
        Check(tableSource.GetLine(1).Kind == MarkdownKind.TableDelimiter, "table delimiter metadata");
        Check(tableSource.GetLine(2).Kind == MarkdownKind.Table, "table body metadata");
        Check(tableSource.GetLine(4).Kind == MarkdownKind.Paragraph, "standalone pipe remains paragraph");
        await using var concurrentWriter = new FileStream(tableTemp, FileMode.Open, FileAccess.Write,
            FileShare.None);
        Check(concurrentWriter.CanWrite, "open document permits exclusive writer");
        await concurrentWriter.DisposeAsync();
        var replacement = tableTemp + ".replacement";
        await File.WriteAllTextAsync(replacement, "Updated | Value\n--- | ---\nYes | 2\n");
        File.Move(replacement, tableTemp, overwrite: true);
        Check(File.ReadAllText(tableTemp).StartsWith("Updated | Value"), "open document permits atomic replacement");
    }

    await File.WriteAllTextAsync(utf16Temp, "# Café\r\n\r\nwrapped\r\ntext\r\n", Encoding.Unicode);
    using (var utf16 = await MarkdownDocumentSource.OpenAsync(utf16Temp))
        Check(utf16.LineCount == 4 && utf16.GetLine(0).Text == "# Café" && utf16.GetLine(2).Text == "wrapped text", "UTF-16 document");

    // Windows-1252 files show their accents; a UTF-8 file with one damaged byte stays UTF-8.
    var ansi = "# Caf\u00E9\r\n\r\nPrice \u20AC5 \u201Cquoted\u201D na\u00EFve"u8.ToArray();
    ansi = Encoding.Convert(Encoding.UTF8, CodePagesEncodingProvider.Instance.GetEncoding(1252)!, ansi);
    await File.WriteAllBytesAsync(utf16Temp, ansi);
    using (var legacy = await MarkdownDocumentSource.OpenAsync(utf16Temp))
        Check(legacy.GetLine(0).Text == "# Café" && legacy.GetLine(2).Text == "Price €5 “quoted” naïve" && legacy.SizeBytes == ansi.Length, "Windows-1252 document", legacy.GetLine(2).Text);
    Check((await MarkdownFileOperations.ReadAllTextAsync(utf16Temp)).StartsWith("# Café"), "raw copy of a Windows-1252 document");
    await File.WriteAllBytesAsync(utf16Temp, [.. "Café naïve "u8, 0xE9, .. " end"u8]);
    using (var damaged = await MarkdownDocumentSource.OpenAsync(utf16Temp))
        Check(damaged.GetLine(0).Text == "Café naïve \uFFFD end", "damaged UTF-8 document", damaged.GetLine(0).Text);
    Check((await MarkdownFileOperations.ReadAllTextAsync(utf16Temp)).StartsWith("Café naïve"), "raw copy of a damaged UTF-8 document");

    // A line longer than the 1 MB read buffer must survive intact.
    await File.WriteAllTextAsync(utf16Temp, $"# Start\n{new string('x', 3_000_000)}\n# End", new UTF8Encoding(true));
    using (var longLine = await MarkdownDocumentSource.OpenAsync(utf16Temp))
        Check(longLine.Count == 3 && longLine.GetLine(0).Text == "# Start" && longLine.GetLine(1).Text.Length == 3_000_000 && longLine.GetLine(2).Text == "# End", "line longer than the read buffer");

    const int lineCount = 1_000_000;
    await using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false), 1024 * 1024))
        for (var i = 0; i < lineCount; i++) await writer.WriteLineAsync(i % 100 == 0 ? $"## Heading {i}" : $"Line {i}: **fast** markdown content for indexing.");

    var timer = Stopwatch.StartNew();
    using var source = await MarkdownDocumentSource.OpenAsync(temp);
    timer.Stop();
    Check(source.LineCount == lineCount, "large file line count");
    Check(source.Count == lineCount / 100 * 2, "each section is a heading and one paragraph");
    Check(source.GetLine(0).Kind == MarkdownKind.Heading2, "first indexed line");
    Check(source.GetLine(source.Count - 1).Text is var lastText && lastText.StartsWith($"Line {lineCount - 99}:") && lastText.Contains($"Line {lineCount - 1}:"), "random block access");
    Check(timer.Elapsed < TimeSpan.FromSeconds(15), "large file indexing under 15s");
    Console.WriteLine($"Indexed {source.SizeBytes / 1_048_576d:0.0} MB / {source.Count:N0} lines in {timer.ElapsedMilliseconds:N0} ms");

    var scrollTimer = Stopwatch.StartNew();
    for (var i = 0; i < source.Count; i++) _ = source.GetLine(i);
    scrollTimer.Stop();
    Check(scrollTimer.Elapsed < TimeSpan.FromSeconds(10), "sustained scrolling read under 10s");
    Check(source.CachedLineCount <= 2048, "scroll cache line bound");
    Check(source.CachedTextCharacters <= 4 * 1024 * 1024, "scroll cache memory bound");
    Console.WriteLine($"Read {source.Count:N0} blocks in {scrollTimer.ElapsedMilliseconds:N0} ms; cache {source.CachedLineCount:N0} lines / {source.CachedTextCharacters * 2 / 1_048_576d:0.00} MB UTF-16 text");

    await MarkdownFileOperations.CopyAsync(temp, tempCopy);
    Check(new FileInfo(tempCopy).Length == new FileInfo(temp).Length, "Save As byte length");
    using var copied = await MarkdownDocumentSource.OpenAsync(tempCopy);
    Check(copied.LineCount == lineCount, "Save As copied document line count");
}
finally
{
    try { File.Delete(temp); } catch { }
    try { File.Delete(tempCopy); } catch { }
    try { File.Delete(tableTemp); } catch { }
    try { File.Delete(rawTextTemp); } catch { }
    try { File.Delete(utf16Temp); } catch { }
}

if (failures.Count > 0)
{
    Console.Error.WriteLine("FAILED:\n  " + string.Join("\n  ", failures));
    return 1;
}
Console.WriteLine("All Lumen Markdown tests passed.");
return 0;
