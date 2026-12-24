using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using LumenMarkdown.Core;

namespace LumenMarkdown;

/// <summary>Search matches within one block, as offsets into its display text.</summary>
internal sealed record BlockMatches(int[] Starts, int Length, int Current)
{
    public static readonly BlockMatches None = new([], 0, -1);

    public static BlockMatches Find(string text, string query, int current)
    {
        if (string.IsNullOrWhiteSpace(query)) return None;
        var starts = new List<int>();
        for (var i = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
            starts.Add(i);
        return starts.Count == 0 ? None : new BlockMatches(starts.ToArray(), query.Length, current);
    }
}

/// <summary>Turns parsed inline Markdown into WPF inlines and highlights search matches.</summary>
internal sealed class InlineRenderer(DocumentTab owner, IReadOnlyDictionary<string, string> references, BlockMatches matches)
{
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    /// <summary>First piece of the current match, used to scroll it into view.</summary>
    public Run? CurrentMatch { get; private set; }

    /// <param name="maxImageWidth">Width available to images, or 0 to show them as links.</param>
    public bool Render(TextPart part, string markdown, double maxImageWidth)
    {
        var context = new Context(part, maxImageWidth);
        Append(part.Element.Inlines, MarkdownInlines.Parse(markdown, references), context, insideLink: false);
        return context.HasImages;
    }

    public void RenderPlain(TextPart part, string text) => AppendText(part.Element.Inlines, text, part);

    private sealed class Context(TextPart part, double maxImageWidth)
    {
        public TextPart Part => part;
        public double MaxImageWidth => maxImageWidth;
        public bool HasImages { get; set; }
    }

    private void Append(InlineCollection target, IReadOnlyList<InlineNode> nodes, Context context, bool insideLink)
    {
        foreach (var node in nodes)
        {
            switch (node.Kind)
            {
                case InlineKind.Text:
                    AppendText(target, node.Text, context.Part);
                    Append(target, node.Children, context, insideLink);
                    break;
                case InlineKind.Code:
                    var code = new Span { FontFamily = MonoFont, FontSize = context.Part.Element.FontSize > 16 ? context.Part.Element.FontSize * 0.87 : 13 };
                    code.SetResourceReference(TextElement.BackgroundProperty, "CodeBrush");
                    AppendText(code.Inlines, node.Text, context.Part);
                    target.Add(code);
                    break;
                case InlineKind.Bold:
                    AppendSpan(target, new Bold(), node, context, insideLink);
                    break;
                case InlineKind.Italic:
                    AppendSpan(target, new Italic(), node, context, insideLink);
                    break;
                case InlineKind.Strikethrough:
                    AppendSpan(target, new Span { TextDecorations = TextDecorations.Strikethrough }, node, context, insideLink);
                    break;
                case InlineKind.Link when !insideLink:
                    AppendSpan(target, CreateLink(node.Target), node, context, insideLink: true);
                    break;
                case InlineKind.Link:
                    Append(target, node.Children, context, insideLink);
                    break;
                case InlineKind.Image:
                    AppendImage(target, node, context, insideLink);
                    break;
            }
        }
    }

    private void AppendSpan(InlineCollection target, Span span, InlineNode node, Context context, bool insideLink)
    {
        Append(span.Inlines, node.Children, context, insideLink);
        target.Add(span);
    }

    private Hyperlink CreateLink(string target)
    {
        var link = new Hyperlink { ToolTip = target };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        link.Click += (_, _) => owner.RequestLink(target);
        return link;
    }

    private void AppendImage(InlineCollection target, InlineNode node, Context context, bool insideLink)
    {
        if (context.MaxImageWidth > 0 && owner.Images.Get(node.Target) is { } image)
        {
            context.HasImages = true;
            context.Part.Skip(node.Text.Length);
            var element = new Image
            {
                Source = image.Source, Width = Math.Min(image.Width, context.MaxImageWidth), Stretch = Stretch.Uniform,
                ToolTip = node.Text, Margin = new Thickness(0, 4, 0, 4)
            };
            System.Windows.Automation.AutomationProperties.SetName(element, node.Text);
            target.Add(new InlineUIContainer(element) { BaselineAlignment = BaselineAlignment.Bottom });
            return;
        }
        if (insideLink)
        {
            AppendText(target, node.Text, context.Part);
            return;
        }
        var link = CreateLink(node.Target);
        AppendText(link.Inlines, node.Text, context.Part);
        target.Add(link);
    }

    private void AppendText(InlineCollection target, string text, TextPart part)
    {
        var position = 0;
        foreach (var matchStart in matches.Starts)
        {
            var start = Math.Max(position, matchStart - part.End + position);
            var end = Math.Min(text.Length, matchStart + matches.Length - part.End + position);
            if (end <= position) continue;
            if (start >= text.Length) break;
            AddRun(text[position..start], null, matchStart);
            AddRun(text[start..end], matchStart == matches.Current ? "CurrentMatchBrush" : "MatchBrush", matchStart);
            position = end;
        }
        AddRun(text[position..], null, -1);

        void AddRun(string piece, string? brush, int matchStart)
        {
            if (piece.Length == 0) return;
            var run = new Run(piece);
            if (brush is not null)
            {
                run.SetResourceReference(TextElement.BackgroundProperty, brush);
                if (matchStart == matches.Current) CurrentMatch ??= run;
            }
            part.Add(run);
            target.Add(run);
        }
    }
}
