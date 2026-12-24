using System.Windows;
using System.Windows.Media;
using LumenMarkdown.Core;

namespace LumenMarkdown;

/// <summary>Shared column metrics for one Markdown table, so every row renders with identical column widths.</summary>
internal sealed record TableLayout(int Start, int End, double[] Natural, double[] Minimum, MarkdownColumnAlignment[] Alignments)
{
    public int ColumnCount => Natural.Length;
}

/// <summary>Measures tables lazily (on first render of any row) and caches the result per document source.</summary>
internal sealed class TableLayoutCache(MarkdownDocumentSource source, Func<int, MarkdownLine> readLine)
{
    public const double CellHorizontalPadding = 24;
    public const double CellFontSize = 14;
    // Measured on the UI thread: the first rows, plus a few spread over the rest of a very long table.
    private const int LeadingRows = 1000;
    private const int SampledRows = 24;
    private const double MaxMinimumColumnWidth = 220;
    private static readonly GlyphWidths Regular = new("Segoe UI Variable Text, Segoe UI", FontWeights.Normal);
    private static readonly GlyphWidths SemiBold = new("Segoe UI Variable Text, Segoe UI", FontWeights.SemiBold);
    private static readonly GlyphWidths Mono = new("Cascadia Mono, Consolas", FontWeights.Normal);
    private readonly List<TableLayout> _tables = [];

    public TableLayout Get(int lineIndex)
    {
        foreach (var table in _tables)
            if (lineIndex >= table.Start && lineIndex <= table.End) return table;

        // Only the index is consulted here; reading the text of every row froze the window on long tables.
        var start = lineIndex;
        while (start > 0 && source.KindAt(start) != MarkdownKind.TableHeader &&
               source.KindAt(start - 1) is MarkdownKind.Table or MarkdownKind.TableDelimiter or MarkdownKind.TableHeader)
            start--;
        var end = start;
        while (end + 1 < source.Count && source.KindAt(end + 1) is MarkdownKind.Table or MarkdownKind.TableDelimiter)
            end++;

        var layout = Measure(start, end);
        _tables.Add(layout);
        return layout;
    }

    private static IEnumerable<int> RowsToMeasure(int start, int end)
    {
        var leadingEnd = Math.Min(end, start + LeadingRows);
        for (var index = start; index <= leadingEnd; index++) yield return index;
        var remaining = end - leadingEnd;
        var samples = Math.Min(remaining, SampledRows);
        for (var i = 1; i <= samples; i++) yield return leadingEnd + (int)((long)remaining * i / samples);
    }

    private TableLayout Measure(int start, int end)
    {
        var natural = new List<double>();
        var minimum = new List<double>();
        MarkdownColumnAlignment[] alignments = [];
        foreach (var index in RowsToMeasure(start, end))
        {
            var line = readLine(index);
            if (line.Kind == MarkdownKind.TableDelimiter)
            {
                alignments = MarkdownTableParser.GetAlignments(line.Text);
                continue;
            }

            var font = line.Kind == MarkdownKind.TableHeader ? SemiBold : Regular;
            var cells = MarkdownTableParser.ParseRow(line.Text);
            // The header defines the column count; body rows are padded or truncated to match.
            var columns = natural.Count == 0 ? cells.Length : natural.Count;
            for (var i = 0; i < columns; i++)
            {
                if (i >= natural.Count) { natural.Add(0); minimum.Add(0); }
                if (i >= cells.Length) continue;
                var text = MarkdownInlines.PlainText(cells[i], source.References);
                var code = cells[i].Contains('`');
                double total = 0, word = 0, longestWord = 0;
                foreach (var ch in text)
                {
                    if (ch == '\n')
                    {
                        natural[i] = Math.Max(natural[i], total);
                        total = word = 0;
                        continue;
                    }
                    var width = code ? Math.Max(font.Of(ch), Mono.Of(ch)) : font.Of(ch);
                    total += width;
                    word = ch == ' ' ? 0 : word + width;
                    longestWord = Math.Max(longestWord, word);
                }
                natural[i] = Math.Max(natural[i], total);
                minimum[i] = Math.Max(minimum[i], Math.Min(longestWord, MaxMinimumColumnWidth));
            }
        }

        // Padding plus a little slack for rounding.
        var slack = CellHorizontalPadding + 6;
        var naturalWidths = natural.Select(width => Math.Ceiling(Math.Max(width, 24) + slack)).ToArray();
        var minimumWidths = minimum.Select(width => Math.Ceiling(Math.Max(width, 24) + slack)).ToArray();
        return new TableLayout(start, end, naturalWidths, minimumWidths, alignments);
    }

    /// <summary>Character widths from the font itself: close enough to size columns, and far cheaper than formatting each cell.</summary>
    private sealed class GlyphWidths
    {
        private readonly GlyphTypeface? _glyphs;
        private readonly Dictionary<char, double> _widths = [];

        public GlyphWidths(string families, FontWeight weight)
        {
            foreach (var family in families.Split(','))
            {
                var typeface = new Typeface(new FontFamily(family.Trim()), FontStyles.Normal, weight, FontStretches.Normal);
                if (typeface.TryGetGlyphTypeface(out _glyphs)) break;
            }
        }

        public double Of(char value)
        {
            if (_widths.TryGetValue(value, out var width)) return width;
            // Characters the font lacks (CJK, emoji) come from a fallback font and are about one em wide.
            width = _glyphs is not null && _glyphs.CharacterToGlyphMap.TryGetValue(value, out var glyph)
                ? _glyphs.AdvanceWidths[glyph] * CellFontSize
                : CellFontSize;
            _widths[value] = width;
            return width;
        }
    }
}
