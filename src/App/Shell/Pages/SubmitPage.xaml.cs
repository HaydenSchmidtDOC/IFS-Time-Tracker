using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TimeTracker.App.UI;
using TimeTracker.Core;

namespace TimeTracker.App.Shell;

/// <summary>Submit to IFS: weeks on the left, the project × day hours IFS receives on the right, day
/// checkboxes feeding a sticky action bar. Values are what the IFS file writes (each block to 0.1 h).</summary>
// shortcut: no IFS API yet, so there is no sent/changed state per day and Send stays disabled; add both with the push.
public partial class SubmitPage : UserControl
{
    private static App A => App.Current;
    private const int WeeksShown = 12;
    private DateTime _monday = MondayOf(DateTime.Today);
    private readonly HashSet<DateTime> _selected = new();
    private Dictionary<DateTime, Dictionary<string, double>> _hours = new();
    private List<string> _unmapped = new();

    public SubmitPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Reload(); };
    }

    /// <summary>Open on a given week (the Timesheet's "Send to IFS").</summary>
    public void ShowWeekOf(DateTime day)
    {
        _monday = MondayOf(day);
        _selected.Clear();
        if (IsVisible) Reload();
    }

    private static DateTime MondayOf(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>Hours per day per project code, as the IFS file writes them: closed blocks only, each rounded to 0.1 h.</summary>
    private static Dictionary<DateTime, Dictionary<string, double>> HoursIn(DateTime from, DateTime to)
    {
        var r = new Dictionary<DateTime, Dictionary<string, double>>();
        foreach (var b in A.Log.ReadRange(from, to))
            foreach (var s in CsvLog.SliceDays(b, from, to))
            {
                if (!r.TryGetValue(s.StartLocal.Date, out var d)) r[s.StartLocal.Date] = d = new(StringComparer.OrdinalIgnoreCase);
                d[s.ProjectCode] = d.GetValueOrDefault(s.ProjectCode) + s.DurationHours;
            }
        return r;
    }

    private void Reload()
    {
        var first = MondayOf(DateTime.Today).AddDays(-7 * (WeeksShown - 1));
        var all = HoursIn(first, MondayOf(DateTime.Today).AddDays(6));
        WeekList.Children.Clear();
        for (var monday = MondayOf(DateTime.Today); monday >= first; monday = monday.AddDays(-7))
        {
            var days = Enumerable.Range(0, 7).Select(i => all.GetValueOrDefault(monday.AddDays(i))).Where(d => d is not null && d.Values.Sum() > 0).ToList();
            double h = days.Sum(d => d!.Values.Sum());
            if (h == 0 && monday != MondayOf(DateTime.Today)) continue;
            int unmapped = days.SelectMany(d => d!.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count(c => string.IsNullOrWhiteSpace(A.Tracker.FindByCode(c)?.Asn));
            WeekList.Children.Add(WeekItem(monday, h, days.Count, unmapped));
        }
        ShowWeek(_monday);
    }

    private Button WeekItem(DateTime monday, double hours, int days, int unmapped)
    {
        var sunday = monday.AddDays(6);
        string range = monday.Month == sunday.Month ? $"{monday.Day}–{sunday:d MMM}" : $"{monday:d MMM}–{sunday:d MMM}";
        var sp = new StackPanel();
        sp.Children.Add(Viz.Text(monday == MondayOf(DateTime.Today) ? $"This week · {range}" : range, 13, bold: true));
        sp.Children.Add(Viz.Text(days == 0 ? "Nothing logged" : days == 1 ? "1 day logged" : $"{days} days logged", 12.5, "TextDim"));
        if (unmapped > 0) sp.Children.Add(Viz.Text(unmapped == 1 ? "▲ 1 project without an ASN" : $"▲ {unmapped} projects without an ASN", 12.5, "TextDim"));
        var hrs = Viz.Text($"{hours:0.0} h", 12.5, "TextDim", mono: true); hrs.Margin = new Thickness(0, 2, 0, 0);
        sp.Children.Add(hrs);
        var b = new Button { Content = sp, Style = (Style)FindResource("RowBtn"), Margin = new Thickness(0, 0, 0, 6) };
        if (monday == _monday)
        {
            b.Loaded += (_, _) =>
            {
                if (b.Template.FindName("b", b) is Border bd) { bd.SetResourceReference(Border.BorderBrushProperty, "Accent"); bd.BorderThickness = new Thickness(1.5); }
            };
        }
        System.Windows.Automation.AutomationProperties.SetName(b, $"Week of {monday:d MMMM}, {hours:0.0} hours");
        b.Click += (_, _) => { _monday = monday; _selected.Clear(); Reload(); };
        return b;
    }

    private void ShowWeek(DateTime monday)
    {
        var sunday = monday.AddDays(6);
        _hours = HoursIn(monday, sunday);
        var days = Enumerable.Range(0, 7).Select(i => monday.AddDays(i))
            .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) || _hours.GetValueOrDefault(d)?.Values.Sum() > 0).ToList();
        if (_selected.Count == 0)
            foreach (var d in days.Where(d => d < DateTime.Today && _hours.GetValueOrDefault(d)?.Values.Sum() > 0)) _selected.Add(d);
        var codes = _hours.Values.SelectMany(d => d.Where(kv => kv.Value > 0).Select(kv => kv.Key))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
        _unmapped = codes.Where(c => string.IsNullOrWhiteSpace(A.Tracker.FindByCode(c)?.Asn)).ToList();

        Table.Children.Clear();
        Table.RowDefinitions.Clear();
        Table.ColumnDefinitions.Clear();
        Table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 170 });
        for (int i = 0; i <= days.Count; i++) Table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        int rows = codes.Count + 2;
        for (int r = 0; r < rows; r++) Table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: day names with checkboxes deciding what goes in the submission.
        Put(0, 0, Viz.Text("Project → IFS activity", 12, "TextDim"), left: true);
        for (int i = 0; i < days.Count; i++)
        {
            var d = days[i];
            bool any = _hours.GetValueOrDefault(d)?.Values.Sum() > 0;
            var head = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var t = Viz.Text(d.ToString("ddd d"), 12, d == DateTime.Today ? "Accent" : "TextDim"); t.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(t);
            var cb = new CheckBox { IsChecked = _selected.Contains(d), IsEnabled = any, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(cb, $"Include {d:dddd d MMMM}");
            cb.Checked += (_, _) => { _selected.Add(d); UpdateBar(); };
            cb.Unchecked += (_, _) => { _selected.Remove(d); UpdateBar(); };
            head.Children.Add(cb);
            Put(0, i + 1, head);
        }
        Put(0, days.Count + 1, Viz.Text("Week", 12, "TextDim"));

        for (int r = 0; r < codes.Count; r++)
        {
            var code = codes[r];
            var p = A.Tracker.FindByCode(code);
            var name = new StackPanel { Orientation = Orientation.Horizontal };
            name.Children.Add(Viz.Swatch(p is null ? (Brush)FindResource("TextFaint") : ColorUtil.Brush(p.Color)));
            var c = Viz.Text(code, 13, bold: true); c.Margin = new Thickness(10, 0, 8, 0); name.Children.Add(c);
            if (string.IsNullOrWhiteSpace(p?.Asn))
            {
                var map = new Button { Content = "▲ add ASN", Style = (Style)FindResource("LinkBtn"), VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "IFS needs an activity number (ASN) for this project. Set it in Projects." };
                map.Click += (_, _) => A.ShowPage("Projects");
                name.Children.Add(map);
            }
            else name.Children.Add(Viz.Text($"→ {p.Asn}", 13, "TextDim"));
            Put(r + 1, 0, name, left: true);
            double week = 0;
            for (int i = 0; i < days.Count; i++)
            {
                double h = _hours.GetValueOrDefault(days[i])?.GetValueOrDefault(code) ?? 0;
                week += h;
                Put(r + 1, i + 1, Viz.Text(h == 0 ? "—" : h.ToString("0.00"), 13, h == 0 ? "TextFaint" : "Text", mono: true));
            }
            Put(r + 1, days.Count + 1, Viz.Text(week.ToString("0.00"), 13, bold: true, mono: true));
        }

        int last = rows - 1;
        Put(last, 0, Viz.Text(codes.Count == 0 ? "Nothing logged this week." : "Day", 13, "TextDim", bold: true), left: true, lastRow: true);
        double all = 0;
        for (int i = 0; i < days.Count; i++)
        {
            double h = _hours.GetValueOrDefault(days[i])?.Values.Sum() ?? 0;
            all += h;
            Put(last, i + 1, Viz.Text(h == 0 ? "—" : h.ToString("0.00"), 13, "TextDim", bold: true, mono: true), lastRow: true);
        }
        Put(last, days.Count + 1, Viz.Text(all.ToString("0.00"), 13, bold: true, mono: true), lastRow: true);

        Note.Text = "Each block is rounded to 0.1 h, as in the IFS file. The running block is added when you stop it."
            + (monday.Month != sunday.Month ? $" This week spans {monday:MMMM} and {sunday:MMMM}; saving writes both month files." : "");
        UpdateBar();
    }

    private void Put(int row, int col, FrameworkElement el, bool left = false, bool lastRow = false)
    {
        if (!left) el.HorizontalAlignment = HorizontalAlignment.Right;
        el.VerticalAlignment = row == 0 ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        var cell = new Border { Child = el, Padding = new Thickness(12, 10, 12, 10), BorderThickness = new Thickness(0, 0, 0, lastRow ? 0 : 1) }
            .Themed(Border.BorderBrushProperty, "Border");
        Grid.SetRow(cell, row); Grid.SetColumn(cell, col);
        Table.Children.Add(cell);
    }

    private void UpdateBar()
    {
        var days = _selected.OrderBy(d => d).ToList();
        double h = days.Sum(d => _hours.GetValueOrDefault(d)?.Values.Sum() ?? 0);
        SelText.Text = days.Count == 0 ? "No days selected" : $"{string.Join(", ", days.Select(d => d.ToString("ddd")))} selected · ";
        SelHours.Text = days.Count == 0 ? "" : $"{h:0.00} h";
        var blocked = _unmapped.Where(c => days.Any(d => _hours.GetValueOrDefault(d)?.GetValueOrDefault(c) > 0)).ToList();
        Unmapped.Text = blocked.Count == 0 ? "" : blocked.Count == 1 ? $"▲ {blocked[0]} needs an ASN" : $"▲ {blocked.Count} projects need an ASN";
        Unmapped.ToolTip = blocked.Count == 0 ? null : $"Add an ASN to {string.Join(", ", blocked)} in Projects before importing";
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = $"ifs-week-{_monday:yyyy-MM-dd}.csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var lines = new List<string> { Csv.Line(new[] { "Date", "ProjectCode", "Asn", "Hours" }) };
            foreach (var (day, totals) in _hours.OrderBy(d => d.Key))
                foreach (var (code, h) in totals.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key))
                    lines.Add(Csv.Line(new[] { day.ToString("yyyy-MM-dd", inv), code, A.Tracker.FindByCode(code)?.Asn ?? "", h.ToString("0.00", inv) }));
            System.IO.File.WriteAllLines(dlg.FileName, lines);
        }
        catch (Exception ex)
        {
            InfoPrompt.Show("Export failed", ex.Message);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = null;
            var sunday = _monday.AddDays(6);
            foreach (var m in new[] { _monday, sunday }.Select(d => (d.Year, d.Month)).Distinct())
                path = A.Exporter.ExportMonth(m.Year, m.Month, A.Settings);
            if (path is not null) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            InfoPrompt.Show("IFS export failed", ex.Message);
        }
    }
}
