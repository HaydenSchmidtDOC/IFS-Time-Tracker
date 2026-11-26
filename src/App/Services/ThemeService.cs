using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using TimeTracker.App.UI;
using TimeTracker.Core;
using TimeTracker.Core.Theming;

namespace TimeTracker.App.Services;

/// <summary>Resolves the active theme from Settings (System/Light/Dark + accent, or a named
/// custom theme), derives its tokens and swaps them into the app's resources. Theme files in
/// <see cref="ThemesFolder"/> are watched and <see cref="FilesChanged"/> fires on the UI thread.</summary>
public sealed class ThemeService : IDisposable
{
    private readonly Settings _settings;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<ThemeService> _log;
    private readonly FileSystemWatcher? _watcher;
    private readonly Timer _debounce;
    private ResourceDictionary? _current;
    private string? _lastLogged;

    public ThemeService(AppPaths paths, Settings settings, IUiDispatcher ui, ILogger<ThemeService> log)
    {
        _settings = settings;
        _ui = ui;
        _log = log;
        ThemesFolder = Path.Combine(paths.DataFolder, "themes");
        // Editors save in several writes; wait for them to settle before reloading.
        _debounce = new Timer(_ => _ui.Post(() => { _lastLogged = null; FilesChanged?.Invoke(); }));
        try
        {
            Directory.CreateDirectory(ThemesFolder);
            _watcher = new FileSystemWatcher(ThemesFolder, "*.json") { EnableRaisingEvents = true };
            FileSystemEventHandler h = (_, _) => _debounce.Change(300, Timeout.Infinite);
            _watcher.Changed += h; _watcher.Created += h; _watcher.Deleted += h;
            _watcher.Renamed += (_, _) => _debounce.Change(300, Timeout.Infinite);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Theme folder unavailable; custom theme files disabled"); }
    }

    public string ThemesFolder { get; }
    public event Action? FilesChanged;

    /// <summary>Names offered under "Custom theme": bundled ones, then the user's files.</summary>
    public IReadOnlyList<string> CustomThemeNames =>
        AllThemes().Select(t => t.Name)
            .Where(n => n != ThemeCatalog.Light && n != ThemeCatalog.Dark)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Derives the theme Settings select and makes it the app's token dictionary.
    /// Returns whether the result is a light theme (for native title-bar chrome).</summary>
    public bool Apply(ResourceDictionary appResources)
    {
        var def = Resolve();
        Rgb? accent = null;
        if (_settings.ThemeMode != "Custom")
        {
            // Bundled custom themes carry their own accent; only System/Light/Dark take the user's.
            if (_settings.AccentMode == "Custom") accent = ToRgb(ColorUtil.Parse(_settings.CustomAccentColor));
            else if (SystemAccent.TryGetAccentColor(out var sys)) accent = ToRgb(sys);
        }

        var derived = ThemeDerivation.Derive(def, accent);
        Warnings = derived.Warnings;
        // Once per theme, not on every accent-slider tick.
        if (_lastLogged != def.Name)
            foreach (var w in derived.Warnings) _log.LogInformation("Theme {Name}: {Warning}", def.Name, w);
        _lastLogged = def.Name;

        var dict = new ResourceDictionary();
        foreach (var (key, c) in derived.Tokens)
        {
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            brush.Freeze();
            dict[key] = brush;
        }
        var a = derived.Tokens["Accent"];
        dict["AccentColor"] = Color.FromRgb(a.R, a.G, a.B);

        if (_current is not null) appResources.MergedDictionaries.Remove(_current);
        appResources.MergedDictionaries.Insert(0, dict);
        _current = dict;
        return !derived.IsDark;
    }

    /// <summary>Contrast fixes the active theme needed (empty when it passed as written).</summary>
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>Tokens for a theme tile in Settings, without applying it. Light/Dark take the user's accent like <see cref="Apply"/>.</summary>
    public IReadOnlyDictionary<string, Rgb> Preview(string name)
    {
        var all = AllThemes();
        var def = all.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? all.First(t => t.Name == ThemeCatalog.Dark);
        Rgb? accent = null;
        if (name is ThemeCatalog.Light or ThemeCatalog.Dark)
        {
            if (_settings.AccentMode == "Custom") accent = ToRgb(ColorUtil.Parse(_settings.CustomAccentColor));
            else if (SystemAccent.TryGetAccentColor(out var sys)) accent = ToRgb(sys);
        }
        return ThemeDerivation.Derive(def, accent).Tokens;
    }

    /// <summary>Whether Windows apps are set to light mode (the System tile's preview).</summary>
    public static bool SystemIsLight => SystemUsesLight();

    private ThemeDefinition Resolve()
    {
        var name = _settings.ThemeMode switch
        {
            "Light" => ThemeCatalog.Light,
            "Dark" => ThemeCatalog.Dark,
            "Custom" => string.IsNullOrWhiteSpace(_settings.CustomThemeName) ? ThemeCatalog.DefaultCustom : _settings.CustomThemeName,
            _ => SystemUsesLight() ? ThemeCatalog.Light : ThemeCatalog.Dark, // "System" and unknown values
        };
        var all = AllThemes();
        return all.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? all.First(t => t.Name == ThemeCatalog.DefaultCustom); // a deleted/renamed theme file
    }

    /// <summary>User files first, so a file can replace a bundled theme of the same name.</summary>
    private List<ThemeDefinition> AllThemes()
    {
        var (mine, errors) = ThemeCatalog.LoadFolder(ThemesFolder);
        foreach (var e in errors) _log.LogWarning("Theme file skipped: {Error}", e);
        return [.. mine, .. ThemeCatalog.BuiltIns];
    }

    private static bool SystemUsesLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (k?.GetValue("AppsUseLightTheme") is int v) return v != 0;
        }
        catch { /* default light */ }
        return true;
    }

    private static Rgb ToRgb(Color c) => new(c.R, c.G, c.B);

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce.Dispose();
    }
}
