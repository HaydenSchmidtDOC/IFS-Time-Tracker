using System.Text.Json;

namespace TimeTracker.Core.Theming;

/// <summary>A theme file (<c>&lt;data&gt;\themes\*.json</c>, schema in docs/themes.md): four seed
/// colours the full token set is derived from, plus optional per-token overrides.</summary>
public sealed class ThemeDefinition
{
    public string Name { get; set; } = "";
    /// <summary>"light" or "dark": picks the derivation steps and native title-bar chrome.</summary>
    public string Base { get; set; } = "";
    public ThemeSeeds Seeds { get; set; } = new();
    public Dictionary<string, string>? Overrides { get; set; }

    public bool IsDark => Base.Equals("dark", StringComparison.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Parses and validates a theme file. Throws <see cref="FormatException"/> with a
    /// message fit to show the person who wrote the file.</summary>
    public static ThemeDefinition Parse(string json)
    {
        ThemeDefinition? def;
        try { def = JsonSerializer.Deserialize<ThemeDefinition>(json, Json); }
        catch (JsonException ex) { throw new FormatException($"Not valid JSON: {ex.Message}", ex); }

        if (def is null) throw new FormatException("The file is empty.");
        if (string.IsNullOrWhiteSpace(def.Name)) throw new FormatException("\"name\" is required.");
        if (!def.IsDark && !def.Base.Equals("light", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("\"base\" must be \"light\" or \"dark\".");
        foreach (var (key, value) in def.Seeds.All())
            if (!Rgb.TryParse(value, out _)) throw new FormatException($"seeds.{key} must be a colour like \"#1E2A38\".");
        return def;
    }
}

public sealed class ThemeSeeds
{
    public string Background { get; set; } = "";
    public string Surface { get; set; } = "";
    public string Text { get; set; } = "";
    public string Accent { get; set; } = "";

    internal IEnumerable<(string Key, string Value)> All()
    {
        yield return ("background", Background);
        yield return ("surface", Surface);
        yield return ("text", Text);
        yield return ("accent", Accent);
    }
}
