using System.Text;

namespace TimeTracker.Core;

/// <summary>Pulls one version's section out of CHANGELOG.md as plain text for the "what's new" popup.</summary>
public static class ReleaseNotes
{
    /// <summary>Text of the "## [version]" section — headings as lines, entries as "• " bullets,
    /// markdown emphasis stripped — or null if the changelog has no (or an empty) section for it.</summary>
    public static string? Extract(string changelog, string version)
    {
        var lines = changelog.Replace("\r\n", "\n").Split('\n');
        int start = Array.FindIndex(lines, l => l.StartsWith($"## [{version}]", StringComparison.Ordinal));
        if (start < 0) return null;

        var sb = new StringBuilder();
        for (int i = start + 1; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.StartsWith("## ", StringComparison.Ordinal)) break;
            if (l.StartsWith("### ", StringComparison.Ordinal))
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(l[4..].Trim());
            }
            else if (l.StartsWith("- ", StringComparison.Ordinal)) sb.Append("\n• ").Append(l[2..].Trim());
            else if (l.StartsWith("  ", StringComparison.Ordinal) && l.Trim().Length > 0) sb.Append(' ').Append(l.Trim());
        }

        var text = sb.ToString().Replace("**", "").Replace("`", "").Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Notes for every release after <paramref name="lastSeen"/> up to and including
    /// <paramref name="current"/>, newest first. One release gives plain <see cref="Extract"/> text;
    /// several get a "v1.2.3" line above each. An unparseable/empty lastSeen means just current.</summary>
    public static string? ExtractSince(string changelog, string lastSeen, string current)
    {
        if (!Version.TryParse(current, out var cur) || !Version.TryParse(lastSeen, out var seen) || seen >= cur)
            return Extract(changelog, current);

        var parts = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(changelog, @"^## \[([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.Multiline))
        {
            var v = m.Groups[1].Value;
            if (!Version.TryParse(v, out var ver) || ver <= seen || ver > cur) continue;
            if (Extract(changelog, v) is { } text) parts.Add($"v{v}\n{text}");
        }
        return parts.Count switch { 0 => null, 1 => Extract(changelog, current) ?? parts[0], _ => string.Join("\n\n\n", parts) };
    }
}
