using System.Text.Json.Nodes;
using TimeTracker.Core;
using Xunit;

namespace TimeTracker.Tests;

public class SettingsMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tt-settings-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public SettingsMigrationTests() => _paths = new AppPaths(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void LegacyFile_IsStampedAndKeepsValues()
    {
        File.WriteAllText(_paths.SettingsFile, """{ "IdleThresholdMinutes": 25, "ThemeMode": "Dark" }""");

        var s = new JsonStore(_paths).LoadSettings();

        Assert.Equal(25, s.IdleThresholdMinutes);
        Assert.Equal("Dark", s.ThemeMode);
        Assert.Equal(SettingsMigration.Current, s.SchemaVersion);
        var saved = JsonNode.Parse(File.ReadAllText(_paths.SettingsFile))!;
        Assert.Equal(SettingsMigration.Current, (int)saved["SchemaVersion"]!);
    }

    [Fact]
    public void CurrentFile_IsNotRewritten()
    {
        var json = new JsonObject { ["SchemaVersion"] = SettingsMigration.Current };
        Assert.False(SettingsMigration.Migrate(json));
    }

    [Fact]
    public void NewerFile_IsLeftAlone()
    {
        var json = new JsonObject { ["schemaversion"] = SettingsMigration.Current + 5 };
        Assert.False(SettingsMigration.Migrate(json));
        Assert.Equal(SettingsMigration.Current + 5, (int)json["schemaversion"]!);
    }

    [Fact]
    public void CorruptFile_IsBackedUpBeforeDefaults()
    {
        File.WriteAllText(_paths.SettingsFile, "{ not json");

        var s = new JsonStore(_paths).LoadSettings();

        Assert.Equal(new Settings().IdleThresholdMinutes, s.IdleThresholdMinutes);
        var backup = Assert.Single(Directory.GetFiles(_dir, "settings.json.bad-*"));
        Assert.Equal("{ not json", File.ReadAllText(backup));
    }
}
