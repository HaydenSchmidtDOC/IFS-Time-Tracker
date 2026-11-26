using System.Globalization;

namespace TimeTracker.Core;

/// <summary>
/// Appends completed <see cref="TimeBlock"/>s to a monthly CSV (<c>log-YYYY-MM.csv</c>)
/// and reads them back for "today" totals and month exports. This rich internal format
/// is the superset that <see cref="IfsExporter"/> maps down to IFS columns.
/// </summary>
public sealed class CsvLog
{
    private readonly AppPaths _paths;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Internal column order. Keep in sync with ParseRow / IfsExporter field tokens.
    // ProjectId/BlockId were appended after the original 9 columns (rather than inserted) so
    // every row ever written — including ones from before these columns existed — still parses
    // by the SAME fixed indices for Date..Notes; only the tail is optional. See ReadMonth.
    public static readonly string[] Header =
    {
        "Date", "ProjectCode", "ASN", "ProjectName",
        "StartLocal", "EndLocal", "DurationSeconds", "DurationHours", "Notes",
        "ProjectId", "BlockId", "Unscheduled",
    };

    /// <summary>Minimum column count for a row to be considered parseable at all — the original
    /// pre-id schema. Rows with exactly this many columns are legacy rows with no stored ids.</summary>
    private const int LegacyColumnCount = 9;

    public CsvLog(AppPaths paths) => _paths = paths;

    /// <summary>Append one block to the month file for its start date, writing a header if new.</summary>
    public void Append(TimeBlock b)
    {
        if (string.IsNullOrEmpty(b.Id)) b.Id = NewId();

        var file = _paths.LogFileFor(b.StartLocal);
        bool isNew = !File.Exists(file);
        Invalidate(file);
        using var w = new StreamWriter(file, append: true);
        if (isNew) w.WriteLine(Csv.Line(Header));
        w.WriteLine(Csv.Line(new[]
        {
            b.StartLocal.ToString("yyyy-MM-dd", Inv),
            b.ProjectCode,
            b.Asn,
            b.ProjectName,
            b.StartLocal.ToString("yyyy-MM-dd HH:mm:ss", Inv),
            b.EndLocal.ToString("yyyy-MM-dd HH:mm:ss", Inv),
            b.DurationSeconds.ToString(Inv),
            b.DurationHours.ToString("0.0", Inv),
            b.Notes,
            b.ProjectId,
            b.Id,
            b.Unscheduled ? "1" : "0",
        }));
    }

    /// <summary>Parsed month files, keyed by path and stamped with the file's last-write time and
    /// length. The UI asks for today's blocks every second, but this app is the only writer, so
    /// re-reading and re-parsing the file each time was pure waste (and tripped over transient file
    /// locks). A stat per call is enough to notice any change, including an outside edit or a
    /// OneDrive sync; our own writes also drop the entry explicitly.</summary>
    private readonly Dictionary<string, (DateTime Stamp, long Length, List<TimeBlock> Blocks)> _monthCache = new();
    private readonly object _cacheGate = new();

    private void Invalidate(string file) { lock (_cacheGate) _monthCache.Remove(file); }

    private static TimeBlock Copy(TimeBlock b) => new()
    {
        Id = b.Id, ProjectId = b.ProjectId, ProjectCode = b.ProjectCode, Asn = b.Asn, ProjectName = b.ProjectName,
        StartLocal = b.StartLocal, EndLocal = b.EndLocal, DurationSeconds = b.DurationSeconds,
        Notes = b.Notes, Unscheduled = b.Unscheduled,
    };

    /// <summary>Read every block recorded in the given month's file.</summary>
    public List<TimeBlock> ReadMonth(int year, int month)
    {
        var file = _paths.LogFileFor(new DateTime(year, month, 1));
        var info = new FileInfo(file);
        if (!info.Exists) { Invalidate(file); return new List<TimeBlock>(); }

        lock (_cacheGate)
        {
            if (!_monthCache.TryGetValue(file, out var hit) || hit.Stamp != info.LastWriteTimeUtc || hit.Length != info.Length)
            {
                hit = (info.LastWriteTimeUtc, info.Length, ParseMonth(file));
                _monthCache[file] = hit;
            }
            // Copies, so a caller editing a block can never corrupt the cache.
            return hit.Blocks.Select(Copy).ToList();
        }
    }

    private static List<TimeBlock> ParseMonth(string file)
    {
        var result = new List<TimeBlock>();
        foreach (var line in File.ReadLines(file).Skip(1)) // skip header
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = Csv.ParseLine(line);
            if (f.Count < LegacyColumnCount) continue;
            result.Add(new TimeBlock
            {
                ProjectCode     = f[1],
                Asn             = f[2],
                ProjectName     = f[3],
                StartLocal      = ParseDate(f[4]),
                EndLocal        = ParseDate(f[5]),
                DurationSeconds = long.TryParse(f[6], NumberStyles.Integer, Inv, out var s) ? s : 0,
                Notes           = f[8],
                ProjectId       = f.Count > 9 ? f[9] : "",
                Id              = f.Count > 10 && !string.IsNullOrEmpty(f[10]) ? f[10] : LegacyId(f),
                Unscheduled     = f.Count > 11 && f[11] == "1",
            });
        }
        return result;
    }

    /// <summary>
    /// Read the blocks falling within [from, toInclusive] as per-day pieces: a row that crosses
    /// midnight is stored once but returned as one slice per day, each clipped to that day (same
    /// Id, <see cref="TimeBlock.Whole"/> pointing at the stored row). Rows stored in the month
    /// before <paramref name="from"/> that spill into the range are included. Unscheduled
    /// blocks are never sliced.
    /// </summary>
    public List<TimeBlock> ReadRange(DateTime from, DateTime toInclusive)
    {
        var result = new List<TimeBlock>();
        var cursor = new DateTime(from.Year, from.Month, 1);
        if (from.Date.AddDays(-1).Month != from.Month) cursor = cursor.AddMonths(-1); // spill-in from the previous month
        var lastMonth = new DateTime(toInclusive.Year, toInclusive.Month, 1);
        while (cursor <= lastMonth)
        {
            foreach (var b in ReadMonth(cursor.Year, cursor.Month))
                result.AddRange(SliceDays(b, from.Date, toInclusive.Date));
            cursor = cursor.AddMonths(1);
        }
        return result;
    }

    /// <summary>The pieces of <paramref name="b"/> that fall on days within [from, to], clipped to each day.</summary>
    public static IEnumerable<TimeBlock> SliceDays(TimeBlock b, DateTime from, DateTime to)
    {
        var first = b.StartLocal.Date;
        var lastInstant = b.EndLocal > b.StartLocal ? b.EndLocal : b.StartLocal;
        var last = lastInstant.TimeOfDay == TimeSpan.Zero && lastInstant > b.StartLocal ? lastInstant.Date.AddDays(-1) : lastInstant.Date;
        if (b.Unscheduled || last <= first)
        {
            if (first >= from && first <= to) yield return b;
            yield break;
        }
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (day < from || day > to) continue;
            var s = day == first ? b.StartLocal : day;
            var e = day == last ? b.EndLocal : day.AddDays(1);
            var slice = Copy(b);
            slice.StartLocal = s;
            slice.EndLocal = e;
            slice.DurationSeconds = (long)(e - s).TotalSeconds;
            slice.Whole = b;
            yield return slice;
        }
    }

    /// <summary>The month's blocks as per-day slices clipped to the month (for export): includes
    /// the tail of a row that started in the previous month, and cuts a row at month end.</summary>
    public List<TimeBlock> ReadMonthSlices(int year, int month)
    {
        var first = new DateTime(year, month, 1);
        return ReadRange(first, first.AddMonths(1).AddDays(-1));
    }

    /// <summary>
    /// Remove a single recorded block. Matched by <see cref="TimeBlock.Id"/> when the target has
    /// one and the file row does too; otherwise (either side is a legacy row with no id) falls
    /// back to project code + exact start/end timestamps, as before ids existed. Returns true if
    /// a matching row was found and removed.
    /// </summary>
    public bool DeleteBlock(TimeBlock target)
    {
        target = target.Whole ?? target;
        var file = _paths.LogFileFor(target.StartLocal);
        if (!File.Exists(file)) return false;

        var lines = File.ReadAllLines(file).ToList();
        for (int i = 1; i < lines.Count; i++) // skip header
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var f = Csv.ParseLine(lines[i]);
            if (f.Count < LegacyColumnCount) continue;

            if (!RowMatches(f, target)) continue;

            lines.RemoveAt(i);
            File.WriteAllLines(file, lines);
            Invalidate(file);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Rewrite a block's start/end/duration/notes in place — the fields a drag-to-edit can
    /// actually change — leaving its project snapshot (code/ASN/name) and <see
    /// cref="TimeBlock.Id"/> untouched. <paramref name="original"/> identifies which row to
    /// rewrite (same matching rule as <see cref="DeleteBlock"/>); <paramref name="updated"/>
    /// carries the new Start/End/Notes to write. Both must share the same StartLocal.Date's month
    /// file — a drag that would move a block across midnight into a different month file is not
    /// supported here and must be prevented by the caller.
    ///
    /// <paramref name="updated"/>.ProjectId is the signal for whether the project itself is also
    /// being reassigned (as the manual-edit dialog allows, unlike a drag): empty means "keep the
    /// row's existing project snapshot" (every drag call site leaves it at TimeBlock's default),
    /// non-empty means "overwrite the snapshot columns with updated's project fields too".
    ///
    /// Returns true if a matching row was found and rewritten.
    /// </summary>
    public bool UpdateBlock(TimeBlock original, TimeBlock updated)
    {
        original = original.Whole ?? original;
        var file = _paths.LogFileFor(original.StartLocal);
        if (!File.Exists(file)) return false;

        var lines = File.ReadAllLines(file).ToList();
        for (int i = 1; i < lines.Count; i++) // skip header
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var f = Csv.ParseLine(lines[i]);
            if (f.Count < LegacyColumnCount) continue;
            if (!RowMatches(f, original)) continue;

            bool projectChanged = !string.IsNullOrEmpty(updated.ProjectId);
            string projectId = projectChanged ? updated.ProjectId : (f.Count > 9 ? f[9] : "");
            string code = projectChanged ? updated.ProjectCode : f[1];
            string asn = projectChanged ? updated.Asn : f[2];
            string name = projectChanged ? updated.ProjectName : f[3];
            // A legacy row gets a real id now; the caller may choose it (so undo can find the row again).
            string blockId = f.Count > 10 && !string.IsNullOrEmpty(f[10]) ? f[10]
                : !string.IsNullOrEmpty(updated.Id) && !updated.Id.StartsWith("legacy:", StringComparison.Ordinal) ? updated.Id
                : NewId();
            long durationSeconds = Math.Max(0, (long)(updated.EndLocal - updated.StartLocal).TotalSeconds);

            lines[i] = Csv.Line(new[]
            {
                updated.StartLocal.ToString("yyyy-MM-dd", Inv),
                code, asn, name,
                updated.StartLocal.ToString("yyyy-MM-dd HH:mm:ss", Inv),
                updated.EndLocal.ToString("yyyy-MM-dd HH:mm:ss", Inv),
                durationSeconds.ToString(Inv),
                Rounding.ToTenthHours(durationSeconds).ToString("0.0", Inv),
                updated.Notes ?? f[8],
                projectId,
                blockId,
                updated.Unscheduled ? "1" : "0",
            });
            File.WriteAllLines(file, lines);
            Invalidate(file);
            return true;
        }
        return false;
    }

    /// <summary>Sum tracked seconds per project code for a given local date (for "Today").</summary>
    public Dictionary<string, long> SecondsByProjectOn(DateTime localDate)
    {
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in ReadRange(localDate, localDate))
        {
            totals.TryGetValue(b.ProjectCode, out var cur);
            totals[b.ProjectCode] = cur + b.DurationSeconds;
        }
        return totals;
    }

    /// <summary>True when a parsed CSV row identifies the same block as <paramref name="target"/>.</summary>
    private static bool RowMatches(List<string> f, TimeBlock target)
    {
        string rowId = f.Count > 10 ? f[10] : "";
        if (!string.IsNullOrEmpty(target.Id) && !string.IsNullOrEmpty(rowId))
            return string.Equals(rowId, target.Id, StringComparison.Ordinal);

        return string.Equals(f[1], target.ProjectCode, StringComparison.OrdinalIgnoreCase)
            && ParseDate(f[4]) == target.StartLocal && ParseDate(f[5]) == target.EndLocal;
    }

    /// <summary>
    /// Deterministic stand-in id for a row that predates <see cref="TimeBlock.Id"/> — built from
    /// its raw (unparsed) code/start/end text so it's stable across reads without needing to
    /// actually persist anything. Prefixed so it's recognisably synthetic, not a real stored id.
    /// </summary>
    private static string LegacyId(List<string> f) => $"legacy:{f[1]}|{f[4]}|{f[5]}";

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static DateTime ParseDate(string s)
        => DateTime.TryParse(s, Inv, DateTimeStyles.None, out var d) ? d : default;
}
