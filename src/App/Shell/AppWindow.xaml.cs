using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using TimeTracker.App.Interop;

namespace TimeTracker.App.Shell;

/// <summary>The app window: a nav rail and one page at a time. Closing hides it to the tray.
/// Pages are built on first visit and kept, so they hold their scroll position and state.</summary>
public partial class AppWindow : Window
{
    private static App A => App.Current;
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private string _current = "";

    private static readonly Dictionary<string, (string Title, Func<FrameworkElement> Build)> Pages = new()
    {
        ["Today"] = ("Today", () => new TodayPage()),
        ["Projects"] = ("Projects", () => new ProjectsPage()),
        ["Reports"] = ("Reports", () => new ReportsPage()),
        ["Submit"] = ("Submit to IFS", () => new SubmitPage()),
        ["AiUsage"] = ("AI usage", () => new AiUsagePage()),
        ["Settings"] = ("Settings", () => new SettingsPage()),
    };

    public AppWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => TaskbarMinimizeFix.Apply(new WindowInteropHelper(this).Handle);
        StateChanged += (_, _) =>
        {
            // A maximised WindowChrome window overhangs the screen by its resize border.
            Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxBtn.Content = WindowState == WindowState.Maximized ? "" : "";
        };
        A.StateChanged += Sync;
        Sync();
        Navigate("Today");
    }

    private void Sync()
    {
        CloseBtn.Visibility = A.Settings.MinimizeAppOnly ? Visibility.Collapsed : Visibility.Visible;
        NavAi.Visibility = A.Settings.AiTrackingEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Show a page by key (Today, Timesheet, Projects, Reports, Submit, AiUsage, Settings).</summary>
    public void Navigate(string key)
    {
        if (key == "Timesheet")
        {
            // shortcut: the timesheet is still its own window until Phase 5 moves it into a page.
            A.OpenTimesheets();
            Check(_current);
            return;
        }
        if (!Pages.TryGetValue(key, out var page)) return;
        if (!_pages.TryGetValue(key, out var view)) _pages[key] = view = page.Build();
        _current = key;
        PageHost.Content = view;
        Check(key);
    }

    public T? Page<T>(string key) where T : FrameworkElement => _pages.GetValueOrDefault(key) as T;

    private void Check(string key)
    {
        foreach (var rb in NavList.Children.OfType<RadioButton>().Append(NavSettings))
            if ((string)rb.Tag == key && rb.IsChecked != true) rb.IsChecked = true;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        var key = (string)((ToggleButton)sender).Tag;
        if (key != _current) Navigate(key);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing hides to the tray unless the app is really quitting.
        if (!A.IsQuitting) { e.Cancel = true; Hide(); return; }
        base.OnClosing(e);
    }
}
