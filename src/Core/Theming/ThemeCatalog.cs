namespace TimeTracker.Core.Theming;

/// <summary>Built-in themes (embedded <c>Theming/Themes/*.json</c>) plus the user's theme files.</summary>
public static class ThemeCatalog
{
    public const string Light = "Light", Dark = "Dark", DefaultCustom = "Nightshade";

    private static readonly Lazy<IReadOnlyList<ThemeDefinition>> Embedded = new(() =>
    {
        var asm = typeof(ThemeCatalog).Assembly;
        return asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("Themes/", StringComparison.Ordinal))
            .Select(n =>
            {
                using var reader = new StreamReader(asm.GetManifestResourceStream(n)!);
                return ThemeDefinition.Parse(reader.ReadToEnd());
            })
            .ToList();
    });

    public static IReadOnlyList<ThemeDefinition> BuiltIns => Embedded.Value;

    /// <summary>Reads every <c>*.json</c> in <paramref name="folder"/>. Files that don't parse come
    /// back as errors (file name + reason) instead of themes.</summary>
    public static (List<ThemeDefinition> Themes, List<string> Errors) LoadFolder(string folder)
    {
        var themes = new List<ThemeDefinition>();
        var errors = new List<string>();
        if (!Directory.Exists(folder)) return (themes, errors);
        foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try { themes.Add(ThemeDefinition.Parse(File.ReadAllText(file))); }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return (themes, errors);
    }
}
