namespace LumenMarkdown.Core;

public static class MarkdownTableLayout
{
    /// <summary>
    /// Resolves final column widths the way an automatic table layout does: columns get their natural
    /// (unwrapped) width when the table fits; otherwise every column keeps its minimum (longest word)
    /// width and the remaining space is shared in proportion to how much each column wants to grow.
    /// </summary>
    public static double[] ResolveColumnWidths(IReadOnlyList<double> natural, IReadOnlyList<double> minimum, double available)
    {
        var count = natural.Count;
        var widths = new double[count];
        double naturalTotal = 0, minimumTotal = 0;
        for (var i = 0; i < count; i++)
        {
            var min = Math.Min(minimum[i], natural[i]);
            naturalTotal += natural[i];
            minimumTotal += min;
            widths[i] = min;
        }

        if (naturalTotal <= available)
        {
            for (var i = 0; i < count; i++) widths[i] = natural[i];
            return widths;
        }
        if (minimumTotal >= available) return widths;

        var extra = available - minimumTotal;
        var desire = naturalTotal - minimumTotal;
        for (var i = 0; i < count; i++)
            widths[i] += desire <= 0 ? 0 : extra * (natural[i] - widths[i]) / desire;
        for (var i = 0; i < count; i++) widths[i] = Math.Floor(widths[i]);
        return widths;
    }
}
