namespace TimeTracker.Core.Timesheet;

/// <summary>
/// Pure rules for where a block may go. Callers supply the occupied ranges (committed,
/// clock-positioned blocks plus the live session); nothing here reads the log.
/// Ranges are half-open [Start, End): touching edges do not overlap.
/// </summary>
public static class BlockEditRules
{
    public static bool Overlaps(DateTime start, DateTime end, DateTime otherStart, DateTime otherEnd)
        => start < otherEnd && end > otherStart;

    public static bool OverlapsAny(DateTime start, DateTime end, IEnumerable<(DateTime Start, DateTime End)> occupied)
        => occupied.Any(r => Overlaps(start, end, r.Start, r.End));

    /// <summary>
    /// Trims a drawn span so it never PARTIALLY overlaps an occupied range: an end that lands
    /// inside one moves to its near edge. A range the span fully contains is left alone (the
    /// caller may split around it, see <see cref="SplitAroundSpanned"/>). Ranges must be sorted
    /// by start; each is checked against the span as already trimmed by earlier ones.
    /// </summary>
    public static (DateTime Start, DateTime End) ClipToEdges(
        DateTime start, DateTime end, IEnumerable<(DateTime Start, DateTime End)> occupied)
    {
        foreach (var (rs, re) in occupied)
        {
            if (!Overlaps(start, end, rs, re)) continue;
            if (rs >= start && re <= end) continue; // fully contained
            if (start >= rs && start < re) start = re;
            if (end > rs && end <= re) end = rs;
        }
        return (start, end);
    }

    /// <summary>
    /// The gaps of [start, end) left after removing each (sorted) range in
    /// <paramref name="spanned"/>. Gaps shorter than <paramref name="minGap"/> are absorbed
    /// rather than becoming sliver rows; zero-length gaps are always dropped.
    /// </summary>
    public static List<(DateTime Start, DateTime End)> SplitAroundSpanned(
        DateTime start, DateTime end, IEnumerable<(DateTime Start, DateTime End)> spanned, TimeSpan minGap)
    {
        var segments = new List<(DateTime, DateTime)>();
        var cursor = start;
        foreach (var (rs, re) in spanned)
        {
            if (rs > cursor && rs - cursor >= minGap) segments.Add((cursor, rs));
            if (re > cursor) cursor = re;
        }
        if (end > cursor && end - cursor >= minGap) segments.Add((cursor, end));
        return segments;
    }

    /// <summary>A stored row is rewritten in its month file, so an edit must keep its start in
    /// the same month (CsvLog.UpdateBlock).</summary>
    public static bool StaysInMonthFile(DateTime originalStart, DateTime newStart)
        => originalStart.Year == newStart.Year && originalStart.Month == newStart.Month;

    /// <summary>The last calendar day a span covers; a span ending exactly at midnight does not
    /// touch the next day.</summary>
    public static DateTime LastDay(DateTime start, DateTime end)
    {
        var last = end.TimeOfDay == TimeSpan.Zero ? end.Date.AddDays(-1) : end.Date;
        return last < start.Date ? start.Date : last;
    }
}
