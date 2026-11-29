using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TimeTracker.App.UI;
using TimeTracker.Core;

namespace TimeTracker.App.Shell;

/// <summary>AI usage: spend KPIs, cost per project, directory mappings and the session list,
/// where each session can be assigned to a project.</summary>
public partial class AiUsagePage : UserControl
{
    private static App A => App.Current;
    private static readonly string[] Ranges = ["Today", "This week", "This month", "All time"];
    private const int MaxRows = 200;

    private int _range = 2;
    private int _weekOffset;   // weeks back from this one, while on "This week"
    private readonly TextBlock _weekText = Viz.Text("", 12.5, "TextDim");
    private bool _loading = true;

    public AiUsagePage()
    {
        InitializeComponent();
        RangeHost.Content = Viz.Segmented(Ranges, _range, i => { _range = i; _weekOffset = 0; Reload(); }, "Range");
        _weekText.Margin = new Thickness(16, 0, 0, 0);
        ((Panel)RangeHost.Parent).Children.Add(_weekText);
        // Same week stepping as the Timesheet while a single week is shown.
        WeekNav.Attach(this, () => _range == 1, d =>
        {
            int off = Math.Min(0, _weekOffset + d);
            if (off == _weekOffset) return;
            _weekOffset = off;
            Reload();
            WeekNav.Slide((FrameworkElement)Content, d);
        });
        BuildSessionHeader();
        _loading = false;

        // The page is cached by the shell, so listen only while it is on screen.
        Loaded += (_, _) => { A.AiSessions.Changed += OnSessionsChanged; FillProviders(); Reload(); };
        Unloaded += (_, _) => A.AiSessions.Changed -= OnSessionsChanged;
    }

    private void OnSessionsChanged() => Dispatcher.BeginInvoke(() =>
    {
        // Reassigning from a row's own dropdown raises Changed; rebuilding mid-selection would
        // tear the open combo out from under the user, so only refresh when nothing is editing.
        if (!IsKeyboardFocusWithin) Reload();
    });

    private void FillProviders()
    {
        _loading = true;
        var keep = ProviderBox.SelectedItem as string;
        var providers = new List<string> { "All providers" };
        providers.AddRange(A.AiSessions.Snapshot().Select(s => s.Provider).Distinct().OrderBy(x => x));
        ProviderBox.ItemsSource = providers;
        ProviderBox.SelectedItem = keep is not null && providers.Contains(keep) ? keep : providers[0];
        _loading = false;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading) Reload();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => A.ShowPage("Settings");

    private (DateTime From, DateTime To) Range()
    {
        var today = DateTime.Today;
        return _range switch
        {
            0 => (today, today),
            1 => WeekRange(today, _weekOffset),
            2 => (new DateTime(today.Year, today.Month, 1), today),
            _ => (DateTime.MinValue, DateTime.MaxValue),
        };
    }

    private static (DateTime From, DateTime To) WeekRange(DateTime today, int offset)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) + 7 * offset);
        return (monday, offset == 0 ? today : monday.AddDays(6));
    }

    private void Reload()
    {
        if (_loading) return;
        var (from, to) = Range();
        _weekText.Text = _range == 1 ? $"{from:ddd d MMM} – {from.AddDays(6):ddd d MMM yyyy}   ←/→ to change week" : "";
        string? provider = ProviderBox.SelectedIndex > 0 ? (string)ProviderBox.SelectedItem : null;
        var projects = A.Tracker.Projects;

        var inRange = A.AiSessions.Snapshot()
            .Where(s => { var d = AiChartMath.LocalDay(s); return d >= from && d <= to; })
            .Where(s => provider is null || s.Provider == provider)
            .ToList();

        // KPIs cover the whole range; "Unassigned only" narrows just the list below.
        double total = inRange.Sum(s => s.CostUsd);
        long tokens = inRange.Sum(Tokens);
        var unassigned = inRange.Where(s => s.ProjectId is null).ToList();
        int sessions = inRange.Select(s => (s.Provider, s.SessionId)).Distinct().Count();
        Kpis.Children.Clear();
        AddKpi(Viz.StatTile("Spend", AiChartMath.FormatCost(total), _range == 1 && _weekOffset != 0 ? $"Week of {from:d MMM}" : Ranges[_range]));
        AddKpi(Viz.StatTile("Sessions", sessions.ToString("N0"), provider ?? "All providers"));
        AddKpi(Viz.StatTile("Tokens", Compact(tokens), "in + out + cache"));
        AddKpi(Viz.StatTile("Unassigned", AiChartMath.FormatCost(unassigned.Sum(s => s.CostUsd)),
            unassigned.Count == 0 ? "All assigned" : $"▲ {unassigned.Select(s => s.SessionId).Distinct().Count()} sessions to assign",
            unassigned.Count == 0 ? "TextDim" : "Text"));

        ByProjectHost.Content = BuildByProject(inRange, projects, total);
        DirsHost.Content = BuildDirs(projects);
        BuildSessions(UnassignedOnly.IsChecked == true ? unassigned : inRange, projects);
    }

    private void AddKpi(Border tile)
    {
        tile.Margin = new Thickness(6, 0, 6, 0);
        Kpis.Children.Add(tile);
    }

    private static long Tokens(AiSession s) => s.InputTokens + s.OutputTokens + s.CacheReadTokens + s.CacheWriteTokens;

    private static string Compact(long n) => n >= 1_000_000 ? $"{n / 1e6:0.0}M" : n >= 10_000 ? $"{n / 1e3:0}k" : n.ToString("N0");

    private static Border BuildByProject(List<AiSession> sessions, IReadOnlyList<Project> projects, double total)
    {
        var sp = new StackPanel();
        sp.Children.Add(Heading("Cost by project"));
        var groups = sessions.GroupBy(s => s.ProjectId)
            .Select(g => (Project: projects.FirstOrDefault(p => p.Id == g.Key), Code: g.First().ProjectCode, Cost: g.Sum(s => s.CostUsd)))
            .Where(g => g.Cost > 0)
            .OrderByDescending(g => g.Cost)
            .ToList();
        if (groups.Count == 0) sp.Children.Add(Wrap(Viz.Text("No AI spend in this range.", 13, "TextDim")));
        double max = groups.Count > 0 ? groups[0].Cost : 1;
        foreach (var g in groups)
        {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            bool none = g.Project is null && g.Code is null;
            Brush fill = g.Project is not null ? ColorUtil.Brush(g.Project.Color) : (Brush)Application.Current.FindResource("TextFaint");
            row.Children.Add(Viz.Swatch(fill));
            var name = Viz.Text(none ? "Unassigned" : g.Project?.Code ?? g.Code!, 13, none ? "TextDim" : "Text");
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var bar = Viz.SegmentedBar([new Viz.Seg(g.Cost, fill, "")], 6, g.Cost / max);
            Grid.SetColumn(bar, 2);
            row.Children.Add(bar);
            var cost = Viz.Text($"{AiChartMath.FormatCost(g.Cost)}  {(total > 0 ? g.Cost / total : 0):0%}", 13, mono: true);
            cost.HorizontalAlignment = HorizontalAlignment.Right;
            cost.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cost, 3);
            row.Children.Add(cost);
            sp.Children.Add(row);
        }
        return Viz.Card(sp);
    }

    private Border BuildDirs(IReadOnlyList<Project> projects)
    {
        var sp = new StackPanel();
        sp.Children.Add(Heading("Remembered folders"));
        var map = A.Settings.AiDirectoryProjects;
        if (!A.Settings.AiRememberDirectory)
            sp.Children.Add(Wrap(Viz.Text("Remembering folders is off in Settings → AI.", 13, "TextDim")));
        else if (map.Count == 0)
            sp.Children.Add(Wrap(Viz.Text("Pick a project for a new session and its folder is remembered here.", 13, "TextDim")));
        foreach (var (dir, pid) in map.OrderBy(kv => kv.Key).ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var remove = new Button { Content = "Forget", Style = (Style)FindResource("LinkBtn"), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "New sessions in this folder will ask for a project again" };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Forget {dir}");
            remove.Click += (_, _) => { map.Remove(dir); A.Store.SaveSettings(A.Settings); Reload(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var code = Viz.Text(projects.FirstOrDefault(p => p.Id == pid)?.Code ?? "(deleted project)", 13, bold: true);
            code.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(code, Dock.Right);
            row.Children.Add(code);
            var path = Viz.Text(dir, 12.5, "TextDim", mono: true);
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            path.ToolTip = dir;
            path.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(path);
            sp.Children.Add(row);
        }
        return Viz.Card(sp);
    }

    private static TextBlock Wrap(TextBlock t) { t.TextWrapping = TextWrapping.Wrap; return t; }

    private static TextBlock Heading(string text)
    {
        var t = Viz.Text(text, 15, bold: true);
        t.Margin = new Thickness(0, 0, 0, 10);
        return t;
    }

    // Columns: started, provider · model, endpoint, tokens, cost, project.
    private static void Columns(Grid g)
    {
        foreach (var w in new[] { 130.0, -1, 100, 90, 80, 170 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
    }

    private void BuildSessionHeader()
    {
        Columns(SessionHeader);
        string[] titles = ["Started", "Model", "Endpoint", "Tokens", "Cost", "Project"];
        for (int i = 0; i < titles.Length; i++)
        {
            var t = Viz.Text(titles[i], 12, "TextDim");
            if (i is 3 or 4) { t.HorizontalAlignment = HorizontalAlignment.Right; t.Margin = new Thickness(0, 0, 14, 0); }
            Grid.SetColumn(t, i);
            SessionHeader.Children.Add(t);
        }
    }

    private void BuildSessions(List<AiSession> list, IReadOnlyList<Project> projects)
    {
        Sessions.Children.Clear();
        var choices = new List<(Project? Project, string Label)> { (null, "Unassigned") };
        choices.AddRange(projects.Where(p => p.Enabled).OrderBy(p => p.Order).Select(p => ((Project?)p, p.Code)));

        var rows = list.OrderByDescending(s => s.StartedUtc).ToList();
        foreach (var s in rows.Take(MaxRows))
        {
            var g = new Grid { MinHeight = 40, Margin = new Thickness(18, 0, 18, 0) };
            Columns(g);
            var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(-18, 0, -18, 0), IsHitTestVisible = false };
            line.SetResourceReference(Border.BorderBrushProperty, "Border");
            Grid.SetColumnSpan(line, 6);
            g.Children.Add(line);

            Cell(g, 0, Viz.Text(s.StartedUtc.ToLocalTime().ToString("ddd d MMM HH:mm"), 13, "TextDim"));
            var model = Viz.Text($"{s.Provider} · {s.Model ?? "unknown"}", 13);
            model.TextTrimming = TextTrimming.CharacterEllipsis;
            model.ToolTip = string.IsNullOrEmpty(s.Cwd) ? null : s.Cwd;
            Cell(g, 1, model);
            Cell(g, 2, Viz.Text(s.Endpoint.ToString(), 13, "TextDim"));
            Cell(g, 3, Viz.Text(Compact(Tokens(s)), 13, "TextDim", mono: true), right: true);
            Cell(g, 4, Viz.Text(AiChartMath.FormatCost(s.CostUsd) + (s.HasUnpricedUsage ? "+" : ""), 13, mono: true), right: true);

            var box = new ComboBox { Style = (Style)FindResource("Dropdown"), ItemsSource = choices.Select(c => c.Label).ToList(), Margin = new Thickness(0, 4, 0, 4) };
            int sel = choices.FindIndex(c => c.Project?.Id == s.ProjectId);
            box.SelectedIndex = sel < 0 ? 0 : sel;
            System.Windows.Automation.AutomationProperties.SetName(box, $"Project for {s.Provider} session at {s.StartedUtc.ToLocalTime():HH:mm}");
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex >= 0) A.AiSessions.Assign(s.Provider, s.SessionId, choices[box.SelectedIndex].Project);
            };
            Cell(g, 5, box);
            Sessions.Children.Add(g);
        }

        More.Text = rows.Count == 0 ? (UnassignedOnly.IsChecked == true ? "Every session in this range is assigned." : "No AI sessions in this range.")
            : rows.Count > MaxRows ? $"Showing the latest {MaxRows} of {rows.Count}. Narrow the range to see older sessions."
            : $"{rows.Count} {(rows.Count == 1 ? "entry" : "entries")}";
    }

    private static void Cell(Grid g, int col, FrameworkElement el, bool right = false)
    {
        el.VerticalAlignment = VerticalAlignment.Center;
        if (right) { el.HorizontalAlignment = HorizontalAlignment.Right; el.Margin = new Thickness(0, 0, 14, 0); }
        Grid.SetColumn(el, col);
        g.Children.Add(el);
    }
}
