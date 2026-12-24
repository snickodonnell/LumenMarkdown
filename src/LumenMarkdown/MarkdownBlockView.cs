using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LumenMarkdown.Core;

namespace LumenMarkdown;

public sealed class MarkdownBlockView : Border
{
    /// <summary>Maximum width of the reading column (text, headings, lists, quotes).</summary>
    private const double ReadingColumnWidth = 920;
    /// <summary>Left/right margin of the block border; block padding adds the rest of the 34px content gutter.</summary>
    private const double BlockMargin = 12;
    private const double ContentGutter = 34;
    /// <summary>Space reserved for a bullet or number, so wrapped and follow-on text lines up with the item's text.</summary>
    private const double ListMarkerWidth = 24;

    private readonly SelectionVisual _selectionVisual = new();
    private readonly List<TextPart> _parts = [];
    private DocumentLineItem? _item;
    private DocumentTab? _owner;
    private Run? _currentMatch;
    private bool _hasImages;

    public MarkdownBlockView()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        AddVisualChild(_selectionVisual);
        DataContextChanged += (_, args) =>
        {
            _item = args.NewValue as DocumentLineItem;
            Subscribe(_item?.Owner);
            if (_item is not null) Render(_item);
        };
        Unloaded += (_, _) => Subscribe(null);
        Loaded += (_, _) => Subscribe(_item?.Owner);
    }

    internal DocumentLineItem? Item => _item;

    protected override int VisualChildrenCount => base.VisualChildrenCount + 1;
    protected override Visual GetVisualChild(int index) => index < base.VisualChildrenCount ? base.GetVisualChild(index) : _selectionVisual;

    private void Subscribe(DocumentTab? owner)
    {
        if (ReferenceEquals(owner, _owner)) return;
        if (_owner is not null) _owner.PropertyChanged -= Owner_PropertyChanged;
        _owner = owner;
        if (_owner is not null) _owner.PropertyChanged += Owner_PropertyChanged;
    }

    private void Owner_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_item is null) return;
        switch (e.PropertyName)
        {
            case nameof(DocumentTab.SearchQuery):
                Render(_item);
                break;
            case nameof(DocumentTab.CurrentMatch):
                if (_currentMatch is not null || _item.Owner.CurrentMatch?.Block == _item.Index) Render(_item);
                break;
            case nameof(DocumentTab.Selection):
                DrawSelection();
                break;
            case nameof(DocumentTab.ViewportWidth):
                if (_hasImages || _item.Kind is MarkdownKind.Table or MarkdownKind.TableHeader) Render(_item);
                else ApplyColumnWidth(_item);
                break;
        }
    }

    private static bool IsFullWidth(MarkdownKind kind) => kind is MarkdownKind.Code or MarkdownKind.IndentedCode
        or MarkdownKind.CodeFence or MarkdownKind.CodeFenceEnd or MarkdownKind.Table or MarkdownKind.TableHeader
        or MarkdownKind.TableDelimiter;

    /// <summary>
    /// Text blocks get an explicit width so they wrap to the window and line up on the same left edge
    /// regardless of how wide other content (tables, long code lines) makes the scrollable area.
    /// </summary>
    private void ApplyColumnWidth(DocumentLineItem item)
    {
        if (IsFullWidth(item.Kind)) return;
        var viewport = item.Owner.ViewportWidth;
        if (viewport > 0)
        {
            MaxWidth = double.PositiveInfinity;
            Width = Math.Clamp(viewport - BlockMargin * 2, 160, ReadingColumnWidth);
        }
        else
        {
            Width = double.NaN;
            MaxWidth = ReadingColumnWidth;
        }
    }

    private void Render(DocumentLineItem item)
    {
        var line = item.ReadLine();
        _parts.Clear();
        _currentMatch = null;
        _hasImages = false;
        Width = double.NaN;
        MaxWidth = double.PositiveInfinity;
        HorizontalAlignment = HorizontalAlignment.Left;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(0);
        Padding = new Thickness(ContentGutter - BlockMargin, 2, ContentGutter - BlockMargin, 2);
        Margin = new Thickness(BlockMargin, 0, BlockMargin, 0);
        ApplyColumnWidth(item);

        var current = item.Owner.CurrentMatch is { } match && match.Block == item.Index ? match.Offset : -1;
        var matches = string.IsNullOrWhiteSpace(item.Owner.SearchQuery)
            ? BlockMatches.None
            : BlockMatches.Find(MarkdownDisplay.Text(line, item.Source.References), item.Owner.SearchQuery, current);
        var renderer = new InlineRenderer(item.Owner, item.Source.References, matches);

        switch (line.Kind)
        {
            case MarkdownKind.Blank:
                Child = new Border { Height = 10 };
                break;
            case MarkdownKind.Rule:
                var rule = new Border { Height = 1, Margin = new Thickness(0, 12, 0, 12) };
                rule.SetResourceReference(BackgroundProperty, "SubtleBrush");
                Child = rule;
                break;
            case MarkdownKind.TableDelimiter or MarkdownKind.Hidden:
                Padding = new Thickness(0);
                Margin = new Thickness(0);
                Child = null;
                break;
            case MarkdownKind.Table or MarkdownKind.TableHeader:
                RenderTable(item, line, renderer);
                break;
            case MarkdownKind.Code or MarkdownKind.IndentedCode or MarkdownKind.CodeFence or MarkdownKind.CodeFenceEnd:
                RenderCode(item, line, renderer);
                break;
            default:
                RenderText(item, line, renderer);
                break;
        }
        _currentMatch = renderer.CurrentMatch;
        DrawSelection();
    }

    private void RenderText(DocumentLineItem item, MarkdownLine line, InlineRenderer renderer)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24, FontSize = 15, Cursor = Cursors.IBeam };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        string? marker = null;

        switch (line.Kind)
        {
            case >= MarkdownKind.Heading1 and <= MarkdownKind.Heading6:
                var level = (int)line.Kind - (int)MarkdownKind.Heading1 + 1;
                text.FontSize = level switch { 1 => 30, 2 => 25, 3 => 21, 4 => 18, _ => 16 };
                text.FontWeight = FontWeights.SemiBold;
                text.LineHeight = text.FontSize + 9;
                Margin = new Thickness(BlockMargin, level <= 2 ? 18 : 10, BlockMargin, 3);
                break;
            case MarkdownKind.Quote:
                BorderThickness = new Thickness(3, 0, 0, 0);
                SetResourceReference(BorderBrushProperty, "AccentBrush");
                Padding = new Thickness(ContentGutter - BlockMargin - 3, 5, 22, 5);
                text.FontStyle = FontStyles.Italic;
                text.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                break;
            case MarkdownKind.Bullet:
                marker = line.ListIndent > 1 ? "◦" : "•";
                break;
            case MarkdownKind.Numbered:
                marker = MarkdownDisplay.Number(line);
                break;
            case MarkdownKind.Task:
                var completed = MarkdownDisplay.IsCompletedTask(line);
                marker = completed ? "☑" : "☐";
                if (completed) { text.TextDecorations = TextDecorations.Strikethrough; text.Opacity = 0.65; }
                break;
        }

        var listOffset = line.ListIndent > 0 ? ListTextOffset(line.ListIndent) : 0;
        var part = new TextPart(text, 0);
        _parts.Add(part);
        var columnWidth = double.IsNaN(Width) ? ReadingColumnWidth : Width;
        _hasImages = renderer.Render(part, MarkdownDisplay.Content(line), Math.Max(80, columnWidth - (ContentGutter - BlockMargin) * 2 - listOffset));

        if (marker is not null) ShowListItem(marker, text, line.ListIndent);
        else if (_parts[0].End == 0 && !_hasImages)
        {
            // Nothing but tags, such as a lone "</details>": keep a little spacing rather than an empty line.
            Child = new Border { Height = line.Kind == MarkdownKind.Quote ? 10 : 4 };
            Padding = new Thickness(0);
        }
        else
        {
            if (listOffset > 0 && line.Kind == MarkdownKind.Paragraph) Padding = new Thickness(ContentGutter - BlockMargin + listOffset, 2, 22, 2);
            Child = text;
        }
    }

    private void ShowListItem(string marker, TextBlock text, int listIndent)
    {
        var markerText = new TextBlock
        {
            Text = marker, FontSize = text.FontSize, LineHeight = text.LineHeight, Opacity = text.Opacity,
            MinWidth = ListMarkerWidth, Padding = new Thickness(0, 0, 6, 0)
        };
        markerText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        DockPanel.SetDock(markerText, Dock.Left);
        var row = new DockPanel();
        row.Children.Add(markerText);
        row.Children.Add(text);
        Padding = new Thickness(ContentGutter - BlockMargin + ListTextOffset(listIndent) - ListMarkerWidth, 2, 22, 2);
        Child = row;
    }

    /// <summary>Distance from the reading column's edge to the text of a list item.</summary>
    private static double ListTextOffset(int listIndent) => 16 + Math.Clamp(listIndent - 1, 0, 24) * 6 + ListMarkerWidth;

    private void RenderCode(DocumentLineItem item, MarkdownLine line, InlineRenderer renderer)
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        SetResourceReference(BackgroundProperty, "CodeBrush");
        var left = ContentGutter + (line.ListIndent > 0 ? ListTextOffset(line.ListIndent) : 0);
        Margin = new Thickness(left, 0, ContentGutter, 0);
        var text = new TextBlock { FontFamily = InlineRenderer.MonoFont, TextWrapping = TextWrapping.NoWrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        switch (line.Kind)
        {
            case MarkdownKind.CodeFence:
                Padding = new Thickness(16, 5, 16, 3);
                Margin = new Thickness(left, 7, ContentGutter, 0);
                CornerRadius = new CornerRadius(5, 5, 0, 0);
                text.FontSize = 11;
                text.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                var language = line.Text.Trim().TrimStart('`', '~').Trim();
                text.Inlines.Add(new Run((language.Length == 0 ? "code" : language == "---" ? "front matter" : language) + "    "));
                var copy = new Hyperlink(new Run("Copy")) { ToolTip = "Copy this code block", TextDecorations = null };
                copy.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
                copy.Click += (_, _) => item.Owner.RequestCodeCopy(item.Index);
                text.Inlines.Add(copy);
                break;
            case MarkdownKind.CodeFenceEnd:
                // The closing fence just finishes the block with a little breathing room.
                Padding = new Thickness(0);
                Margin = new Thickness(left, 0, ContentGutter, 7);
                CornerRadius = new CornerRadius(0, 0, 5, 5);
                Child = new Border { Height = 8 };
                return;
            default:
                Padding = new Thickness(16, 0, 16, 0);
                text.FontSize = 13;
                text.LineHeight = 20;
                text.MinHeight = 20;
                text.Cursor = Cursors.IBeam;
                var part = new TextPart(text, 0);
                _parts.Add(part);
                renderer.RenderPlain(part, line.Text);
                break;
        }
        Child = text;
    }

    private void RenderTable(DocumentLineItem item, MarkdownLine line, InlineRenderer renderer)
    {
        var layout = item.Owner.GetTableLayout(item.Index);
        var header = line.Kind == MarkdownKind.TableHeader;
        var cells = MarkdownTableParser.ParseRow(line.Text);
        var columnCount = layout?.ColumnCount ?? cells.Length;
        if (columnCount == 0) columnCount = 1;

        var available = item.Owner.ViewportWidth > 0 ? item.Owner.ViewportWidth - ContentGutter * 2 - 2 : 900;
        var widths = layout is null
            ? Enumerable.Repeat(Math.Max(120, available / columnCount), columnCount).ToArray()
            : MarkdownTableLayout.ResolveColumnWidths(layout.Natural, layout.Minimum, available);

        var grid = new Grid();
        foreach (var width in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });

        var start = 0;
        for (var i = 0; i < columnCount; i++)
        {
            var alignment = layout is not null && i < layout.Alignments.Length ? layout.Alignments[i] : MarkdownColumnAlignment.Left;
            var text = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = TableLayoutCache.CellFontSize,
                LineHeight = 21,
                Cursor = Cursors.IBeam,
                FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Top,
                TextAlignment = alignment switch
                {
                    MarkdownColumnAlignment.Center => TextAlignment.Center,
                    MarkdownColumnAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left
                }
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            if (i < cells.Length)
            {
                var part = new TextPart(text, start);
                _parts.Add(part);
                renderer.Render(part, cells[i], maxImageWidth: 0);
                start = part.End + 1;
            }

            var cell = new Border
            {
                Padding = new Thickness(TableLayoutCache.CellHorizontalPadding / 2, header ? 8 : 7, TableLayoutCache.CellHorizontalPadding / 2, header ? 8 : 7),
                BorderThickness = i < columnCount - 1 ? new Thickness(0, 0, 1, 0) : new Thickness(0),
                Child = text
            };
            cell.SetResourceReference(BorderBrushProperty, "SubtleBrush");
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        var last = layout is null || item.Index >= layout.End;
        var stripe = layout is not null && (item.Index - layout.Start) % 2 == 1;
        Padding = new Thickness(0);
        Margin = new Thickness(ContentGutter, 0, ContentGutter, last ? 6 : 0);
        HorizontalAlignment = HorizontalAlignment.Left;
        BorderThickness = header ? new Thickness(1) : new Thickness(1, 0, 1, 1);
        CornerRadius = new CornerRadius(header ? 5 : 0, header ? 5 : 0, last ? 5 : 0, last ? 5 : 0);
        SetResourceReference(BorderBrushProperty, "SubtleBrush");
        SetResourceReference(BackgroundProperty, header ? "CodeBrush" : stripe ? "PageBrush" : "SurfaceBrush");
        Child = grid;
    }

    /// <summary>Character offset nearest to a point in this block.</summary>
    internal int OffsetAt(Point point)
    {
        TextPart? nearest = null;
        var nearestDistance = double.MaxValue;
        foreach (var part in _parts)
        {
            var x = TranslatePoint(point, part.Element).X;
            var distance = x < 0 ? -x : Math.Max(0, x - part.Element.ActualWidth);
            if (distance >= nearestDistance) continue;
            nearest = part;
            nearestDistance = distance;
        }
        return nearest?.OffsetAt(TranslatePoint(point, nearest.Element)) ?? 0;
    }

    /// <summary>Where the current search match is within this block, if it's here.</summary>
    internal Rect? CurrentMatchBounds()
    {
        if (_currentMatch is null || _parts.FirstOrDefault(part => _currentMatch.ContentStart.IsInSameDocument(part.Element.ContentStart)) is not { } part) return null;
        var bounds = _currentMatch.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        bounds.Union(_currentMatch.ContentEnd.GetCharacterRect(LogicalDirection.Backward));
        return bounds.IsEmpty ? null : part.Element.TransformToAncestor(this).TransformBounds(bounds);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        DrawSelection();
    }

    private void DrawSelection() => DrawSelection(afterLayout: false);

    private void DrawSelection(bool afterLayout)
    {
        using var drawing = _selectionVisual.RenderOpen();
        if (_item?.Owner.Selection is not { } selection) return;
        var (start, end) = selection;
        if (_item.Index < start.Block || _item.Index > end.Block) return;
        if (!IsArrangeValid)
        {
            // The text was just rebuilt, so its positions aren't known until layout has run. Tried only once more,
            // because a recycled block that's off screen may never be laid out.
            if (!afterLayout) Dispatcher.BeginInvoke(() => DrawSelection(afterLayout: true), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        var from = _item.Index == start.Block ? start.Offset : 0;
        var to = _item.Index == end.Block ? end.Offset : int.MaxValue;
        var brush = (Brush)FindResource("SelectionBrush");
        foreach (var part in _parts)
        {
            if (!part.Element.IsDescendantOf(this)) continue;
            var transform = part.Element.TransformToAncestor(this);
            foreach (var rect in part.RectsFor(from, to)) drawing.DrawRectangle(brush, null, transform.TransformBounds(rect));
        }
    }
}
