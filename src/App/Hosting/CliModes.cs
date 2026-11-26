using System.Diagnostics;
using System.IO;
using TimeTracker.Core;

namespace TimeTracker.App.Hosting;

/// <summary>Command-line modes that do one job and exit before the app starts. Each returns true
/// when it handled the args (the caller then shuts down).</summary>
public static class CliModes
{
    /// <summary>Turns a second instance of this exe into the updater. Shared with the launch site
    /// (UpdateService) so the two can't drift.</summary>
    public const string UpdateArg = "--update";

    /// <summary><c>--install-claude-hook</c> / <c>--remove-claude-hook</c>: edit Claude Code's settings.json.</summary>
    public static bool TryHandleAiHook(string[] args)
    {
        var install = args.Contains("--install-claude-hook", StringComparer.OrdinalIgnoreCase);
        var remove = args.Contains("--remove-claude-hook", StringComparer.OrdinalIgnoreCase);
        if (!install && !remove) return false;

        var paths = new AppPaths();
        var store = new JsonStore(paths);
        var settings = store.LoadSettings();
        if (install)
        {
            var previous = ClaudeHookInstaller.Install(paths, chain: settings.AiChainedStatusLine);
            if (previous is not null) settings.AiChainedStatusLine = previous;
            settings.AiTrackingEnabled = true;
        }
        else
        {
            ClaudeHookInstaller.Remove(restoreStatusLine: settings.AiChainedStatusLine);
            settings.AiChainedStatusLine = null;
        }
        store.SaveSettings(settings);
        return true;
    }

    /// <summary>
    /// Updater mode, <c>--update &lt;newExe&gt; &lt;pid&gt;</c>: waits for the original process to
    /// exit (releasing its lock on the exe), swaps in the download and relaunches. Must run before
    /// the single-instance mutex, which the exiting instance still holds.
    /// </summary>
    public static bool TryHandleUpdate(string[] args)
    {
        if (args.Length < 3 || !string.Equals(args[0], UpdateArg, StringComparison.OrdinalIgnoreCase))
            return false;

        var newExe = args[1];
        if (int.TryParse(args[2], out var pid) && pid > 0)
        {
            try { using var proc = Process.GetProcessById(pid); proc.WaitForExit(); }
            catch { /* already gone */ }
        }

        var target = Environment.ProcessPath;
        var ok = !string.IsNullOrWhiteSpace(target) && File.Exists(newExe) && TryReplace(target!, newExe);
        TryDelete(newExe);

        if (ok)
        {
            try { Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true }); }
            catch { /* best effort; the update still applied */ }
        }
        return true;
    }

    private static bool TryReplace(string target, string newExe)
    {
        try
        {
            if (File.Exists(target)) File.Replace(newExe, target, null);
            else File.Move(newExe, target);
            return true;
        }
        catch { return false; }
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
