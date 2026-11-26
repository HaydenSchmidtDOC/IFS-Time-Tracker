using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using Microsoft.Extensions.Logging;
using TimeTracker.App.Hosting;
using TimeTracker.Core;

namespace TimeTracker.App.Services;

/// <summary>Checks GitHub Releases for a newer build, prompts, downloads and hands off to the
/// <c>--update</c> instance (see <see cref="CliModes"/>). Settings are only touched on the UI thread.</summary>
public sealed class UpdateService(Settings settings, JsonStore store, IUiDispatcher ui, PromptService prompts, ILogger<UpdateService> log)
{
    // Public repo, so the releases/latest download URL needs no auth.
    private const string Owner = "HaydenSchmidtDOC";
    private const string Repo = "IFS-Time-Tracker";
    private static readonly HttpClient Http = new();

    /// <summary>Raised on the UI thread when an update has been launched and the app must quit.</summary>
    public event Action? QuitRequested;

    /// <summary>Short status for Settings ("You're up to date." etc.). Null until a check runs.</summary>
    public string? LastResult { get; private set; }

    /// <summary>Call from the UI thread. When <paramref name="force"/> is false the check runs at
    /// most once a day; Settings' "Check now" passes true.</summary>
    public async Task<string?> CheckAsync(bool force)
    {
        if (!force && settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromDays(1))
            return LastResult;

        settings.LastUpdateCheckUtc = DateTime.UtcNow;
        store.SaveSettings(settings);

        var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        var info = await Task.Run(() => new UpdateChecker(Http, Owner, Repo).CheckAsync()).ConfigureAwait(false);

        if (info is null) return LastResult = "Couldn't reach the update server.";
        if (!UpdateMetadata.IsNewer(current, info.Version)) return LastResult = "You're up to date.";
        if (settings.SkippedUpdateVersion is { } skipped
            && UpdateMetadata.TryParseVersion(skipped, out var skippedV) && skippedV == info.Version)
            return LastResult = $"v{info.Version} available (skipped).";

        LastResult = $"v{info.Version} available.";
        log.LogInformation("Update {Version} available", info.Version);
        var choice = await (await ui.InvokeAsync(() => UpdatePrompt.AskAsync(prompts, info)).ConfigureAwait(false)).ConfigureAwait(false);
        switch (choice)
        {
            case UpdateChoice.UpdateNow:
                await ApplyAsync(info).ConfigureAwait(false);
                break;
            case UpdateChoice.SkipVersion:
                await ui.InvokeAsync(() =>
                {
                    settings.SkippedUpdateVersion = info.Version.ToString();
                    store.SaveSettings(settings);
                    return true;
                }).ConfigureAwait(false);
                break;
        }
        return LastResult;
    }

    /// <summary>The running exe is locked, so a second instance swaps the file after we exit.</summary>
    private async Task ApplyAsync(UpdateInfo info)
    {
        var tmp = await Task.Run(() => new UpdateInstaller(Http).DownloadAsync(info)).ConfigureAwait(false);
        if (tmp is null)
        {
            log.LogWarning("Update download failed for {Version}", info.Version);
            await ShowAsync("Update failed", "The update couldn't be downloaded. Please try again later.");
            return;
        }

        var target = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(target)) { CliModes.TryDelete(tmp); return; }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target, UseShellExecute = true,
                Arguments = $"{CliModes.UpdateArg} \"{tmp}\" {Environment.ProcessId}",
            });
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Couldn't start the updater");
            CliModes.TryDelete(tmp);
            await ShowAsync("Update failed", "The updater couldn't be started. Please try again later.");
            return;
        }

        await ui.InvokeAsync(() => { QuitRequested?.Invoke(); return true; }).ConfigureAwait(false);
    }

    private Task ShowAsync(string title, string message)
        => ui.InvokeAsync(() => InfoPrompt.Show(title, message));
}
