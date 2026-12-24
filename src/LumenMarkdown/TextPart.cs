using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace LumenMarkdown;

/// <summary>One text element of a block, and where its characters fall in the block's display text.</summary>
internal sealed class TextPart(TextBlock element, int start)
{
    private readonly List<(Run Run, int Start, int Length)> _runs = [];

    public TextBlock Element => element;
    public int Start { get; } = start;
    public int End { get; private set; } = start;

    public void Add(Run run)
    {
        _runs.Add((run, End, run.Text.Length));
        End += run.Text.Length;
    }

    /// <summary>Accounts for text that is shown as something else, such as an image in place of its description.</summary>
    public void Skip(int length) => End += length;

    /// <param name="point">Relative to the text element.</param>
    public int OffsetAt(Point point)
    {
        if (_runs.Count == 0) return Start;
        if (point.Y < 0) return Start;
        if (point.Y > element.ActualHeight) return End;
        var pointer = element.GetPositionFromPoint(point, snapToText: true);
        if (pointer is null) return Start;
        foreach (var (run, runStart, length) in _runs)
        {
            if (pointer.CompareTo(run.ContentStart) <= 0) return runStart;
            if (pointer.CompareTo(run.ContentEnd) <= 0) return runStart + Math.Clamp(run.ContentStart.GetOffsetToPosition(pointer), 0, length);
        }
        return End;
    }

    /// <summary>Rectangles covering a range of display text, one per line of the wrapped element.</summary>
    public IEnumerable<Rect> RectsFor(int from, int to)
    {
        foreach (var (run, runStart, length) in _runs)
        {
            var first = Math.Max(from, runStart) - runStart;
            var last = Math.Min(to, runStart + length) - runStart;
            while (first < last)
            {
                var left = CharacterRect(run, first, LogicalDirection.Forward);
                // Lines run down the page, so the last character sharing this line can be found by bisection.
                int low = first + 1, high = last;
                while (low < high)
                {
                    var middle = (low + high + 1) / 2;
                    if (CharacterRect(run, middle, LogicalDirection.Backward).Top < left.Bottom - 1) low = middle;
                    else high = middle - 1;
                }
                var right = CharacterRect(run, low, LogicalDirection.Backward);
                if (!left.IsEmpty && !right.IsEmpty)
                    yield return new Rect(left.X, left.Y, Math.Max(3, right.X - left.X), left.Height);
                first = low;
            }
        }
    }

    private static Rect CharacterRect(Run run, int offset, LogicalDirection direction) =>
        run.ContentStart.GetPositionAtOffset(offset, direction)?.GetCharacterRect(direction) ?? Rect.Empty;
}

/// <summary>Drawn over a block's text without intercepting clicks meant for the links beneath.</summary>
internal sealed class SelectionVisual : DrawingVisual
{
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
    protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters hitTestParameters) => null;
}
