using TimeTracker.Core.Theming;
using Xunit;

namespace TimeTracker.Tests;

public class ThemeTests
{
    private static ThemeDefinition Seeds(string bg, string surface, string text, string accent, string @base = "dark") => new()
    {
        Name = "T", Base = @base,
        Seeds = new ThemeSeeds { Background = bg, Surface = surface, Text = text, Accent = accent },
    };

    [Fact]
    public void BuiltIns_DeriveEveryToken_AndPassAA()
    {
        Assert.Equal(["Dark", "Light", "Nightshade", "Sunset", "Terminal"], ThemeCatalog.BuiltIns.Select(t => t.Name).Order());
        foreach (var def in ThemeCatalog.BuiltIns)
        {
            var d = ThemeDerivation.Derive(def);
            Assert.All(ThemeDerivation.Tokens, k => Assert.True(d.Tokens.ContainsKey(k), $"{def.Name} lacks {k}"));
            Assert.True(d.Warnings.Count == 0, $"{def.Name}: {string.Join("; ", d.Warnings)}");
        }
    }

    [Fact]
    public void LowContrastText_IsNudgedToAA_AndWarned()
    {
        var d = ThemeDerivation.Derive(Seeds("#202020", "#2A2A2A", "#555555", "#4EA3D6"));
        Assert.True(Rgb.Contrast(d.Tokens["Text"], d.Tokens["Surface"]) >= 4.5);
        Assert.True(Rgb.Contrast(d.Tokens["TextDim"], d.Tokens["Surface"]) >= 4.5);
        Assert.Contains(d.Warnings, w => w.StartsWith("Text adjusted"));
    }

    [Fact]
    public void OverriddenToken_IsKept_EvenWhenItFails()
    {
        var def = Seeds("#FFFFFF", "#FFFFFF", "#111111", "#2D6B8F", "light");
        def.Overrides = new() { ["textfaint"] = "#EEEEEE", ["Nope"] = "#000000", ["Border"] = "red" };
        var d = ThemeDerivation.Derive(def);
        Assert.Equal("#EEEEEE", d.Tokens["TextFaint"].ToString());
        Assert.Contains(d.Warnings, w => w.Contains("TextFaint on Surface"));
        Assert.Contains(d.Warnings, w => w.Contains("\"Nope\""));
        Assert.Contains(d.Warnings, w => w.Contains("overrides.Border"));
    }

    [Fact]
    public void AccentOverride_ReplacesAccent_AndPicksReadableInk()
    {
        var light = ThemeCatalog.BuiltIns.Single(t => t.Name == "Light");
        var yellow = ThemeDerivation.Derive(light, new Rgb(0xFF, 0xD7, 0x00));
        // Yellow on white fails 3:1, so it's darkened until it passes; ink follows the final accent.
        Assert.True(Rgb.Contrast(yellow.Tokens["Accent"], yellow.Tokens["Surface"]) >= 3.0);
        Assert.Contains(yellow.Warnings, w => w.StartsWith("Accent adjusted"));
        Assert.True(Rgb.Contrast(yellow.Tokens["AccentInk"], yellow.Tokens["Accent"]) >= 4.5);
        var navy = ThemeDerivation.Derive(light, new Rgb(0x00, 0x20, 0x60));
        Assert.Equal(Rgb.White, navy.Tokens["AccentInk"]);
    }

    [Theory]
    [InlineData("{", "Not valid JSON")]
    [InlineData("""{"base":"dark","seeds":{}}""", "\"name\"")]
    [InlineData("""{"name":"x","base":"dim","seeds":{}}""", "\"base\"")]
    [InlineData("""{"name":"x","base":"dark","seeds":{"background":"#000","surface":"#111111","text":"#FFFFFF","accent":"#4EA3D6"}}""", "seeds.background")]
    public void Parse_RejectsBadFiles_WithAReadableMessage(string json, string expected)
        => Assert.Contains(expected, Assert.Throws<FormatException>(() => ThemeDefinition.Parse(json)).Message);

    [Fact]
    public void LoadFolder_ReportsBadFiles_AndKeepsGoodOnes()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "good.json"), """{"name":"Mine","base":"light","seeds":{"background":"#EEEEEE","surface":"#FFFFFF","text":"#111111","accent":"#2D6B8F"}}""");
            File.WriteAllText(Path.Combine(dir, "bad.json"), "{}");
            var (themes, errors) = ThemeCatalog.LoadFolder(dir);
            Assert.Equal("Mine", Assert.Single(themes).Name);
            Assert.StartsWith("bad.json:", Assert.Single(errors));
        }
        finally { Directory.Delete(dir, true); }
    }
}
