using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TimeTracker.App.UI;
using TimeTracker.Core;
using TimeTracker.Core.Timesheet;

namespace TimeTracker.App.Shell;

/// <summary>Reports: hours over a range, by day (stacked columns, days list, AI cost per day) or by
/// project (ranked rows), with KPI tiles, a project filter, a table view and CSV export.</summary>
public partial class ReportsPage : UserControl
{
    private static App A => App.Current;
    private const int MaxSeries = 6;
    private static readonly string[] RangeLabels = { "This week", "Last week", "Month", "Custom…" };
    private static readonly string[] PresetLabels = { "Last month", "Last 30 days", "This year" };

    private int _rangeIndex;
    private int _weekOffset;   // weeks back from this one; "This week" = 0, "Last week" = -1
    private (DateTime From, DateTime To) _custom;
    private (DateTime From, DateTime To) _range;
    private string? _filter;          // project code, or null for all
    private bool _syncing;
    private List<TimeBlock> _blocks = new();

    public ReportsPage()
    {
        InitializeComponent();
        RangeHost.Content = Viz.Segmented(RangeLabels, 0, i => { _rangeIndex = i; _weekOffset = i == 1 ? -1 : 0; CustomRow.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed; if (i != 3) Reload(); }, "Date range");
        // Same week stepping as the Timesheet while a single week is shown.
        WeekNav.Attach(this, () => _rangeIndex is 0 or 1, d =>
        {
            int off = Math.Min(0, _weekOffset + d);
            if (off == _weekOffset) return;
            _weekOffset = off;
            Reload();
            WeekNav.Slide((FrameworkElement)Content, d);
        });
        var today = DateTime.Today;
        _custom = RangeFor(5, today);
        for (int i = 0; i < PresetLabels.Length; i++)
        {
            int k = i + 3;
            var b = new Button { Content = PresetLabels[i], Style = (Style)FindResource("LinkBtn"), Margin = new Thickness(0, 0, 14, 0) };
            b.Click += (_, _) => { _custom = RangeFor(k, DateTime.Today); ShowCustom(); Reload(); };
            Presets.Children.Add(b);
        }
        ShowCustom();
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Reload(); };
    }

    /// <summary>0 this week, 1 last week, 2 this month, 3 last month, 4 last 30 days, 5 this year.</summary>
    internal static (DateTime From, DateTime To) RangeFor(int index, DateTime today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateTime(today.Year, today.Month, 1);
        return index switch
        {
            0 => (monday, today),
            1 => (monday.AddDays(-7), monday.AddDays(-1)),
            2 => (month, today),
            3 => (month.AddMonths(-1), month.AddDays(-1)),
            4 => (today.AddDays(-29), today),
            _ => (new DateTime(today.Year, 1, 1), today),
        };
    }

    /// <summary>Monday to Sunday, <paramref name="offset"/> weeks from this one (this week ends today).</summary>
    internal static (DateTime From, DateTime To) WeekRange(DateTime today, int offset)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) + 7 * offset);
        return (monday, offset == 0 ? today : monday.AddDays(6));
    }

    private void ShowCustom()
    {
        FromBox.Text = _custom.From.ToString("yyyy-MM-dd");
        ToBox.Text = _custom.To.ToString("yyyy-MM-dd");
        CustomError.Text = "";
    }

    private void ApplyCustom_Click(object sender, RoutedEventArgs e)
    {
        var inv = CultureInfo.InvariantCulture;
        if (!DateTime.TryParseExact(FromBox.Text.Trim(), "yyyy-MM-dd", inv, DateTimeStyles.None, out var f)
            || !DateTime.TryParseExact(ToBox.Text.Trim(), "yyyy-MM-dd", inv, DateTimeStyles.None, out var t))
        { CustomError.Text = "Use yyyy-mm-dd."; return; }
        if (t < f) (f, t) = (t, f);
        if ((t - f).TotalDays > 366 * 3) { CustomError.Text = "Pick three years or less."; return; }
        _custom = (f, t);
        ShowCustom();
        Reload();
    }

    private void Project_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || ProjectBox.SelectedItem is not string s) return;
        _filter = ProjectBox.SelectedIndex <= 0 ? null : s;
        Reload();
    }

    private void View_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) Render(); }

    // ---------------- data ----------------

    private void Reload()
    {
        var today = DateTime.Today;
        _range = _rangeIndex == 3 ? _custom : _rangeIndex is 0 or 1 ? WeekRange(today, _weekOffset) : RangeFor(_rangeIndex, today);
        var (from, to) = _range;
        RangeText.Text = from == to ? $"{from:dddd d MMMM yyyy}" : $"{from:ddd d MMM yyyy} – {to:ddd d MMM yyyy}";
        var all = A.Tracker.BlocksIn(from, to);

        // Project filter lists codes that have time in this range; keeps the current pick if it still applies.
        var codes = Aggregator.Seconds(all, from, to, b => b.ProjectCode).Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
        if (_filter is not null && !codes.Contains(_filter, StringComparer.OrdinalIgnoreCase)) codes.Insert(0, _filter);
        _syncing = true;
        ProjectBox.ItemsSource = new[] { "All projects" }.Concat(codes).ToList();
        ProjectBox.SelectedIndex = _filter is null ? 0 : 1 + codes.FindIndex(c => c.Equals(_filter, StringComparison.OrdinalIgnoreCase));
        _syncing = false;

        _blocks = _filter is null ? all : all.Where(Match).ToList();
        Render();
    }

    private bool Match(TimeBlock b) => _filter is null || b.ProjectCode.Equals(_filter, StringComparison.OrdinalIgnoreCase);
    private bool Match(AiSession s) => _filter is null || string.Equals(s.ProjectCode, _filter, StringComparison.OrdinalIgnoreCase);

    private (DateTime From, DateTime To) Previous()
    {
        var (from, to) = _range;
        if (_rangeIndex == 2) return (from.AddMonths(-1), from.AddMonths(-1).AddDays((to - from).Days)); // month to date vs same days last month
        int len = (to - from).Days + 1;
        return (from.AddDays(-len), from.AddDays(-1));
    }

    private string PrevLabel => _rangeIndex switch { 0 or 1 => _weekOffset == 0 ? "vs last week" : "vs week before", 2 => "vs last month", _ => "vs previous period" };

    private double AiCost(DateTime from, DateTime to) => A.Settings.AiTrackingEnabled
        ? A.AiSessions.Snapshot().Where(s => Match(s) && AiChartMath.LocalDay(s) >= from && AiChartMath.LocalDay(s) <= to).Sum(s => s.CostUsd) : 0;

    private void Render()
    {
        var (from, to) = _range;
        var byDay = Aggregator.SecondsByDay(_blocks, from, to, b => b.ProjectCode);
        var byProject = Aggregator.Seconds(_blocks, from, to, b => b.ProjectCode)
            .Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ToList();
        long total = byProject.Sum(kv => kv.Value);
        int daysLogged = byDay.Count(d => d.Value.Values.Sum() > 0);
        bool ai = A.Settings.AiTrackingEnabled;
        double cost = AiCost(from, to);

        var (pf, pt) = Previous();
        long prevTotal = A.Tracker.BlocksIn(pf, pt).Where(Match).Sum(b => CsvLog.SliceDays(b, pf, pt).Sum(s => s.DurationSeconds));
        double delta = (total - prevTotal) / 3600.0;

        Kpis.Children.Clear();
        AddTile(Viz.StatTile("Hours", H(total), $"{(delta >= 0 ? "▲" : "▼")} {Math.Abs(delta):0.0} {PrevLabel}", delta >= 0 ? "Accent" : "TextDim"));
        if (TabDay.IsChecked == true)
            AddTile(Viz.StatTile("Average day", daysLogged == 0 ? "–" : H(total / daysLogged), daysLogged == 1 ? "1 day logged" : $"{daysLogged} days logged"));
        else
            AddTile(Viz.StatTile("Projects", byProject.Count.ToString(), daysLogged == 1 ? "over 1 day" : $"over {daysLogged} days"));
        AddTile(byProject.Count == 0 ? Viz.StatTile("Top project", "–", "nothing tracked")
            : Viz.StatTile("Top project", byProject[0].Key, $"{H(byProject[0].Value)} · {100.0 * byProject[0].Value / total:0}%"));
        if (ai) AddTile(Viz.StatTile("AI cost", AiChartMath.FormatCost(cost), total == 0 ? "no hours tracked" : $"{AiChartMath.FormatCost(cost / (total / 3600.0))} per hour tracked"));

        Body.Children.Clear();
        if (total == 0 && cost == 0)
        {
            var empty = Viz.Text("Nothing tracked in this range.", 13, "TextDim");
            Body.Children.Add(Viz.Card(empty));
            return;
        }
        if (TableToggle.IsChecked == true) Body.Children.Add(TabDay.IsChecked == true ? DayTable(byDay, byProject) : ProjectTable(byProject, total));
        else if (TabDay.IsChecked == true) BuildByDay(byDay, byProject, ai);
        else BuildByProject(byDay, byProject, total, ai);
    }

    private void AddTile(Border tile) { tile.Margin = new Thickness(6, 0, 6, 0); Kpis.Children.Add(tile); }

    // ---------------- by day ----------------

    /// <summary>Days, or Monday-start weeks once the range is longer than about six weeks.</summary>
    private List<(DateTime Start, DateTime End, string Label, bool Today)> Buckets()
    {
        var (from, to) = _range;
        int days = (to - from).Days + 1;
        var list = new List<(DateTime, DateTime, string, bool)>();
        if (days <= 45)
        {
            for (var d = from; d <= to; d = d.AddDays(1))
                list.Add((d, d, days <= 7 ? d.ToString("ddd") : d.Day.ToString(), d == DateTime.Today));
            return list;
        }
        for (var w = from.AddDays(-(((int)from.DayOfWeek + 6) % 7)); w <= to; w = w.AddDays(7))
        {
            var s = w < from ? from : w; var e = w.AddDays(6) > to ? to : w.AddDays(6);
            list.Add((s, e, w.ToString("d MMM"), DateTime.Today >= s && DateTime.Today <= e));
        }
        return list;
    }

    /// <summary>The top projects keep their colour; the rest fold into "Other".</summary>
    private List<string> Series(List<KeyValuePair<string, long>> byProject) =>
        byProject.Count <= MaxSeries + 1 ? byProject.Select(kv => kv.Key).ToList() : byProject.Take(MaxSeries).Select(kv => kv.Key).ToList();

    private Dictionary<string, long> SumBucket(Dictionary<DateTime, Dictionary<string, long>> byDay, DateTime s, DateTime e)
    {
        var r = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (var d = s; d <= e; d = d.AddDays(1))
            if (byDay.TryGetValue(d, out var t)) foreach (var (k, v) in t) r[k] = r.GetValueOrDefault(k) + v;
        return r;
    }

    private List<Viz.Seg> Segs(Dictionary<string, long> totals, List<string> series)
    {
        var segs = series.Where(totals.ContainsKey).Select(c => new Viz.Seg(totals[c] / 3600.0, Fill(c), c)).ToList();
        long other = totals.Where(kv => !series.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).Sum(kv => kv.Value);
        if (other > 0) segs.Add(new Viz.Seg(other / 3600.0, Faint, "Other"));
        return segs;
    }

    private void BuildByDay(Dictionary<DateTime, Dictionary<string, long>> byDay, List<KeyValuePair<string, long>> byProject, bool ai)
    {
        var buckets = Buckets();
        var series = Series(byProject);
        bool weekly = buckets.Count > 0 && buckets[0].Start != buckets[0].End;

        var cols = buckets.Select(b =>
        {
            var segs = Segs(SumBucket(byDay, b.Start, b.End), series);
            var tip = (weekly ? $"Week of {b.Start:d MMM}" : $"{b.Start:dddd d MMM}") + $" · {segs.Sum(s => s.Value):0.0} h"
                + string.Concat(segs.OrderByDescending(s => s.Value).Select(s => $"\n{s.Label}  {s.Value:0.0} h"));
            return (b.Label, (IReadOnlyList<Viz.Seg>)segs, b.Today, tip);
        }).ToList();

        var chart = new StackPanel();
        chart.Children.Add(CardHeader(weekly ? "Hours per week" : "Hours per day", Legend(series, byProject.Count > series.Count)));
        chart.Children.Add(Viz.StackedColumns(cols, weekly ? null : A.Settings.DailyTargetHours, "h", gap: buckets.Count > 14 ? 0.25 : 0.6));
        Body.Children.Add(Viz.Card(chart));

        var lower = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ai ? 1.4 : 1, GridUnitType.Star) });
        if (ai) { lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); lower.ColumnDefinitions.Add(new ColumnDefinition()); }
        lower.Children.Add(DaysCard(byDay, buckets, series, weekly));
        if (ai)
        {
            var costCard = AiCostCard(buckets);
            Grid.SetColumn(costCard, 2);
            lower.Children.Add(costCard);
        }
        Body.Children.Add(lower);
    }

    private Border DaysCard(Dictionary<DateTime, Dictionary<string, long>> byDay, List<(DateTime Start, DateTime End, string Label, bool Today)> buckets,
        List<string> series, bool weekly)
    {
        var sp = new StackPanel();
        sp.Children.Add(CardHeader(weekly ? "Weeks" : "Days", null));
        var rows = buckets.Select(b => (b, Totals: SumBucket(byDay, b.Start, b.End))).Where(r => r.Totals.Values.Sum() > 0).Reverse().ToList();
        double max = rows.Count == 0 ? 1 : rows.Max(r => r.Totals.Values.Sum());
        foreach (var (b, totals) in rows)
        {
            long secs = totals.Values.Sum();
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            foreach (var w in new[] { 96.0, -1, 56, weekly ? 0 : 104 })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            var label = Viz.Text(weekly ? $"{b.Start:d MMM}–{b.End:d MMM}" : $"{b.Start:ddd d MMM}", 13, b.Today ? "Accent" : "Text");
            g.Children.Add(label);
            var bar = Viz.SegmentedBar(Segs(totals, series), 8, secs / max);
            bar.VerticalAlignment = VerticalAlignment.Center; bar.Margin = new Thickness(8, 0, 12, 0);
            Grid.SetColumn(bar, 1); g.Children.Add(bar);
            var h = Viz.Text($"{secs / 3600.0:0.0} h", 13, mono: true); h.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(h, 2); g.Children.Add(h);
            if (!weekly)
            {
                var timed = _blocks.SelectMany(x => CsvLog.SliceDays(x, b.Start, b.Start)).Where(x => !x.Unscheduled).ToList();
                var span = Viz.Text(timed.Count == 0 ? "" : $"{timed.Min(x => x.StartLocal):HH:mm}–{timed.Max(x => x.EndLocal):HH:mm}", 12.5, "TextDim", mono: true);
                span.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(span, 3); g.Children.Add(span);
            }
            System.Windows.Automation.AutomationProperties.SetName(g, $"{label.Text}: {h.Text}");
            sp.Children.Add(g);
        }
        return Viz.Card(sp);
    }

    private Border AiCostCard(List<(DateTime Start, DateTime End, string Label, bool Today)> buckets)
    {
        var sessions = A.AiSessions.Snapshot().Where(Match).ToList();
        var accent = (Brush)FindResource("Accent");
        var cols = buckets.Select(b =>
        {
            double c = sessions.Where(s => AiChartMath.LocalDay(s) >= b.Start && AiChartMath.LocalDay(s) <= b.End).Sum(s => s.CostUsd);
            return (b.Label, (IReadOnlyList<Viz.Seg>)new[] { new Viz.Seg(c, accent, "AI") }, b.Today, $"{b.Start:ddd d MMM} · {AiChartMath.FormatCost(c)}");
        }).ToList();
        var sp = new StackPanel();
        sp.Children.Add(CardHeader("AI cost per " + (buckets.Count > 0 && buckets[0].Start != buckets[0].End ? "week" : "day"), null));
        sp.Children.Add(Viz.StackedColumns(cols, null, "USD", 150, buckets.Count > 14 ? 0.25 : 0.6));
        return Viz.Card(sp);
    }

    // ---------------- by project ----------------

    private void BuildByProject(Dictionary<DateTime, Dictionary<string, long>> byDay, List<KeyValuePair<string, long>> byProject, long total, bool ai)
    {
        var buckets = Buckets();
        var sessions = ai ? A.AiSessions.Snapshot().Where(s => AiChartMath.LocalDay(s) >= _range.From && AiChartMath.LocalDay(s) <= _range.To).ToList() : new();
        var series = Series(byProject);
        var rows = series.Select(c => (Code: c, Secs: byProject.First(kv => kv.Key.Equals(c, StringComparison.OrdinalIgnoreCase)).Value, Other: false)).ToList();
        long other = total - rows.Sum(r => r.Secs);
        if (other > 0) rows.Add(("Other", other, true));
        double max = rows.Count == 0 ? 1 : rows.Max(r => r.Secs);

        var sp = new StackPanel();
        var head = Row(Viz.Text("Project", 12, "TextDim"), null, Viz.Text("Hours", 12, "TextDim"), Viz.Text("Share", 12, "TextDim"),
            Viz.Text(buckets.Count <= 7 ? string.Join(" ", buckets.Select(b => b.Label[..1])) : "Daily", 12, "TextDim"), ai ? Viz.Text("AI cost", 12, "TextDim") : null);
        sp.Children.Add(CardHeader("Hours by project", null));
        sp.Children.Add(head);
        foreach (var r in rows)
        {
            var p = r.Other ? null : A.Tracker.FindByCode(r.Code);
            var name = new StackPanel { Orientation = Orientation.Horizontal };
            name.Children.Add(Viz.Swatch(r.Other ? Faint : Fill(r.Code)));
            var code = Viz.Text(r.Code, 13, bold: true); code.Margin = new Thickness(10, 0, 6, 0); name.Children.Add(code);
            var nm = Viz.Text(r.Other ? $"{byProject.Count - series.Count} more" : p?.Name ?? "", 13, "TextDim");
            nm.TextTrimming = TextTrimming.CharacterEllipsis; nm.MaxWidth = 110; name.Children.Add(nm);

            var bar = Viz.SegmentedBar(new[] { new Viz.Seg(r.Secs, r.Other ? Faint : Fill(r.Code), r.Code) }, 8, r.Secs / max);
            bar.VerticalAlignment = VerticalAlignment.Center;
            var perDay = buckets.Select(b => (double)SumBucket(byDay, b.Start, b.End)
                .Where(kv => r.Other ? !series.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) : kv.Key.Equals(r.Code, StringComparison.OrdinalIgnoreCase))
                .Sum(kv => kv.Value)).ToList();
            var spark = Viz.Sparkline(perDay, r.Other ? Faint : Fill(r.Code), perDay.DefaultIfEmpty(0).Max());
            double c = sessions.Where(s => r.Other ? !series.Contains(s.ProjectCode ?? "", StringComparer.OrdinalIgnoreCase) && s.ProjectCode is not null
                : string.Equals(s.ProjectCode, r.Code, StringComparison.OrdinalIgnoreCase)).Sum(s => s.CostUsd);

            var row = Row(name, bar, Viz.Text(H(r.Secs), 13, mono: true), Viz.Text($"{100.0 * r.Secs / Math.Max(1, total):0}%", 13, "TextDim", mono: true),
                spark, ai ? Viz.Text(AiChartMath.FormatCost(c), 13, "TextDim", mono: true) : null);
            if (r.Other) { sp.Children.Add(new Border { Child = row, BorderThickness = new Thickness(0, 1, 0, 0) }.Themed(Border.BorderBrushProperty, "Border")); continue; }
            var btn = new Button { Content = row, Style = (Style)FindResource("ListRowBtn"), ToolTip = _filter is null ? $"Show only {r.Code}" : "Show all projects" };
            System.Windows.Automation.AutomationProperties.SetName(btn, $"{r.Code}: {H(r.Secs)}, {100.0 * r.Secs / Math.Max(1, total):0}%");
            string target = r.Code;
            btn.Click += (_, _) => { _filter = _filter is null ? target : null; Reload(); };
            sp.Children.Add(btn);
        }
        Body.Children.Add(Viz.Card(sp));
        var note = Viz.Text($"Click a project to filter the whole page to it. Over {MaxSeries} projects, the rest fold into \"Other\".", 12.5, "TextDim");
        note.Margin = new Thickness(2, 10, 0, 0);
        Body.Children.Add(note);
    }

    private static Grid Row(UIElement name, UIElement? bar, UIElement hours, UIElement share, UIElement spark, UIElement? ai)
    {
        var g = new Grid { Margin = new Thickness(8, 8, 8, 8) };
        foreach (var w in new[] { 200.0, -1, 64, 56, 110, ai is null ? 0 : 72 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        var cells = new[] { name, bar, hours, share, spark, ai };
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not FrameworkElement fe) continue;
            if (i >= 2 && i != 4) fe.HorizontalAlignment = HorizontalAlignment.Right;
            if (i == 4) fe.Margin = new Thickness(16, 0, 0, 0);
            if (i == 1) fe.Margin = new Thickness(8, 0, 16, 0);
            Grid.SetColumn(fe, i);
            g.Children.Add(fe);
        }
        return g;
    }

    // ---------------- table ----------------

    private Border DayTable(Dictionary<DateTime, Dictionary<string, long>> byDay, List<KeyValuePair<string, long>> byProject)
    {
        var series = Series(byProject);
        bool other = byProject.Count > series.Count;
        var headers = new[] { "Day" }.Concat(series).Concat(other ? new[] { "Other" } : Array.Empty<string>()).Append("Total").ToList();
        var rows = Buckets().Select(b =>
        {
            var t = SumBucket(byDay, b.Start, b.End);
            var cells = new List<string> { b.Start == b.End ? $"{b.Start:ddd d MMM}" : $"{b.Start:d MMM}–{b.End:d MMM}" };
            cells.AddRange(series.Select(c => Num(t.GetValueOrDefault(c))));
            if (other) cells.Add(Num(t.Where(kv => !series.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).Sum(kv => kv.Value)));
            cells.Add(Num(t.Values.Sum()));
            return cells;
        }).ToList();
        return Table(headers, rows);
    }

    private Border ProjectTable(List<KeyValuePair<string, long>> byProject, long total)
    {
        var rows = byProject.Select(kv => new List<string> { kv.Key, A.Tracker.FindByCode(kv.Key)?.Name ?? "", Num(kv.Value), $"{100.0 * kv.Value / Math.Max(1, total):0}%" }).ToList();
        return Table(new List<string> { "Code", "Name", "Hours", "Share" }, rows);
    }

    private static string Num(long secs) => secs == 0 ? "–" : (secs / 3600.0).ToString("0.00");

    private static Border Table(List<string> headers, List<List<string>> rows)
    {
        var g = new Grid();
        for (int c = 0; c < headers.Count; c++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 || (c == 1 && headers[1] == "Name") ? new GridLength(1.6, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r <= rows.Count; r++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cells = r == 0 ? headers : rows[r - 1];
            for (int c = 0; c < cells.Count; c++)
            {
                var t = Viz.Text(cells[c], 13, r == 0 ? "TextDim" : "Text", bold: r == 0, mono: c > 0 && r > 0);
                t.HorizontalAlignment = c == 0 || headers[c] == "Name" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                var cell = new Border { Child = t, Padding = new Thickness(12, 8, 12, 8), BorderThickness = new Thickness(0, 0, 0, r == rows.Count ? 0 : 1) }
                    .Themed(Border.BorderBrushProperty, "Border");
                Grid.SetRow(cell, r); Grid.SetColumn(cell, c);
                g.Children.Add(cell);
            }
        }
        return Viz.Card(g, new Thickness(4));
    }

    // ---------------- bits ----------------

    private DockPanel CardHeader(string title, UIElement? right)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        if (right is not null) { DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
        var t = Viz.Text(title, 15, bold: true);
        d.Children.Add(t);
        return d;
    }

    private WrapPanel Legend(List<string> series, bool other)
    {
        var w = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (code, fill) in series.Select(c => (c, Fill(c))).Concat(other ? new[] { ("Other", Faint) } : Array.Empty<(string, Brush)>()))
        {
            var sw = Viz.Swatch(fill); sw.Margin = new Thickness(14, 0, 6, 0);
            w.Children.Add(sw);
            w.Children.Add(Viz.Text(code, 12, "TextDim"));
        }
        return w;
    }

    private Brush Faint => (Brush)FindResource("TextFaint");
    private Brush Fill(string code) => A.Tracker.FindByCode(code) is { } p ? ColorUtil.Brush(p.Color) : Faint;
    private static string H(long secs) => $"{secs / 3600.0:0.0} h";

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var (from, to) = _range;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"timetracker-{from:yyyy-MM-dd}-to-{to:yyyy-MM-dd}{(_filter is null ? "" : "-" + _filter)}.csv",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var lines = new List<string> { Csv.Line(new[] { "Date", "ProjectCode", "ProjectName", "Hours" }) };
            foreach (var (day, totals) in Aggregator.SecondsByDay(_blocks, from, to, b => b.ProjectCode).OrderBy(d => d.Key))
                foreach (var (code, secs) in totals.OrderBy(kv => kv.Key))
                    lines.Add(Csv.Line(new[] { day.ToString("yyyy-MM-dd", inv), code, A.Tracker.FindByCode(code)?.Name ?? "", (secs / 3600.0).ToString("0.00", inv) }));
            File.WriteAllLines(dlg.FileName, lines);
        }
        catch (Exception ex)
        {
            InfoPrompt.Show("Export failed", ex.Message);
        }
    }
}
