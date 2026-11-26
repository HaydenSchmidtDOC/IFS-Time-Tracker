using System.Text.Json.Nodes;

namespace TimeTracker.Core;

/// <summary>
/// Moves a raw settings.json forward to <see cref="Current"/> before it is deserialized
/// (ADR 0007). Each step takes the JSON at version N and leaves it at N+1, so renames and type
/// changes are explicit and tested instead of silently dropped by the deserializer.
/// A file from a newer build (version above Current) is left untouched.
/// </summary>
public static class SettingsMigration
{
    public const int Current = 1;

    // Steps[n] migrates version n to n+1. Add a step and bump Current together.
    private static readonly Action<JsonObject>[] Steps =
    {
        // 0 -> 1: no shape change; 0.7.x files have no SchemaVersion, this stamps them.
        _ => { },
    };

    /// <summary>Migrates in place. Returns true if anything changed (caller should save).</summary>
    public static bool Migrate(JsonObject json)
    {
        int version = ReadVersion(json);
        if (version >= Current) return false;
        for (int v = version; v < Current; v++) Steps[v](json);
        json[nameof(Settings.SchemaVersion)] = Current;
        return true;
    }

    private static int ReadVersion(JsonObject json)
    {
        // Settings load case-insensitively, so look the key up the same way.
        foreach (var (key, value) in json)
            if (string.Equals(key, nameof(Settings.SchemaVersion), StringComparison.OrdinalIgnoreCase))
                return value is JsonValue v && v.TryGetValue(out int n) ? n : 0;
        return 0;
    }
}
