using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TimeTracker.App.Hosting;
using TimeTracker.App.Services;
using TimeTracker.Core.Timesheet;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TimeTracker.App.Interop;
using TimeTracker.App.Tutorial;
using TimeTracker.App.UI;
using TimeTracker.Core;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace TimeTracker.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;

    private IHost? _host;
    private ILogger _logger = NullLogger.Instance;
    public IServiceProvider Services => _host!.Services;
    public UpdateService Updates { get; private set; } = null!;
    public ThemeService Themes { get; private set; } = null!;
    public PromptService Prompts { get; private set; } = null!;
    public TimesheetEditor Editor { get; private set; } = null!;
    private IUiDispatcher _ui = null!;

    public AppPaths Paths { get; private set; } = null!;
    public JsonStore Store { get; private set; } = null!;
    public CsvLog Log { get; private set; } = null!;
    public Settings Settings { get; private set; } = null!;
    public TrackerService Tracker { get; private set; } = null!;
    public AiSessionService AiSessions { get; private set; } = null!;
    private AiPipeServer? _aiPipe;
    public IfsExporter Exporter { get; private set; } = null!;

    private HotKeyManager _hotkeys = null!;
    private IdleWatcher _idle = null!;
    private ITickSource _ticks = null!;

    private WinForms.NotifyIcon _tray = null!;
    private WinForms.ContextMenuStrip _menu = null!;
    private Drawing.Icon? _trayIcon;
    private TrayFlyout? _flyout;
    private MouseWheelHook? _wheel;

    private MainWindow _main = null!;
    private PillWindow _pill = null!;
    private SwitcherWindow? _switcher;
    private SwitcherWindow? _aiPicker;
    private readonly Queue<AiSession> _aiPickQueue = new();
    private TimesheetWindow? _timesheets;

    /// <summary>Fires once a second so open windows can repaint the running timer.</summary>
    public event Action? Tick;
    /// <summary>Fires when tracking state changes (start/switch/stop, project edits).</summary>
    public event Action? StateChanged;
    /// <summary>Fires when Windows' theme/accent colour actually changes (see
    /// OnSystemUserPreferenceChanged). Most themed colours are DynamicResource lookups that pick
    /// this up on their own for free; this is only for the handful of spots that instead cache a
    /// FindResource'd brush on a persistent (Hide/Show-reused, not recreated) window and only
    /// repaint it on their own existing refresh cadence — e.g. PillWindow's idle-dot fallback
    /// colour, which otherwise wouldn't repaint until the next actual start/stop/switch.</summary>
    public event Action? ThemeChanged;

    public static new App Current => (App)Application.Current;

    /// <summary>True once Quit has been chosen — lets MainWindow tell "hide to tray" from a real exit.</summary>
    public bool IsQuitting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Before the single-instance mutex: the exiting instance still holds it during an update.
        if (CliModes.TryHandleUpdate(e.Args) || CliModes.TryHandleAiHook(e.Args)) { Shutdown(); return; }

        // Last-resort safety net: WPF kills the whole process on any unhandled exception on the
        // UI thread by default, with no dialog and nothing to diagnose from afterwards. For a
        // time tracker that's a real cost beyond the crash itself — an active tracking session
        // dies with it. Logging + staying open trades "might be in a slightly odd state" for
        // "definitely didn't just lose your running timer", which is the right side to err on
        // here; it isn't a substitute for fixing the underlying bug.
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _instanceMutex = new Mutex(true, "TimeTracker.SingleInstance", out bool isNew);
        _ownsInstanceMutex = isNew;
        // When another instance already holds the mutex, .NET does NOT grant this thread
        // ownership even though initiallyOwned:true was requested — ReleaseMutex() must not
        // be called on it later (OnExit), or it throws on this duplicate-launch path.
        if (!isNew) { Shutdown(); return; }

        Paths = new AppPaths();
        Store = new JsonStore(Paths);
        Settings = Store.LoadSettings();
        if (!string.IsNullOrWhiteSpace(Settings.DataFolderOverride))
        {
            Paths = new AppPaths(Settings.DataFolderOverride);
            Store = new JsonStore(Paths);
            Settings = Store.LoadSettings(); // re-read from the override folder's own settings.json,
                                              // not the bootstrap copy next to the exe that only
                                              // told us where to look
        }

        // Never let a settings combination leave the app with literally no visible surface —
        // no tray icon, no pill, and a hidden main window would be unrecoverable without killing
        // the process from Task Manager.
        if (Settings.StartMinimized && !Settings.ShowTrayIcon && !Settings.PillVisible)
            Settings.StartMinimized = false;

        _host = AppHost.Build(Paths, Store, Settings, Dispatcher);
        var sp = _host.Services;
        _logger = sp.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("Starting {Version}", Assembly.GetExecutingAssembly().GetName().Version);
        _ui = sp.GetRequiredService<IUiDispatcher>();

        Themes = sp.GetRequiredService<ThemeService>();
        Prompts = sp.GetRequiredService<PromptService>();
        IsLightTheme = Themes.Apply(Resources);
        Themes.FilesChanged += ApplyThemeAndAccent;
        // Windows > Personalization changes (General = light/dark, Color = accent). Every themed
        // colour is a DynamicResource lookup, so swapping the token dictionary re-skins everything.
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        Log = sp.GetRequiredService<CsvLog>();
        Tracker = sp.GetRequiredService<TrackerService>();
        Exporter = sp.GetRequiredService<IfsExporter>();
        Editor = sp.GetRequiredService<TimesheetEditor>();
        Updates = sp.GetRequiredService<UpdateService>();
        Updates.QuitRequested += QuitApp;

        AiSessions = sp.GetRequiredService<AiSessionService>();
        AiSessions.SessionStarted += s => _ui.Post(() => { _aiPickQueue.Enqueue(s); ShowNextAiPick(); });
        if (Settings.AiTrackingEnabled)
        {
            try
            {
                var previous = ClaudeHookInstaller.Install(Paths, chain: Settings.AiChainedStatusLine);
                if (previous is not null) { Settings.AiChainedStatusLine = previous; Store.SaveSettings(Settings); }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Claude hook install failed"); /* the toggle surfaces the error */ }
        }
        _aiPipe = new AiPipeServer(msg =>
        {
            try
            {
                AiSessions.Handle(msg);
                if (msg.Kind == "start") AiSessions.RefreshFromTranscript(msg.Provider, msg.SessionId);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Bad AI hook message"); /* must never take the app down */ }
        });
        _aiPipe.Start();

        Tracker.Changed += () => { UpdateTray(); StateChanged?.Invoke(); };
        Tracker.StartRefused += collision => InfoPrompt.Show("Can't start tracking", CollisionMessage(collision, ended: false));
        // No LiveSessionCollided subscription here (unlike StartRefused above) — that fires only
        // AFTER the block is already banked, too late to fold a note-prompt into the same window.
        // CheckForLiveCollisionWithPrompt below drives that flow directly instead.

        BuildTray();

        _main = new MainWindow();
        _pill = new PillWindow();
        if (Settings.PillVisible) _pill.Show();
        // Popup blur overlay created up front so the first popup doesn't pay for it.
        Dispatcher.BeginInvoke(BackdropBlur.Prewarm, DispatcherPriority.ApplicationIdle);

        _hotkeys = new HotKeyManager();
        _hotkeys.Register(ModifierKeys.Control, Key.Up, OpenSwitcher);
        _hotkeys.Register(ModifierKeys.Control, Key.Down, OpenSwitcher);
        ApplyWheelHook();

        _idle = new IdleWatcher(() => Tracker.IsRunning, Settings.IdleThresholdMinutes);
        _idle.IdleEnded += OnIdleEnded;
        _idle.Start();

        _ticks = sp.GetRequiredService<ITickSource>();
        // Checked first, before Tick fires — if it stops the session, everything Tick refreshes
        // (pill, timesheet, tray) should already see the post-stop state, not lag a tick behind.
        _ticks.Tick += () => { CheckForLiveCollisionWithPrompt(); Tick?.Invoke(); UpdateTrayTooltip(); };

        UpdateTray();
        if (!Settings.StartMinimized) ShowMainWindow();
        // StartMinimized + MinimizeAppOnly together: still show the window, just minimised —
        // so it lands on the taskbar with a click-to-restore path — rather than skipping Show()
        // entirely (which leaves no taskbar entry at all, only reachable via pill/tray). See both
        // settings' own remarks. WindowState is set BEFORE Show() — set the other way around,
        // Show() briefly draws the window centred at full size first and only minimises it a
        // frame later, flashing on screen for an instant; setting it first makes the window go
        // straight from nothing to minimised.
        else if (Settings.MinimizeAppOnly)
        {
            _main.WindowState = WindowState.Minimized;
            _main.Show();
        }

        // Exactly once per install (a fresh one has no settings.json at all, so this defaults to
        // false — see OnboardingPromptShown's own remarks). Flipped true the moment the prompt is
        // SHOWN, not once the tour finishes, so a crash mid-tour can never cause it to re-nag on
        // the next launch. Force main on screen first regardless of StartMinimized — there'd
        // otherwise be nothing for the first arrow to point at, and no visible window for the
        // welcome popup itself to sit in front of.
        bool firstRun = !Settings.OnboardingPromptShown;
        if (firstRun)
        {
            ShowMainWindow();
            Settings.OnboardingPromptShown = true;
            Store.SaveSettings(Settings);
            if (WelcomePrompt.Ask()) StartTutorial();
        }

        ShowReleaseNotesIfUpdated(firstRun);

        // Update check — fire-and-forget so startup never blocks on the network. Gated by the
        // setting and throttled to at most once a day (see UpdateService.CheckAsync). Runs after the
        // main window is up so any prompt appears in front of a visible app.
        if (Settings.CheckForUpdates)
            _ = Updates.CheckAsync(force: false);
    }

    /// <summary>First launch after an update: shows that version's CHANGELOG section once. A fresh
    /// install just records the version (the welcome tour is its intro), and a version with no
    /// changelog section is recorded silently.</summary>
    private void ShowReleaseNotesIfUpdated(bool firstRun)
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        if (v is null) return;
        string current = $"{v.Major}.{v.Minor}.{v.Build}";
        if (Settings.LastSeenVersion == current) return;

        Settings.LastSeenVersion = current;
        Store.SaveSettings(Settings);
        if (firstRun) return;

        try
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("CHANGELOG.md");
            if (stream is null) return;
            using var reader = new StreamReader(stream);
            var notes = ReleaseNotes.Extract(reader.ReadToEnd(), current);
            if (notes is not null) ReleaseNotesPrompt.Show(current, notes);
        }
        catch { /* a notes popup must never stop the app starting */ }
    }

    /// <summary>Runs the guided tour — the single entry point for both the first-run welcome
    /// prompt above and the Settings window's own "Start tutorial" button.</summary>
    public void StartTutorial() => new TutorialController().Start();

    /// <summary>The persistent main window instance — internal accessor so TutorialController can
    /// resolve its named elements (buttons, project list) as arrow targets without a public
    /// Show/Hide-only surface getting in the way.</summary>
    internal MainWindow MainWindowRef => _main;

    /// <summary>Lazily creates (but does not show) the timesheet window — same "??=" OpenTimesheets
    /// already uses below, exposed separately so TutorialController can resolve its named elements
    /// (view toggle, settings button, chart host, ...) as arrow targets. Actually making it VISIBLE
    /// is still only ever done through OpenTimesheets (see TutorialController.EnsureHostVisible),
    /// so its open animation stays the one and only place that happens.</summary>
    internal TimesheetWindow EnsureTimesheets() => _timesheets ??= new TimesheetWindow();

    /// <summary>Whether the timesheet window (rather than the main window) is the one currently on
    /// screen — lets TutorialController correctly reverse an open when stepping back to a
    /// MainWindow step.</summary>
    internal bool IsTimesheetsVisible => _timesheets is { IsVisible: true };

    // ---------------- theme ----------------

    /// <summary>Whether the app resolved to the light theme — consulted by windows (the
    /// timesheet view) that need to match their native OS chrome to it.</summary>
    public bool IsLightTheme { get; private set; } = true;

    /// <summary>Re-skins the whole app right now: reloads the theme dictionary and accent
    /// override per current Settings, and refreshes every open window's native title-bar chrome
    /// to match. Called both by the live OS-preference-changed handler below and by
    /// SettingsWindow after Save, so a manual theme/accent change takes effect immediately, the
    /// same way every other setting in that window does.</summary>
    public void ApplyThemeAndAccent()
    {
        IsLightTheme = Themes.Apply(Resources);
        foreach (Window w in Windows)
        {
            if (!w.IsLoaded) continue;
            try { DarkTitleBar.Apply(new WindowInteropHelper(w).Handle, !IsLightTheme); }
            catch (InvalidOperationException) { /* handle not yet created — nothing to re-skin */ }
        }
        ThemeChanged?.Invoke();
    }

    /// <summary>Re-skins the whole app the moment Windows' theme/accent colour actually changes,
    /// rather than only picking it up on the next launch. SystemEvents raises this off the UI
    /// thread (its own message-only window), so the work is marshalled back. Safe in every mode:
    /// ThemeService only reads the OS theme/accent when Settings say "System".</summary>
    private void OnSystemUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color) return;
        Dispatcher.BeginInvoke(ApplyThemeAndAccent);
    }

    // ---------------- tray ----------------

    private void BuildTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Text = "IFS Time Tracker",
            Visible = Settings.ShowTrayIcon,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) ToggleFlyout(null); };
        _tray.DoubleClick += (_, _) => { _flyout?.Close(); ShowMainOrTimesheets(); };
        _menu = BuildMenu();
        _tray.ContextMenuStrip = _menu;
    }

    /// <summary>The right-click menu shared by the tray icon and the pill, painted with theme tokens.</summary>
    private WinForms.ContextMenuStrip BuildMenu()
    {
        var menu = new WinForms.ContextMenuStrip { Renderer = new ThemedMenuRenderer(), ShowImageMargin = false };
        var startStop = new WinForms.ToolStripMenuItem("Stop", null, (_, _) => { if (Tracker.IsRunning) StopWithPrompt(); else ResumeLast(); });
        var pill = new WinForms.ToolStripMenuItem("Hide pill", null, (_, _) => SetPillVisible(!Settings.PillVisible));
        menu.Items.Add("Open TimeTracker", null, (_, _) => ShowMainOrTimesheets());
        menu.Items.Add("Switch project…", null, (_, _) => OpenSwitcher());
        menu.Items.Add("Timesheets", null, (_, _) => OpenTimesheets());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(startStop);
        menu.Items.Add(pill);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => QuitApp());
        menu.Opening += (_, _) =>
        {
            startStop.Text = Tracker.IsRunning ? "Stop" : Tracker.LastActive is { } last ? $"Resume {last.Code}" : "Start";
            startStop.Enabled = Tracker.IsRunning || Tracker.LastActive is not null;
            pill.Text = Settings.PillVisible ? "Hide pill" : "Show pill";
            menu.ForeColor = ThemedMenuRenderer.Token("Text");
        };
        return menu;
    }

    /// <summary>Pill right-click: the same menu as the tray icon, at the cursor.</summary>
    public void ShowContextMenu() => _menu.Show(WinForms.Cursor.Position);

    /// <summary>Open the flyout next to anchor (physical pixels; the cursor when null), or close it if open.</summary>
    public void ToggleFlyout(Drawing.Rectangle? anchor)
    {
        if (_flyout is not null) { _flyout.Close(); return; }
        // The click that just closed it by taking focus away shouldn't reopen it.
        if ((DateTime.UtcNow - TrayFlyout.LastDeactivatedUtc).TotalMilliseconds < 300) return;
        var c = WinForms.Cursor.Position;
        _flyout = new TrayFlyout(anchor ?? new Drawing.Rectangle(c.X, c.Y, 1, 1));
        _flyout.Closed += (_, _) => _flyout = null;
        _flyout.Show();
    }

    private void UpdateTray()
    {
        var color = Tracker.Active is { } p ? ColorUtil.ToDrawing(p.Color) : Drawing.Color.Gray;
        var newIcon = TrayIconFactory.Create(color, Tracker.IsRunning);
        _tray.Icon = newIcon;
        _trayIcon?.Dispose();
        _trayIcon = newIcon;
        UpdateTrayTooltip();
    }

    private void UpdateTrayTooltip()
    {
        string text;
        if (Tracker.IsRunning && Tracker.Active is { } p)
            text = $"{p.Code} · ASN {p.Asn}\n{FormatElapsed(Tracker.CurrentElapsedSeconds)}";
        else
            text = "IFS Time Tracker — stopped";
        // NotifyIcon.Text is capped at 63 chars.
        _tray.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>Shared wording for both tracking-collision moments — same facts, phrased for
    /// whichever triggered it. The refused-start case (ended: false, see Tracker.StartRefused)
    /// always shows as its own InfoPrompt; the auto-stopped case (ended: true) is normally folded
    /// into NotePrompt's own explanation line instead (see CheckForLiveCollisionWithPrompt) and
    /// only shows as a standalone InfoPrompt when note-prompting is turned off.</summary>
    private string CollisionMessage(TimeBlock collision, bool ended)
    {
        var p = Tracker.FindByBlock(collision);
        string who = p is not null
            ? (string.IsNullOrWhiteSpace(p.Name) ? p.Code : $"{p.Code} · {p.Name}")
            : collision.ProjectCode;
        return ended
            ? $"Recording reached an already-logged {who} entry at {collision.StartLocal:HH:mm}, so it was stopped there automatically."
            : $"You already have {who} logged for {collision.StartLocal:HH:mm}–{collision.EndLocal:HH:mm} today.";
    }

    public static string FormatElapsed(long seconds)
        => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss");

    // ---------------- coordination ----------------

    public void ShowMainWindow()
    {
        // WindowState is restored BEFORE Show() — see the StartMinimized remarks above for why
        // the other order is a problem: with WindowStyle="None" + SizeToContent="Height", calling
        // Show() while still Minimized realizes the window at its native minimized (taskbar-icon)
        // geometry, and the SizeToContent re-layout that follows the WindowState flip doesn't
        // always correct it back to full width — leaving the window visibly stuck tiny.
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Show();
        // Deferred (not called inline): CloseTimesheets passes this method itself as
        // AnimateCloseTo's onDone, which hides the timesheet window immediately afterward in the
        // SAME synchronous callback — running this once the dispatcher queue is idle guarantees
        // it's the last word, after that Hide() (and anything else already queued) has finished.
        // ForceForeground (not Activate()/Topmost-toggle — both tried, neither reliable) — see
        // its own remarks for why plain SetForegroundWindow calls were being silently ignored.
        _main.Dispatcher.BeginInvoke(new Action(() =>
        {
            ForceForeground.Apply(new WindowInteropHelper(_main).Handle);
            _main.Focus();
        }), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Entry point for the pill's double-click/right-click and the tray icon's
    /// double-click/"Open" — the main window and the timesheet window are meant to never be open
    /// at the same time (see OpenTimesheets/CloseTimesheets), so this brings whichever of the two
    /// is already the active surface forward instead of unconditionally showing the main window,
    /// which would otherwise pop it up on top of an open timesheet view that's then left stranded
    /// behind it (and re-clicking "Timesheets" in the main window just re-activates the same
    /// already-visible timesheet window instead of doing anything visible).</summary>
    public void ShowMainOrTimesheets()
    {
        if (_timesheets is { IsVisible: true } ts)
        {
            // Order matters — see ShowMainWindow's remarks.
            if (ts.WindowState == WindowState.Minimized) ts.WindowState = WindowState.Normal;
            ts.Show();
            // Deferred + ForceForeground — see ShowMainWindow's remarks.
            ts.Dispatcher.BeginInvoke(new Action(() =>
            {
                ForceForeground.Apply(new WindowInteropHelper(ts).Handle);
                ts.Focus();
            }), DispatcherPriority.ApplicationIdle);
            return;
        }
        ShowMainWindow();
    }

    /// <summary>Start or switch to a project, prompting for a note on any block being ended.</summary>
    public void StartOrSwitch(Project project) => EndThen(project);

    public void StopWithPrompt() => EndThen(null);

    // While a note prompt is open, further start/stop requests don't stack more prompts: the
    // latest request is remembered and carried out once the note is answered.
    private bool _askingNote;
    private Project? _nextAfterNote;

    /// <summary>Ends the live block (asking for its note) and then starts next, or stops when next is null.</summary>
    private async void EndThen(Project? next)
    {
        _nextAfterNote = next;
        if (_askingNote) return;
        if (Tracker.IsRunning && Tracker.Active is { } ending && ending.Id != next?.Id)
        {
            string note;
            _askingNote = true;
            try { note = await MaybeAskNoteAsync(ending); }
            finally { _askingNote = false; }
            next = _nextAfterNote;
            // Ended some other way while the prompt was open (collision, idle discard): nothing to attach to.
            if (Tracker.Active?.Id != ending.Id) note = "";
            if (next is null) Tracker.Stop(note);
            else Tracker.StartOrSwitch(next, note);
        }
        else if (next is null) Tracker.Stop();
        else Tracker.StartOrSwitch(next);
    }

    /// <summary>Resume the last project (pill Start toggle when stopped).</summary>
    public void ResumeLast() => Tracker.ResumeLast();

    /// <summary>Prompt for an optional note if Settings.PromptForNote is on, else "". Internal
    /// (not private) so other flows that bank a block outside the normal start/switch/stop path
    /// — e.g. AddTimeDialog's manual entry — go through the same configured behaviour.</summary>
    internal string MaybeAskNote(Project ending)
    {
        if (!Settings.PromptForNote) return "";
        return NotePrompt.Ask(ending) ?? "";
    }

    private async Task<string> MaybeAskNoteAsync(Project ending)
        => Settings.PromptForNote ? await NotePrompt.AskAsync(ending) ?? "" : "";

    /// <summary>Runs once a second (see the _uiTimer.Tick hookup) to notice a live session that's
    /// grown into an existing block ahead of it, and — unlike the old CheckForLiveCollision, which
    /// stopped it with an empty note before anyone could react — gives the same note-prompting
    /// chance a normal Stop gets first. When notes are enabled, that's ONE window doing double
    /// duty: NotePrompt's explanation line is swapped for the collision explanation instead of a
    /// separate "Session ended" popup stacking on top. Notes off skips straight to the plain
    /// heads-up, since there's nothing to collect.</summary>
    private bool _collisionPrompting;

    private async void CheckForLiveCollisionWithPrompt()
    {
        if (_collisionPrompting || Tracker.PeekLiveCollision() is not { } collision) return;
        string note = "";
        if (Settings.PromptForNote && Tracker.Active is { } ending)
        {
            _collisionPrompting = true;
            try { note = await NotePrompt.AskAsync(ending, CollisionMessage(collision, ended: true), PromptPriority.High) ?? ""; }
            finally { _collisionPrompting = false; }
            // Stopped or switched while the prompt was open: the collision is already resolved.
            if (Tracker.PeekLiveCollision() is not { } still) return;
            collision = still;
        }
        Tracker.FinishLiveCollision(collision, note);
        if (!Settings.PromptForNote) InfoPrompt.Show("Session ended", CollisionMessage(collision, ended: true));
    }

    public static string AiDirKey(string? cwd) => (cwd ?? "").Trim().TrimEnd('\\', '/').ToLowerInvariant();

    /// <summary>Remember the picked project for this session's directory (no-op when the setting is off).</summary>
    public void RememberAiDirectory(AiSession s, Project p)
    {
        var key = AiDirKey(s.Cwd);
        if (!Settings.AiRememberDirectory || key.Length == 0) return;
        Settings.AiDirectoryProjects[key] = p.Id;
        Store.SaveSettings(Settings);
    }

    private void ShowNextAiPick()
    {
        if (_aiPicker is not null || _aiPickQueue.Count == 0) return;
        var s = _aiPickQueue.Dequeue();
        // A remembered directory pointing at a still-enabled project skips the picker entirely;
        // a missing/disabled one falls through to the picker, whose answer overwrites the entry.
        if (Settings.AiRememberDirectory
            && Settings.AiDirectoryProjects.TryGetValue(AiDirKey(s.Cwd), out var pid)
            && Tracker.Projects.FirstOrDefault(p => p.Id == pid && p.Enabled) is { } saved)
        {
            AiSessions.Assign(s.Provider, s.SessionId, saved);
            ShowNextAiPick();
            return;
        }
        // Blur the terminal the session started in (the foreground window right now — the
        // previous picker, if any, has already handed focus back to it). Shown once the picker has
        // drawn, so the picker appears first. Clicking the blur is the same as Esc: unassigned.
        var area = BackdropBlur.ContentBounds(ForceForeground.Current());
        var backdrop = area is { } a ? BackdropBlur.Capture(a) : null;
        var picker = _aiPicker = new SwitcherWindow(s, area);
        picker.ContentRendered += (_, _) => backdrop?.Show(picker, () => picker.Dismiss());
        picker.Closed += (_, _) => { backdrop?.Close(); _aiPicker = null; ShowNextAiPick(); };
        _aiPicker.Show(); // takes focus, returns it to the terminal on close — see SwitcherWindow
    }

    public void OpenSwitcher() => OpenSwitcher(null);

    /// <param name="at">Physical pixels to open at (the mouse, from Ctrl+Alt+wheel); screen centre when null.</param>
    private void OpenSwitcher(Drawing.Point? at)
    {
        if (_switcher is { IsVisible: true }) { _switcher.Activate(); return; }
        _hotkeys.PauseAll(); // let Ctrl+Up/Down work as plain navigation while it's open — see HotKeyManager.PauseAll
        _switcher = new SwitcherWindow(at: at);
        if (_wheel is not null) _wheel.SwitcherOpen = true;
        _switcher.Closed += (_, _) =>
        {
            _switcher = null;
            _hotkeys.ResumeAll();
            if (_wheel is not null) _wheel.SwitcherOpen = false;
        };
        _switcher.Show();
    }

    public void SetWheelSwitcherEnabled(bool on)
    {
        Settings.WheelSwitcherEnabled = on;
        Store.SaveSettings(Settings);
        ApplyWheelHook();
    }

    private void ApplyWheelHook()
    {
        if (Settings.WheelSwitcherEnabled && _wheel is null)
        {
            _wheel = new MouseWheelHook(Dispatcher);
            _wheel.OpenRequested += (_, x, y) => OpenSwitcher(new Drawing.Point(x, y));
            _wheel.Scrolled += delta => _switcher?.Wheel(delta);
        }
        else if (!Settings.WheelSwitcherEnabled && _wheel is not null)
        {
            _wheel.Dispose();
            _wheel = null;
        }
    }

    public void SetSwitcherStyle(string style)
    {
        Settings.QuickSwitcherStyle = style;
        Store.SaveSettings(Settings);
    }

    /// <summary>Open the weekly timesheet view, animating it growing out of the main window.</summary>
    public void OpenTimesheets()
    {
        _timesheets ??= new TimesheetWindow();
        if (_timesheets.IsVisible) { _timesheets.Activate(); return; }
        // Settings is owned by _main and isn't modal, so it can still be open when this fires —
        // left open, it'd be orphaned-looking (still on screen, owner hidden underneath the
        // timesheet view) rather than actually closed alongside it.
        _main.CloseSettingsIfOpen();
        _timesheets.AnimateOpenFrom(_main);
        _main.Hide();
    }

    /// <summary>Shrink the timesheet view back into the main window and reveal it again.</summary>
    public void CloseTimesheets()
    {
        if (_timesheets is not { IsVisible: true } ts) return;

        // The two windows should feel like one app: if the timesheet window got dragged/resized
        // elsewhere, the main window follows it back rather than reappearing at its original
        // launch position. Repositioning happens while main is still hidden, so it's invisible.
        var wa = TimesheetWindow.WorkAreaFor(ts);
        double mainLeft = TimesheetWindow.Clamp(ts.Left + ts.Width / 2 - _main.Width / 2, wa.Left, wa.Right - _main.Width);
        double mainTop = TimesheetWindow.Clamp(ts.Top + ts.Height / 2 - _main.Height / 2, wa.Top, wa.Bottom - _main.Height);
        _main.Left = mainLeft;
        _main.Top = mainTop;

        // ShowMainWindow (not a hand-rolled Show/Activate here) — its trailing Topmost toggle is
        // what actually forces real OS focus onto _main rather than just raising it in z-order.
        // Duplicating its first three lines without that toggle (as this used to) left _main
        // LOOKING frontmost while the OS still considered something else active, so the window
        // needed an extra click before it would accept keyboard input.
        ts.AnimateCloseTo(_main, ShowMainWindow);
    }

    private async void OnIdleEnded(DateTime idleStartUtc)
    {
        if (Tracker.Active is not { } p) return;
        bool keep = await IdlePrompt.AskAsync(p, DateTime.UtcNow - idleStartUtc);
        if (!keep && Tracker.Active?.Id == p.Id) Tracker.DiscardIdleSince(idleStartUtc);
    }

    /// <summary>Re-read the idle threshold from Settings into the running watcher.</summary>
    public void RefreshIdleThreshold() => _idle.ThresholdMinutes = Settings.IdleThresholdMinutes;

    /// <summary>Show or hide the floating pill and persist the preference.</summary>
    public void SetPillVisible(bool visible)
    {
        Settings.PillVisible = visible;
        Store.SaveSettings(Settings);
        if (visible) _pill.Show(); else _pill.Hide();
    }

    /// <summary>Show or hide the system-tray icon and persist the preference.</summary>
    public void SetTrayIconVisible(bool visible)
    {
        Settings.ShowTrayIcon = visible;
        Store.SaveSettings(Settings);
        _tray.Visible = visible;
    }

    /// <summary>Show or hide each project's ASN in the main window's list and persist the
    /// preference. Routed through StateChanged (rather than touching MainWindow directly) since
    /// that's the same signal MainWindow already rebuilds its rows from.</summary>
    public void SetShowAsnInMainList(bool visible)
    {
        Settings.ShowAsnInMainList = visible;
        Store.SaveSettings(Settings);
        StateChanged?.Invoke();
    }

    /// <summary>Toggle AI usage tracking and persist; StateChanged drives the main window's cost column and width.</summary>
    public void SetAiTrackingEnabled(bool on)
    {
        Settings.AiTrackingEnabled = on;
        try
        {
            if (on)
            {
                var previous = ClaudeHookInstaller.Install(Paths, chain: Settings.AiChainedStatusLine);
                if (previous is not null) Settings.AiChainedStatusLine = previous;
            }
            else
            {
                ClaudeHookInstaller.Remove(restoreStatusLine: Settings.AiChainedStatusLine);
                Settings.AiChainedStatusLine = null;
            }
        }
        catch (Exception ex)
        {
            InfoPrompt.Show("Claude hook", "Couldn't update Claude Code's settings.json: " + ex.Message);
        }
        Store.SaveSettings(Settings);
        StateChanged?.Invoke();
    }

    private AiUsageWindow? _aiUsage;

    public void ShowAiUsage()
    {
        if (_aiUsage is null)
        {
            _aiUsage = new AiUsageWindow();
            _aiUsage.Closed += (_, _) => _aiUsage = null;
            _aiUsage.Show();
        }
        else
        {
            if (_aiUsage.WindowState == WindowState.Minimized) _aiUsage.WindowState = WindowState.Normal;
            _aiUsage.Activate();
        }
    }

    /// <summary>Toggle milliseconds on the main window's timer and persist the preference.</summary>
    public void SetShowTimerMilliseconds(bool show)
    {
        Settings.ShowTimerMilliseconds = show;
        Store.SaveSettings(Settings);
        StateChanged?.Invoke();
    }

    /// <summary>Toggle the main window's title-bar close button and persist the preference.
    /// Routed through StateChanged the same way SetShowAsnInMainList is — that's what
    /// MainWindow's own SyncCloseButtonVisibility already listens for.</summary>
    public void SetMinimizeAppOnly(bool on)
    {
        Settings.MinimizeAppOnly = on;
        Store.SaveSettings(Settings);
        StateChanged?.Invoke();
    }

    public void QuitApp()
    {
        IsQuitting = true;
        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        (_ticks as IDisposable)?.Dispose();
        _idle?.Dispose();
        _hotkeys?.Dispose();
        _wheel?.Dispose();
        _flyout?.Close();
        _tray.Visible = false;
        _tray.Dispose();
        _trayIcon?.Dispose();
        _pill?.Close();
        _timesheets?.Close();
        _main?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _aiPipe?.Dispose();
        AiSessions?.Flush();
        if (_ownsInstanceMutex) _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        _logger.LogInformation("Exiting");
        _host?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_host is not null) _logger.LogCritical(e.Exception, "Unhandled UI exception");
        else
        {
            // Before the host (and its log) exists.
            try { File.AppendAllText(Path.Combine(Paths?.DataFolder ?? AppContext.BaseDirectory, "crash.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n"); }
            catch { /* logging must never be what actually crashes the app */ }
        }

        MessageBox.Show(
            $"Something went wrong, and it's been written to the log in the data folder.\n\n" +
            "The app is staying open so you don't lose an active tracking session — but if things " +
            "look off, it's worth saving your work and restarting.\n\n" + e.Exception.Message,
            "IFS Time Tracker — unexpected error", MessageBoxButton.OK, MessageBoxImage.Warning);

        e.Handled = true;
    }
}
