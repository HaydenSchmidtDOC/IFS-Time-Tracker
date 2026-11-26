namespace TimeTracker.Core;

/// <summary>Order, filtering and stepping for the quick switcher. Pure so both switcher styles
/// (rolling loop and full list) share exactly the same behaviour.</summary>
public static class SwitcherList
{
    /// <summary>Running project first, then the most recently used, then the rest by code.</summary>
    public static List<Project> Order(IEnumerable<Project> enabled, string? activeId, IEnumerable<TimeBlock> recent)
    {
        var lastUsed = new Dictionary<string, DateTime>();
        foreach (var b in recent)
            if (!lastUsed.TryGetValue(b.ProjectId, out var t) || b.EndLocal > t) lastUsed[b.ProjectId] = b.EndLocal;

        return enabled
            .OrderBy(p => p.Id == activeId ? 0 : 1)
            .ThenByDescending(p => lastUsed.TryGetValue(p.Id, out var t) ? t : DateTime.MinValue)
            .ThenBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Where the selection starts: the previous project while one is running (so a quick
    /// tap swaps between the last two), otherwise the most recent one.</summary>
    public static int InitialIndex(int count, bool running) => running && count > 1 ? 1 : 0;

    /// <summary>Move by delta rows; wraps (rolling loop) or stops at the ends (full list).</summary>
    public static int Step(int index, int delta, int count, bool wrap)
    {
        if (count == 0) return 0;
        return wrap ? ((index + delta) % count + count) % count : Math.Clamp(index + delta, 0, count - 1);
    }

    /// <summary>Case-insensitive match on code, name or ASN; prefix matches on code come first.</summary>
    public static List<Project> Filter(List<Project> ordered, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return ordered;
        bool Has(string? s) => s?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        return ordered
            .Where(p => Has(p.Code) || Has(p.Name) || Has(p.Asn))
            .OrderBy(p => p.Code.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
    }

    /// <summary>Rows per wheel notch: faster spinning moves further (notches under 40 ms apart
    /// count double, under 20 ms triple).</summary>
    public static int WheelSteps(double msSinceLastNotch)
        => msSinceLastNotch < 20 ? 3 : msSinceLastNotch < 40 ? 2 : 1;
}
