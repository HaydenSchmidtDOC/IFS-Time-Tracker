using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TimeTracker.App.UI;
using TimeTracker.Core;

namespace TimeTracker.App.Shell;

/// <summary>Today: the live tracker as a hero, progress against the daily target, a day timeline,
/// today's entries and one-click restarts.</summary>
public partial class TodayPage : UserControl
{
    private static App A => App.Current;
    private List<TimeBlock> _blocks = new();   // today's slices, newest first, live block included
    private TimeBlock? _live;
    private long _weekClosedSeconds;
    private TextBlock? _liveDuration;
    private DispatcherTimer? _msTimer;
    private int _lastMinute = -1;
    private (int From, int To) _hours = (7, 18);

    public TodayPage()
    {
        InitializeComponent();
        A.Tick += OnTick;
        A.StateChanged += Rebuild;
        A.AiSessions.Changed += () => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, UpdateAi);
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Rebuild(); };
        Rebuild();
    }

    private void OnTick()
    {
        if (!IsVisible) return;
        // The live block grows; redraw the lists once a minute, the numbers every second.
        if (A.Tracker.IsRunning && DateTime.Now.Minute != _lastMinute) Rebuild();
        else UpdateLive();
    }

    private void Rebuild()
    {
        var t = A.Tracker;
        var today = DateTime.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        _lastMinute = DateTime.Now.Minute;
        _blocks = A.Log.ReadRange(today, today).OrderByDescending(b => b.StartLocal).ToList();
        _live = t.LiveBlock();
        if (_live is not null) _blocks.Insert(0, _live);
        _weekClosedSeconds = monday == today ? 0
            : Core.Timesheet.Aggregator.Seconds(A.Log.ReadRange(monday, today.AddDays(-1)), monday, today.AddDays(-1), _ => "").Values.Sum();

        BuildEntries();
        BuildRecent();
        BuildTimeline();
        UpdateAi();
        UpdateLive();
        SyncMsTimer();
    }

    // ---------------- hero ----------------

    private void UpdateLive()
    {
        var t = A.Tracker;
        var p = t.IsRunning ? t.Active : t.LastActive;
        DayLine.Text = $"{DateTime.Today:dddd d MMMM} · {(t.IsRunning ? "tracking" : "not tracking")}";
        if (p is not null)
        {
            LiveSwatch.Background = ColorUtil.Brush(p.Color);
            LiveSwatch.Opacity = t.IsRunning ? 1 : 0.5;
            LiveCode.Text = p.Code;
            LiveName.Text = t.IsRunning ? p.Name : $"{p.Name}  (last)".Trim();
        }
        else
        {
            LiveSwatch.SetResourceReference(Border.BackgroundProperty, "TextFaint");
            LiveCode.Text = "Not tracking";
            LiveName.Text = t.Projects.Count == 0 ? "Add a project to begin" : "";
        }
        TimerText.Text = FormatTimer(t.IsRunning ? t.CurrentElapsed : TimeSpan.Zero);
        var note = A.PendingNote;
        NoteLine.Text = $"Note: {note}";
        NoteLine.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        PrimaryBtn.Content = t.IsRunning ? "Stop" : p is null ? "Start…" : $"Start {p.Code}";
        PrimaryBtn.IsEnabled = t.Projects.Any(x => x.Enabled);
        SwitchBtn.Visibility = t.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        NoteBtn.Visibility = t.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        NoteBtn.Content = note.Length > 0 ? "Edit note" : "Add note";

        long todaySecs = _blocks.Where(b => b != _live).Sum(b => b.DurationSeconds);
        var liveNow = t.LiveBlock();
        if (liveNow is not null) todaySecs += (long)(liveNow.EndLocal - Max(liveNow.StartLocal, DateTime.Today)).TotalSeconds;
        double hours = todaySecs / 3600.0, target = A.Settings.DailyTargetHours;
        TodayHours.Text = $"{hours:0.0} h";
        TodayTarget.Text = $" of {target:0.#} h";
        var meter = Viz.Meter(target <= 0 ? 0 : hours / target, (Brush)FindResource("Accent"));
        System.Windows.Automation.AutomationProperties.SetName(meter, $"{hours:0.0} of {target:0.#} hours, {100 * hours / Math.Max(target, 0.01):0} percent");
        MeterHost.Content = meter;
        WeekHours.Text = $"{(_weekClosedSeconds + todaySecs) / 3600.0:0.0} h";
        if (_liveDuration is not null && liveNow is not null) _liveDuration.Text = Hm(liveNow.DurationSeconds);
    }

    private void UpdateAi()
    {
        bool on = A.Settings.AiTrackingEnabled;
        AiKpi.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var today = DateTime.Today;
        AiToday.Text = AiChartMath.FormatCost(A.AiSessions.Snapshot().Where(s => AiChartMath.LocalDay(s) == today).Sum(s => s.CostUsd));
    }

    private static string FormatTimer(TimeSpan e) =>
        A.Settings.ShowTimerMilliseconds ? $"{(int)e.TotalHours}:{e:mm\\:ss\\.ff}" : $"{(int)e.TotalHours}:{e:mm\\:ss}";

    private static string Hm(long secs) => $"{secs / 3600}:{secs % 3600 / 60:00}";

    // Ticks fast only while tracking with milliseconds on; the shared 1 s tick covers the rest.
    private void SyncMsTimer()
    {
        bool run = A.Tracker.IsRunning && A.Settings.ShowTimerMilliseconds;
        if (run && _msTimer is null)
        {
            _msTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _msTimer.Tick += (_, _) => { if (A.Tracker.IsRunning && IsVisible) TimerText.Text = FormatTimer(A.Tracker.CurrentElapsed); };
            _msTimer.Start();
        }
        else if (!run && _msTimer is not null) { _msTimer.Stop(); _msTimer = null; }
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        var t = A.Tracker;
        if (t.IsRunning) A.StopWithPrompt();
        else if (t.LastActive is { Enabled: true } last) A.StartOrSwitch(last);
        else A.OpenSwitcher();
    }

    private void Switch_Click(object sender, RoutedEventArgs e) => A.OpenSwitcher();
    private void Note_Click(object sender, RoutedEventArgs e) => A.AddNoteToLive();

    // ---------------- timeline ----------------

    private void BuildTimeline()
    {
        var timed = _blocks.Where(b => !b.Unscheduled).ToList();
        // A live block started yesterday is drawn from midnight.
        int from = Math.Min(7, timed.Count == 0 ? 7 : timed.Min(b => b.StartLocal.Hour));
        int to = Math.Max(18, timed.Count == 0 ? 18 : timed.Max(b => b.EndLocal.Date > b.StartLocal.Date ? 24 : b.EndLocal.Hour + 1));
        if (DateTime.Now.Hour >= to) to = Math.Min(24, DateTime.Now.Hour + 1);
        _hours = (from, to);

        HourLabels.Children.Clear();
        HourLabels.ColumnDefinitions.Clear();
        // One column per hour; each label sits on the left edge of its hour, the last on the right edge.
        for (int h = from; h < to; h++) HourLabels.ColumnDefinitions.Add(new ColumnDefinition());
        for (int h = from; h <= to; h++)
        {
            var l = Viz.Text($"{h % 24:00}", 11, "TextDim", mono: true);
            l.HorizontalAlignment = h == to ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Grid.SetColumn(l, Math.Min(h - from, to - from - 1));
            HourLabels.Children.Add(l);
        }
        LayoutTimeline();
    }

    private void Timeline_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutTimeline();

    private void LayoutTimeline()
    {
        Timeline.Children.Clear();
        double w = Timeline.ActualWidth;
        if (w <= 0) return;
        var day = DateTime.Today;
        double span = (_hours.To - _hours.From) * 60.0;
        double X(DateTime t) => Math.Clamp((t - day.AddHours(_hours.From)).TotalMinutes / span, 0, 1) * w;

        foreach (var b in _blocks.Where(b => !b.Unscheduled).OrderBy(b => b.StartLocal))
        {
            double x1 = X(b.StartLocal), x2 = X(b == _live ? DateTime.Now : b.EndLocal);
            var p = A.Tracker.FindByBlock(b);
            var r = new Border
            {
                Width = Math.Max(2, x2 - x1 - 2), Height = 28, CornerRadius = new CornerRadius(4),
                Background = p is null ? (Brush)FindResource("TextFaint") : ColorUtil.Brush(p.Color),
                ToolTip = $"{b.ProjectCode} · {b.StartLocal:HH:mm}–{(b == _live ? "now" : b.EndLocal.ToString("HH:mm"))} · {Hm(b.DurationSeconds)}",
            };
            ToolTipService.SetInitialShowDelay(r, 100);
            System.Windows.Automation.AutomationProperties.SetName(r, (string)r.ToolTip);
            Canvas.SetLeft(r, x1); Canvas.SetTop(r, 4);
            Timeline.Children.Add(r);
        }
        var now = new Border { Width = 2, Height = 44, IsHitTestVisible = false }.Themed(Border.BackgroundProperty, "Text");
        Canvas.SetLeft(now, X(DateTime.Now) - 1); Canvas.SetTop(now, -4);
        Timeline.Children.Add(now);
    }

    // ---------------- entries ----------------

    private void BuildEntries()
    {
        Entries.Children.Clear();
        _liveDuration = null;
        EntryCount.Text = _blocks.Count == 1 ? "1 block" : $"{_blocks.Count} blocks";

        var byProject = _blocks.GroupBy(b => b.ProjectCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Code: g.Key, Secs: g.Sum(b => b.DurationSeconds), P: A.Tracker.FindByCode(g.Key)))
            .Where(x => x.Secs > 0).OrderByDescending(x => x.Secs).ToList();
        SplitHost.Content = byProject.Count == 0 ? null : Viz.SegmentedBar(byProject
            .Select(x => new Viz.Seg(x.Secs, Fill(x.P), $"{x.Code} {x.Secs / 3600.0:0.0} h")).ToList());

        if (_blocks.Count == 0)
        {
            var empty = Viz.Text(A.Tracker.Projects.Count == 0 ? "No projects yet. Add one to start tracking." : "Nothing tracked yet today.", 13, "TextDim");
            empty.Margin = new Thickness(16, 14, 16, 14);
            Entries.Children.Add(empty);
            return;
        }
        for (int i = 0; i < _blocks.Count; i++) Entries.Children.Add(EntryRow(_blocks[i], i == _blocks.Count - 1));
    }

    private UIElement EntryRow(TimeBlock b, bool last)
    {
        bool live = b == _live;
        var p = A.Tracker.FindByBlock(b);
        var g = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        foreach (var w in new[] { 12.0, 116, -1, 56 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        g.Children.Add(Viz.Swatch(Fill(p)));

        var when = Viz.Text(b.Unscheduled ? "no set time" : $"{b.StartLocal:HH:mm} – {(live ? "now" : b.EndLocal.ToString("HH:mm"))}", 13, "TextDim", mono: true);
        when.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(when, 1); g.Children.Add(when);

        var what = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        what.Inlines.Add(new System.Windows.Documents.Run(b.ProjectCode) { FontWeight = FontWeights.SemiBold });
        var rest = string.Join(" · ", new[] { b.ProjectName, live ? A.PendingNote : b.Notes }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (rest.Length > 0)
        {
            var run = new System.Windows.Documents.Run("  " + rest);
            run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextDim");
            what.Inlines.Add(run);
        }
        what.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        what.ToolTip = rest.Length > 0 ? rest : null;
        Grid.SetColumn(what, 2); g.Children.Add(what);

        var dur = Viz.Text(Hm(b.DurationSeconds), 13, mono: true);
        dur.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(dur, 3); g.Children.Add(dur);
        if (live) _liveDuration = dur;

        var row = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Background = Brushes.Transparent }
            .Themed(Border.BorderBrushProperty, "Border");
        System.Windows.Automation.AutomationProperties.SetName(row, $"{b.ProjectCode} {when.Text} {dur.Text}");
        if (!live)
        {
            row.Cursor = System.Windows.Input.Cursors.Hand;
            row.ToolTip = "Double-click to edit";
            row.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { AddTimeDialog.AskEdit(Window.GetWindow(this), b); Rebuild(); } };
            row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Surface3");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        }
        return row;
    }

    private void AddTime_Click(object sender, RoutedEventArgs e)
    {
        if (AddTimeDialog.Ask(Window.GetWindow(this), DateTime.Today)) Rebuild();
    }

    // ---------------- start again ----------------

    private void BuildRecent()
    {
        var t = A.Tracker;
        Recent.Children.Clear();
        var today = DateTime.Today;
        var list = SwitcherList.Order(t.Projects.Where(p => p.Enabled), t.IsRunning ? t.Active?.Id : null,
                A.Log.ReadRange(today.AddDays(-30), today))
            .Where(p => !(t.IsRunning && p.Id == t.Active?.Id)).Take(4);
        foreach (var p in list)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Viz.Swatch(ColorUtil.Brush(p.Color)));
            var code = Viz.Text(p.Code, bold: true); code.Margin = new Thickness(10, 0, 8, 0);
            Grid.SetColumn(code, 1); g.Children.Add(code);
            var name = Viz.Text(p.Name, 13, "TextDim"); Grid.SetColumn(name, 2); g.Children.Add(name);
            var play = Viz.Text("▶", 12, "Accent"); Grid.SetColumn(play, 3); g.Children.Add(play);
            var btn = new Button { Content = g, Style = (Style)FindResource("RowBtn"), Margin = new Thickness(0, 0, 0, 8), ToolTip = $"Start {p.Code}" };
            System.Windows.Automation.AutomationProperties.SetName(btn, $"Start {p.Code}");
            var proj = p;
            btn.Click += (_, _) => A.StartOrSwitch(proj);
            Recent.Children.Add(btn);
        }
        AddProjectBtn.Visibility = t.Projects.Count == 0 || Recent.Children.Count < 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddProject_Click(object sender, RoutedEventArgs e)
    {
        var p = AddProjectDialog.Ask(Window.GetWindow(this), A.Tracker.Projects);
        if (p is not null) A.Tracker.AddProject(p);
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private Brush Fill(Project? p) => p is null ? (Brush)FindResource("TextFaint") : ColorUtil.Brush(p.Color);
}
