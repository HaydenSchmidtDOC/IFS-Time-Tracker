using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shapes;
using TimeTracker.App.Interop;
using TimeTracker.App.UI;
using TimeTracker.Core;
using Drawing = System.Drawing;

namespace TimeTracker.App;

/// <summary>Opened from the tray icon or the pill: what's running, start/stop, today's total,
/// one-click switch to recent projects (or search), and a way into the app. Closes when it
/// loses focus.</summary>
public partial class TrayFlyout : Window
{
    private const int RecentCount = 6;
    private static App A => App.Current;
    private List<Project> _ordered = new();
    private long _bankedToday;

    public TrayFlyout(Drawing.Rectangle anchor)
    {
        InitializeComponent();
        SizeChanged += (_, e) => WindowPlacement.Near(this, anchor, e.NewSize);
        Reload();
        A.StateChanged += Reload;
        A.Tick += UpdateTime;
        A.ThemeChanged += Reload;
        Closed += (_, _) => { A.StateChanged -= Reload; A.Tick -= UpdateTime; A.ThemeChanged -= Reload; };
        Loaded += (_, _) =>
        {
            ForceForeground.Apply(new WindowInteropHelper(this).Handle);
            Activate();
            SearchBox.Focus();
        };
    }

    private void Reload()
    {
        var t = A.Tracker;
        var active = t.IsRunning ? t.Active : null;
        var shown = active ?? t.LastActive;
        StatusText.Text = active is null ? "NOT TRACKING" : "TRACKING";
        ProjectText.Text = shown is null ? "No project yet" : Label(shown);
        ProjectDot.Fill = shown is null ? null : ColorUtil.Brush(shown.Color);
        ProjectDot.Visibility = shown is null ? Visibility.Collapsed : Visibility.Visible;
        StartStopBtn.Content = active is null ? "Start" : "Stop";
        StartStopBtn.Style = (Style)FindResource(active is null ? "BtnAccent" : "Btn");
        StartStopBtn.IsEnabled = active is not null || shown is not null;
        AutomationProperties.SetName(StartStopBtn, active is null ? "Start tracking" : "Stop tracking");

        _bankedToday = A.Log.SecondsByProjectOn(DateTime.Today).Values.Sum();
        var today = DateTime.Today;
        _ordered = SwitcherList.Order(t.Projects.Where(p => p.Enabled), active?.Id, A.Log.ReadRange(today.AddDays(-30), today))
            .Where(p => p.Id != active?.Id).ToList();
        FillList();
        UpdateTime();
    }

    private void UpdateTime()
    {
        long live = A.Tracker.IsRunning ? A.Tracker.CurrentElapsedSeconds : 0;
        TimerText.Text = App.FormatElapsed(live);
        TimerText.SetResourceReference(TextBlock.ForegroundProperty, A.Tracker.IsRunning ? "Text" : "TextFaint");
        // shortcut: a live block that started before midnight counts fully toward today; fine for a glance.
        var total = TimeSpan.FromSeconds(_bankedToday + live);
        TodayText.Text = $"Today  {(int)total.TotalHours}h {total.Minutes:00}m";
    }

    private void FillList()
    {
        var matches = SwitcherList.Filter(_ordered, SearchBox.Text).Take(RecentCount).ToList();
        ProjectList.Children.Clear();
        foreach (var p in matches)
        {
            var text = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(new Run(p.Code) { FontWeight = FontWeights.SemiBold });
            var sub = string.IsNullOrWhiteSpace(p.Name) ? p.Asn : p.Name;
            if (!string.IsNullOrWhiteSpace(sub))
            {
                var run = new Run("  " + sub) { FontSize = 11.5 };
                run.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
                text.Inlines.Add(run);
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = ColorUtil.Brush(p.Color), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(text);
            var btn = new Button { Content = row, Style = (Style)FindResource("FlyRow"), ToolTip = $"Switch to {Label(p)}" };
            AutomationProperties.SetName(btn, $"Switch to {p.Code}");
            btn.Click += (_, _) => Pick(p);
            ProjectList.Children.Add(btn);
        }
        EmptyText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Label(Project p) => string.IsNullOrWhiteSpace(p.Name) ? p.Code : $"{p.Code} · {p.Name}";

    private void Pick(Project p)
    {
        Close(); // before switching: the switch can queue the note prompt
        A.StartOrSwitch(p);
    }

    private void StartStop_Click(object sender, RoutedEventArgs e)
    {
        Close();
        if (A.Tracker.IsRunning) A.StopWithPrompt();
        else A.ResumeLast();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => FillList();

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ProjectList.Children.Count > 0)
        {
            ((Button)ProjectList.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ProjectList.Children.Count > 0)
        {
            ((Button)ProjectList.Children[0]).Focus();
            e.Handled = true;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (e.Key is Key.Up or Key.Down && Keyboard.FocusedElement is Button b && ProjectList.Children.Contains(b))
        {
            int i = ProjectList.Children.IndexOf(b) + (e.Key == Key.Down ? 1 : -1);
            if (i < 0) SearchBox.Focus();
            else if (i < ProjectList.Children.Count) ((Button)ProjectList.Children[i]).Focus();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private void Open_Click(object sender, RoutedEventArgs e) { Close(); A.ShowMainOrTimesheets(); }

    private void Timesheets_Click(object sender, RoutedEventArgs e) { Close(); A.OpenTimesheets(); }

    /// <summary>When it closed by losing focus; the tray uses this to tell "click to close" from "click to open".</summary>
    public static DateTime LastDeactivatedUtc { get; private set; }

    private bool _closing;
    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_closing) return;
        LastDeactivatedUtc = DateTime.UtcNow;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }
}
