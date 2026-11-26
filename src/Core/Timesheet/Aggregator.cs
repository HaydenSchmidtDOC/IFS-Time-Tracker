namespace TimeTracker.Core.Timesheet;

/// <summary>Totals for Today, Reports and Submit. Blocks may be whole rows or per-day slices;
/// each is cut at midnight and only days within [from, to] count.</summary>
public static class Aggregator
{
    /// <summary>Seconds per day per key (e.g. project code or id).</summary>
    public static Dictionary<DateTime, Dictionary<string, long>> SecondsByDay(
        IEnumerable<TimeBlock> blocks, DateTime from, DateTime to, Func<TimeBlock, string> key)
    {
        var result = new Dictionary<DateTime, Dictionary<string, long>>();
        foreach (var b in blocks)
            foreach (var s in CsvLog.SliceDays(b, from.Date, to.Date))
            {
                var day = s.StartLocal.Date;
                if (!result.TryGetValue(day, out var totals))
                    result[day] = totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                var k = key(s);
                totals[k] = totals.GetValueOrDefault(k) + s.DurationSeconds;
            }
        return result;
    }

    /// <summary>Seconds per key over the whole range.</summary>
    public static Dictionary<string, long> Seconds(
        IEnumerable<TimeBlock> blocks, DateTime from, DateTime to, Func<TimeBlock, string> key)
    {
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var day in SecondsByDay(blocks, from, to, key).Values)
            foreach (var (k, v) in day) totals[k] = totals.GetValueOrDefault(k) + v;
        return totals;
    }
}
