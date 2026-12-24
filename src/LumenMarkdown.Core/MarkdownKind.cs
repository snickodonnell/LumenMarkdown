namespace LumenMarkdown.Core;

public enum MarkdownKind : byte
{
    Blank,
    Paragraph,
    Heading1,
    Heading2,
    Heading3,
    Heading4,
    Heading5,
    Heading6,
    Quote,
    Bullet,
    Numbered,
    Task,
    Rule,
    CodeFence,
    Code,
    Table,
    TableHeader,
    TableDelimiter,
    CodeFenceEnd,
    IndentedCode,
    /// <summary>Comments and link definitions, which are never shown.</summary>
    Hidden
}

/// <param name="ListIndent">0 outside lists; otherwise one more than the column of the owning list marker.</param>
public readonly record struct MarkdownLine(MarkdownKind Kind, string Text, int ListIndent = 0);
