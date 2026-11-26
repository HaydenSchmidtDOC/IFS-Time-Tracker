namespace TimeTracker.Core.Timesheet;

/// <summary>What a snapped time landed on, so the calendar can draw the matching guide line.</summary>
public enum SnapTarget { None, Grid, BlockEdge, Now }

/// <summary>A snapped time and the target it landed on.</summary>
public readonly record struct SnapResult(DateTime Time, SnapTarget Target);

/// <summary>
/// One snapping rule for drawing, moving and resizing blocks: a time pulls onto the nearest
/// "magnet" (another block's edge, or now) within <see cref="ReachMinutes"/>, otherwise rounds
/// to the grid. Magnets are whole minutes. Pure, so it is unit-tested instead of hand-checked.
/// </summary>
public sealed class SnapEngine
{
    private readonly List<(DateTime T, string Id, SnapTarget Kind)> _magnets = new();

    /// <summary>Grid step in minutes (Settings.DragSnapMinutes); values below 1 act as 1.</summary>
    public int GridMinutes { get; }

    /// <summary>How close (minutes) a magnet must be to win over the grid. The view converts its
    /// pixel reach to minutes at the current zoom.</summary>
    public double ReachMinutes { get; }

    public SnapEngine(int gridMinutes, double reachMinutes)
    {
        GridMinutes = Math.Max(1, gridMinutes);
        ReachMinutes = reachMinutes;
    }

    /// <summary>Adds both edges of a block as magnets. <paramref name="id"/> lets a drag ignore
    /// the block being dragged.</summary>
    public void AddBlock(string id, DateTime start, DateTime end)
    {
        _magnets.Add((TruncMinute(start), id, SnapTarget.BlockEdge));
        _magnets.Add((TruncMinute(end), id, SnapTarget.BlockEdge));
    }

    public void AddNow(DateTime now) => _magnets.Add((TruncMinute(now), "", SnapTarget.Now));

    /// <summary>Snaps a single time (a resize edge, or a drawn span's end).</summary>
    public SnapResult Snap(DateTime raw, string? excludeId = null)
    {
        if (Nearest(raw, excludeId, out _) is { } m) return m;
        double minutes = Math.Round(raw.TimeOfDay.TotalMinutes / GridMinutes) * GridMinutes;
        return new SnapResult(raw.Date + TimeSpan.FromMinutes(minutes), SnapTarget.Grid);
    }

    /// <summary>Snaps a fixed-length span being moved: whichever edge has the closer magnet wins,
    /// otherwise the start goes to the grid. Returns the new start.</summary>
    public SnapResult SnapSpanStart(DateTime rawStart, TimeSpan length, string? excludeId = null)
    {
        var ms = Nearest(rawStart, excludeId, out var ds);
        var me = Nearest(rawStart + length, excludeId, out var de);
        if (ms is { } s && (me is null || ds <= de)) return s;
        if (me is { } e) return e with { Time = e.Time - length };
        return Snap(rawStart, excludeId);
    }

    private SnapResult? Nearest(DateTime t, string? excludeId, out double distMin)
    {
        SnapResult? best = null;
        distMin = double.MaxValue;
        foreach (var (mt, id, kind) in _magnets)
        {
            if (excludeId is not null && id == excludeId) continue;
            double dist = Math.Abs((mt - t).TotalMinutes);
            if (dist <= ReachMinutes && dist < distMin) { best = new SnapResult(mt, kind); distMin = dist; }
        }
        return best;
    }

    private static DateTime TruncMinute(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerMinute, t.Kind);
}
