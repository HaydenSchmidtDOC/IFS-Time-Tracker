namespace TimeTracker.Core.Theming;

public sealed record DerivedTheme(string Name, bool IsDark, IReadOnlyDictionary<string, Rgb> Tokens, IReadOnlyList<string> Warnings);

/// <summary>Turns a <see cref="ThemeDefinition"/> into every semantic token the app uses, then
/// enforces WCAG AA: derived tokens that fail are nudged until they pass; overridden ones are
/// kept as written and reported in <see cref="DerivedTheme.Warnings"/>.</summary>
public static class ThemeDerivation
{
    /// <summary>Every token a theme provides (the resource keys views bind to).</summary>
    public static readonly IReadOnlyList<string> Tokens =
    [
        "Bg", "Surface", "Surface2", "Surface3", "Border", "BorderStrong",
        "Text", "TextDim", "TextFaint", "Accent", "AccentInk", "Live",
    ];

    /// <summary>Foreground, background, minimum ratio. 4.5 = AA body text; 3.0 = AA for UI parts
    /// and the faint hint text (never the only carrier of meaning).</summary>
    private static readonly (string Fg, string Bg, double Min)[] Pairs =
    [
        ("Text", "Bg", 4.5), ("Text", "Surface", 4.5),
        ("TextDim", "Surface", 4.5), ("TextFaint", "Surface", 3.0),
        ("AccentInk", "Accent", 4.5), ("Accent", "Surface", 3.0),
    ];

    public static DerivedTheme Derive(ThemeDefinition def, Rgb? accentOverride = null)
    {
        var warnings = new List<string>();
        Rgb.TryParse(def.Seeds.Background, out var bg);
        Rgb.TryParse(def.Seeds.Surface, out var surface);
        Rgb.TryParse(def.Seeds.Text, out var text);
        Rgb.TryParse(def.Seeds.Accent, out var accent);
        if (accentOverride is { } a) accent = a;
        var dark = def.IsDark;

        // Steps measured from the hand-tuned 0.7 Light/Dark palettes (fraction of the way from
        // surface to text), so a seeds-only theme looks like one of ours.
        var t = new Dictionary<string, Rgb>
        {
            ["Bg"] = bg, ["Surface"] = surface, ["Text"] = text, ["Accent"] = accent,
            ["Surface2"] = surface.Mix(text, dark ? 0.035 : 0.045),
            ["Surface3"] = surface.Mix(text, dark ? 0.065 : 0.085),
            ["Border"] = surface.Mix(text, dark ? 0.09 : 0.16),
            ["BorderStrong"] = surface.Mix(text, dark ? 0.16 : 0.24),
            ["TextDim"] = text.Mix(surface, dark ? 0.37 : 0.29),
            ["TextFaint"] = text.Mix(surface, dark ? 0.6 : 0.48),
            ["Live"] = dark ? new Rgb(0xF2, 0x56, 0x5B) : new Rgb(0xE5, 0x48, 0x4D),
        };

        var overridden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in def.Overrides ?? [])
        {
            var token = Tokens.FirstOrDefault(n => n.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (token is null) warnings.Add($"Unknown token \"{key}\" in overrides (ignored).");
            else if (!Rgb.TryParse(value, out var c)) warnings.Add($"overrides.{key}: \"{value}\" is not a colour like \"#1E2A38\" (ignored).");
            else { t[token] = c; overridden.Add(token); }
        }

        // An accent override (system or custom accent) replaces the theme's ink choice too.
        if (!overridden.Contains("AccentInk") || accentOverride is not null)
        {
            t["AccentInk"] = Rgb.Contrast(Rgb.Ink, t["Accent"]) >= Rgb.Contrast(Rgb.White, t["Accent"]) ? Rgb.Ink : Rgb.White;
            overridden.Remove("AccentInk");
        }
        if (accentOverride is not null) overridden.Remove("Accent");

        foreach (var (fg, back, min) in Pairs)
        {
            if (Rgb.Contrast(t[fg], t[back]) >= min) continue;
            if (overridden.Contains(fg))
            {
                warnings.Add($"{fg} on {back} is {Rgb.Contrast(t[fg], t[back]):0.0}:1, below {min}:1.");
                continue;
            }
            var fixedColor = Nudge(t[fg], t[back], min);
            warnings.Add($"{fg} adjusted from {t[fg]} to {fixedColor} to reach {min}:1 on {back}.");
            t[fg] = fixedColor;
        }

        return new DerivedTheme(def.Name, dark, t, warnings);
    }

    /// <summary>Moves <paramref name="fg"/> toward black or white (away from the background) in
    /// small steps until the pair reaches <paramref name="min"/>.</summary>
    private static Rgb Nudge(Rgb fg, Rgb bg, double min)
    {
        var pole = Rgb.Contrast(Rgb.White, bg) >= Rgb.Contrast(new Rgb(0, 0, 0), bg) ? Rgb.White : new Rgb(0, 0, 0);
        for (var step = 0.02; step <= 1.0; step += 0.02)
        {
            var c = fg.Mix(pole, step);
            if (Rgb.Contrast(c, bg) >= min) return c;
        }
        return pole;
    }
}
