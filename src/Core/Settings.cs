namespace TimeTracker.Core;

/// <summary>One output column in the IFS export: the header IFS expects, and where its value comes from.</summary>
public sealed class MappingEntry
{
    /// <summary>The exact column header IFS expects in the CSV.</summary>
    public string Header { get; set; } = "";

    /// <summary>
    /// Internal field token to pull the value from: Date, ProjectCode, Asn, ProjectName,
    /// StartLocal, EndLocal, DurationSeconds, DurationHours, Notes. A literal value can be
    /// emitted with the "=literal" form (e.g. "=DOC" to hard-code a column).
    /// </summary>
    public string Field { get; set; } = "";
}

/// <summary>
/// User settings, persisted to <c>data/settings.json</c>. Covers the configurable
/// IFS export mapping, idle behaviour, and where data lives.
/// </summary>
public sealed class Settings
{
    /// <summary>Shape version of settings.json; see <see cref="SettingsMigration"/>.</summary>
    public int SchemaVersion { get; set; } = SettingsMigration.Current;

    /// <summary>
    /// Optional override for the data folder. When null/empty, the folder next to the
    /// executable (this OneDrive repo's <c>data\</c>) is used so it syncs automatically.
    /// </summary>
    public string? DataFolderOverride { get; set; }

    /// <summary>Minutes of no input (or a lock) before the idle prompt is offered on return.</summary>
    public int IdleThresholdMinutes { get; set; } = 10;

    /// <summary>Whether to prompt for an optional note when a block ends.</summary>
    public bool PromptForNote { get; set; } = true;

    /// <summary>Show the always-on-top pill.</summary>
    public bool PillVisible { get; set; } = true;

    /// <summary>Show the system-tray icon.</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>
    /// Start with the main window not shown on screen rather than shown. What "not shown" means
    /// depends on <see cref="MinimizeAppOnly"/>: when that's on (the default), the window is
    /// still created minimised to the taskbar, so there's always a click-to-restore path even
    /// with the pill/tray both off; when it's off, the window is skipped entirely (tray/pill
    /// only, no taskbar entry) — the original behaviour, for users who deliberately want no
    /// window-based way back in.
    /// </summary>
    public bool StartMinimized { get; set; } = false;

    /// <summary>Show each project's ASN next to its title in the main window's list.</summary>
    public bool ShowAsnInMainList { get; set; } = false;

    /// <summary>Hours a normal working day aims for: the Today meter and the Reports target line.</summary>
    public double DailyTargetHours { get; set; } = 7.5;

    /// <summary>Skip animations (switcher slides) even when Windows has them on.</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>Show milliseconds on the main window's running timer.</summary>
    public bool ShowTimerMilliseconds { get; set; } = false;

    /// <summary>
    /// Hide the main window's title-bar close (✕) button, leaving only minimise — defaults to on
    /// since closing that window just hides it (see MainWindow's HideToTray_Click), and users who
    /// then also have the pill and/or tray icon turned off have no obvious way back short of
    /// relaunching the app. Minimise (which always leaves a taskbar button behind) still works
    /// regardless of this setting. Main window only — the timesheet and Settings windows keep
    /// their own close buttons. Also changes what StartMinimized means at launch — see its own
    /// remarks.
    /// </summary>
    public bool MinimizeAppOnly { get; set; } = true;

    /// <summary>
    /// IFS export column mapping, in output column order. Refine the headers once a real
    /// IFS timesheet export is available — this is a settings edit, not a code change.
    /// </summary>
    public List<MappingEntry> IfsExportMapping { get; set; } = new()
    {
        new() { Header = "Project ID",   Field = "ProjectCode" },
        new() { Header = "Activity Seq", Field = "Asn" },
        new() { Header = "Date",         Field = "Date" },
        new() { Header = "Hours",        Field = "DurationHours" },
        new() { Header = "Note",         Field = "Notes" },
    };

    /// <summary>Date format used in the exported "Date" column.</summary>
    public string ExportDateFormat { get; set; } = "yyyy-MM-dd";

    /// <summary>
    /// Timesheet chart display-only threshold (hours): a day's project segments below this are
    /// folded into one neutral "Other" bar segment (tooltip shows the exact breakdown) so a day
    /// touching many small projects doesn't turn into a wall of slivers. 0 disables folding —
    /// every segment always shows individually. Never affects recorded data or the IFS export,
    /// only how the chart draws it.
    /// </summary>
    public double ChartMinSegmentHours { get; set; } = 0.25;

    /// <summary>
    /// Timesheet chart display-only grouping: when true (default), every session for a project
    /// on a given day is summed into one bar segment, regardless of gaps or notes — the original
    /// behaviour. When false, only strictly back-to-back sessions (nothing else logged between
    /// them) with the same note collapse together; the same project touched again later in the
    /// day, or with a different note, gets its own separate segment in the stack. Never affects
    /// recorded data or the IFS export, only how the chart draws it.
    /// </summary>
    public bool ChartMergeAllSessions { get; set; } = true;

    /// <summary>Which timesheet view ("Bar"/hours-totalled or "Calendar"/24h time-of-day) was
    /// last selected via the in-window toggle — written every time it's switched, so the next
    /// open just resumes wherever the previous session left off, rather than a manually
    /// configured fixed default.</summary>
    public string DefaultTimesheetView { get; set; } = "Bar";

    /// <summary>Project view only: when true, every session for a project this month merges into
    /// one block; when false (default), each session is its own block. Independent of
    /// <see cref="ChartMergeAllSessions"/>, which drives the Totals view.</summary>
    public bool ProjectViewMergeSessions { get; set; } = false;

    /// <summary>
    /// Calendar-view dragging snaps to the nearest this-many minutes — covers resizing a block's
    /// top/bottom edge, moving a whole block, and drawing a new one via drag-to-add, all with the
    /// one shared granularity rather than each having its own. Purely an editing aid — has no
    /// effect on the bar view or anything already recorded.
    /// </summary>
    public int DragSnapMinutes { get; set; } = 5;

    /// <summary>Timesheet layers: empty weekend days, and the AI sessions lane.</summary>
    public bool TimesheetWeekends { get; set; } = false;
    public bool TimesheetAiLane { get; set; } = false;

    /// <summary>
    /// When a Times-mode add cleanly spans one or more whole existing blocks (see
    /// AddTimeDialog.TryParseTimesMode), it's split into separate entries around them — but a gap
    /// too short to bother with (e.g. two existing blocks a minute apart) is just absorbed rather
    /// than becoming its own sliver row. This is that "too short" threshold, in minutes. 0 turns
    /// it off — every non-zero gap becomes its own entry.
    /// </summary>
    public int MinSplitBlockMinutes { get; set; } = 5;

    /// <summary>False until the first-run onboarding prompt ("Start tutorial?") has been shown,
    /// so it only ever appears once per install — a fresh install has no settings.json at all,
    /// which deserializes this to its default (false), giving a clean first-run signal with no
    /// separate version/marker file needed (see JsonStore.LoadSettings). Set true the moment the
    /// prompt is shown (whether the user starts or skips the tour), not on tour completion, so a
    /// crash mid-tour can never cause it to re-nag on the next launch. The Settings window's own
    /// "Start tutorial" button re-runs the tour on demand regardless of this flag.</summary>
    public bool OnboardingPromptShown { get; set; } = false;

    /// <summary>App version (major.minor.build) the release-notes popup last ran for — empty on
    /// installs from before this existed. Compared against the running version on startup so the
    /// notes show once per update.</summary>
    public string LastSeenVersion { get; set; } = "";

    /// <summary>
    /// Which theme the app is skinned with: "Light", "Dark", "System" (follow Windows'
    /// light/dark setting live), or "Custom" (one of the bundled full-palette themes named by
    /// <see cref="CustomThemeName"/>). Defaults to "System" so installs from before this setting
    /// existed keep behaving exactly as they always did.
    /// </summary>
    public string ThemeMode { get; set; } = "System";

    /// <summary>
    /// Where the app's accent colour (highlights, primary buttons, selected state) comes from:
    /// "System" (the live Windows accent colour, as before) or "Custom" (
    /// <see cref="CustomAccentColor"/>, picked via the hue slider in Settings). Ignored when
    /// <see cref="ThemeMode"/> is "Custom" — those bundled themes carry their own accent.
    /// </summary>
    public string AccentMode { get; set; } = "System";

    /// <summary>The user's own accent colour, as hex, used when <see cref="AccentMode"/> is
    /// "Custom". Kept around even while AccentMode is "System" so switching back to Custom
    /// restores whatever hue was last picked, same as a project's colour never resets itself.</summary>
    public string CustomAccentColor { get; set; } = "#2D6B8F";

    /// <summary>Theme used when <see cref="ThemeMode"/> is "Custom": a bundled one (Nightshade,
    /// Sunset, Terminal) or the name of a file in the themes folder.</summary>
    public string CustomThemeName { get; set; } = "Nightshade";

    /// <summary>Quick switcher presentation: "List" (full list, highlight slides, stops at the
    /// ends) or "Rolling" (fixed centre highlight, wraps around).</summary>
    public string QuickSwitcherStyle { get; set; } = "List";

    /// <summary>Ctrl+Alt+mouse wheel opens the quick switcher anywhere (a low-level mouse hook).</summary>
    public bool WheelSwitcherEnabled { get; set; } = true;

    /// <summary>
    /// Whether to check GitHub Releases for a newer build. When on (the default), the app checks
    /// at most once per day (see <see cref="LastUpdateCheckUtc"/>) and offers to update if a newer
    /// version exists. When off, no network call is made at all.
    /// </summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// UTC instant of the last update check, used to throttle checks to at most once per day so a
    /// launch doesn't hit the network every time. Null until the first check.
    /// </summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>
    /// A version the user chose to skip ("Skip this version" in the update prompt). The app won't
    /// offer that version again, but will still offer anything newer. Empty/null means nothing is
    /// skipped.
    /// </summary>
    public string? SkippedUpdateVersion { get; set; }

    /// <summary>Master switch for AI session tracking (hook receiver + cost records).</summary>
    public bool AiTrackingEnabled { get; set; } = true;

    /// <summary>Endpoint classes whose Claude sessions are recorded: "Anthropic", "Foundry", "Local",
    /// "Other". Sessions on any other endpoint are ignored entirely.</summary>
    public List<string> AiEndpointsToTrack { get; set; } = new() { "Anthropic", "Foundry", "Local" };

    /// <summary>"host" or "host:port" -> endpoint class, for declaring what a known proxy fronts
    /// (e.g. "127.0.0.1:42515" -> "Foundry"). Checked before the built-in rules.</summary>
    public Dictionary<string, string> AiEndpointOverrides { get; set; } = new();

    /// <summary>An existing statusline command to keep running; the cost reporter passes the
    /// statusline JSON through to it and prints its output.</summary>
    public string? AiChainedStatusLine { get; set; }

    /// <summary>When on, the project picked for a new AI session is remembered against its working
    /// directory (<see cref="AiDirectoryProjects"/>) and later sessions there skip the picker.</summary>
    public bool AiRememberDirectory { get; set; } = true;

    /// <summary>Normalised working directory (see <c>App.AiDirKey</c>) -> project Id. Kept while the
    /// setting is off, just not read or written.</summary>
    public Dictionary<string, string> AiDirectoryProjects { get; set; } = new();
}
