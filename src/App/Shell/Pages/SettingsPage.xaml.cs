using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TimeTracker.App.UI;
using TimeTracker.Core;
using TimeTracker.Core.Theming;

namespace TimeTracker.App.Shell;

/// <summary>Settings: category tabs of row cards (title, hint, control on the right), searchable by row text.
/// Every control applies and saves immediately.</summary>
public partial class SettingsPage : UserControl
{
    private static App A => App.Current;

    // Same saturation/lightness as project colours, so both hue sliders pick from one rainbow.
    private const double AccentSaturation = 0.55, AccentLightness = 0.50;

    private static readonly string[] TabNames = ["Appearance", "Tracking", "AI", "Data", "Updates", "About"];

    private sealed record Row(string Keys, FrameworkElement El, Border Card);
    private readonly List<Row> _rows = [];
    private readonly Dictionary<string, StackPanel> _panels = [];
    private readonly Dictionary<string, TextBlock> _panelHeads = [];
    private readonly Dictionary<Border, List<Row>> _cards = [];
    private readonly HashSet<FrameworkElement> _off = []; // rows that don't apply right now
    private string _tab = "Appearance";

    private UniformGrid _tiles = null!;
    private Border _themeWarning = null!;
    private FrameworkElement _accentRow = null!, _hueRow = null!;
    private ComboBox _accentBox = null!;
    private TextBlock _accentSub = null!, _updateStatus = null!;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (var name in TabNames)
        {
            var rb = new RadioButton { Content = name, Style = (Style)FindResource("TabItem"), GroupName = "SettingsTabs", IsChecked = name == _tab };
            AutomationProperties.SetAutomationId(rb, "SettingsTab" + name);
            rb.Checked += (_, _) => { _tab = name; ApplyFilter(); };
            Tabs.Children.Add(rb);
            var head = Viz.Text(name, 15, bold: true);
            head.Margin = new Thickness(0, 0, 0, 10);
            head.Visibility = Visibility.Collapsed;
            var panel = new StackPanel { Children = { head } };
            _panels[name] = panel;
            _panelHeads[name] = head;
            Body.Children.Add(panel);
        }
        var s = A.Settings;
        BuildAppearance(s);
        BuildTracking(s);
        BuildAi(s);
        BuildData(s);
        BuildUpdates(s);
        BuildAbout();
        ApplyFilter();
        // Theme files can appear while the page is open; the page lives as long as the app.
        A.Themes.FilesChanged += FillThemes;
    }

    // ================= building blocks =================

    /// <summary>A card of rows in a tab. Rows are (title, hint, control); a null title makes a full-width row
    /// whose hint is only its search keywords.</summary>
    private Border Section(string tab, params (string? Title, string Sub, UIElement Control)[] rows)
    {
        var sp = new StackPanel();
        var card = Viz.Card(sp, new Thickness(0));
        card.Margin = new Thickness(0, 0, 0, 16);
        var list = new List<Row>();
        foreach (var (title, sub, control) in rows)
        {
            var el = RowElement(title, sub, control, sp.Children.Count == 0);
            sp.Children.Add(el);
            var r = new Row($"{title} {sub}".ToLowerInvariant(), el, card);
            list.Add(r);
            _rows.Add(r);
        }
        _cards[card] = list;
        _panels[tab].Children.Add(card);
        return card;
    }

    private static FrameworkElement RowElement(string? title, string sub, UIElement control, bool first)
    {
        var g = new Grid();
        if (title is null)
        {
            g.Children.Add(control);
        }
        else
        {
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            text.Children.Add(Viz.Text(title, 14));
            if (sub.Length > 0) { var t = Viz.Text(sub, 12, "TextDim"); t.TextWrapping = TextWrapping.Wrap; text.Children.Add(t); }
            g.Children.Add(text);
            if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            if (control is not TextBlock) AutomationProperties.SetName(control, title);
        }
        var b = new Border { Child = g, Padding = new Thickness(18, 14, 18, 14), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0) };
        b.SetResourceReference(Border.BorderBrushProperty, "Border");
        return b;
    }

    /// <summary>"On/Off" label + switch, like the wireframe's role=switch buttons.</summary>
    private static FrameworkElement Switch(bool on, Action<bool> changed)
    {
        var label = Viz.Text(on ? "On" : "Off", 13, "TextDim");
        label.Margin = new Thickness(0, 0, 10, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        var cb = new CheckBox { IsChecked = on, Style = (Style)Application.Current.FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        cb.Checked += (_, _) => { label.Text = "On"; changed(true); };
        cb.Unchecked += (_, _) => { label.Text = "Off"; changed(false); };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, cb } };
        // The row title names the switch; the panel itself is not a control.
        sp.Loaded += (_, _) => AutomationProperties.SetName(cb, AutomationProperties.GetName(sp));
        return sp;
    }

    private static void Save() => A.Store.SaveSettings(A.Settings);

    private static Button Btn(string text, RoutedEventHandler click, string style = "Btn")
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource(style), Margin = new Thickness(0, 0, 8, 0) };
        // Cards are Surface2 like the button; lift it one step so it reads as a button.
        if (style == "Btn") b.SetResourceReference(BackgroundProperty, "Surface3");
        b.Click += click;
        return b;
    }

    private static TextBox NumberBox(string value, Func<string, bool> commit)
    {
        var box = new TextBox { Text = value, Width = 70, Style = (Style)Application.Current.FindResource("Input"), HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(6, 3, 6, 3), VerticalAlignment = VerticalAlignment.Center };
        box.SetResourceReference(BackgroundProperty, "Surface");
        box.LostFocus += (_, _) => { if (!commit(box.Text.Trim())) box.Text = value; else value = box.Text.Trim(); };
        return box;
    }

    // ================= search =================

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    /// <summary>No query: the selected tab. A query: matching rows from every tab, grouped under tab names.</summary>
    private void ApplyFilter()
    {
        string q = SearchBox.Text.Trim().ToLowerInvariant();
        bool searching = q.Length > 0;
        foreach (var r in _rows) r.El.Visibility = !_off.Contains(r.El) && (!searching || r.Keys.Contains(q)) ? Visibility.Visible : Visibility.Collapsed;
        bool any = false;
        foreach (var (tab, panel) in _panels)
        {
            bool tabHas = false;
            foreach (var card in panel.Children.OfType<Border>())
            {
                bool show = _cards[card].Any(r => r.El.Visibility == Visibility.Visible);
                card.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                tabHas |= show;
            }
            panel.Visibility = (searching ? tabHas : tab == _tab) ? Visibility.Visible : Visibility.Collapsed;
            _panelHeads[tab].Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
            any |= tabHas;
        }
        Tabs.Opacity = searching ? 0.4 : 1;
        Tabs.IsEnabled = !searching;
        NoMatches.Visibility = searching && !any ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================= Appearance =================

    private void BuildAppearance(Settings s)
    {
        var theme = new StackPanel();
        var desc = Viz.Text("Built-in or a JSON theme from the themes folder. Changes apply live.", 13, "TextDim");
        desc.Margin = new Thickness(0, 2, 0, 14);
        theme.Children.Add(Viz.Text("Theme", 15, bold: true));
        theme.Children.Add(desc);
        _tiles = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 0, -6, 8) };
        AutomationProperties.SetName(_tiles, "Theme");
        theme.Children.Add(_tiles);
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(Btn("Open themes folder", (_, _) => Open(A.Themes.ThemesFolder)));
        actions.Children.Add(Btn("Import theme…", ImportTheme_Click));
        var how = Btn("How to make a theme with Claude", HowTo_Click, "LinkBtn");
        how.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(how);
        theme.Children.Add(actions);
        _themeWarning = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 12, 0, 0) };
        _themeWarning.Themed(Border.BackgroundProperty, "Surface3").Themed(Border.BorderBrushProperty, "BorderStrong");
        theme.Children.Add(_themeWarning);
        Section("Appearance", (null, "theme dark light system colours colors json import", theme));
        FillThemes();

        _accentBox = new ComboBox { Style = (Style)FindResource("Dropdown"), MinWidth = 150 };
        _accentBox.Items.Add("Windows accent");
        _accentBox.Items.Add("Custom…");
        _accentBox.SelectedIndex = s.AccentMode == "Custom" ? 1 : 0;
        _accentBox.SelectionChanged += (_, _) => { A.Settings.AccentMode = _accentBox.SelectedIndex == 1 ? "Custom" : "System"; ApplyAppearance(); };

        string hex = string.IsNullOrWhiteSpace(s.CustomAccentColor) ? "#2D6B8F" : s.CustomAccentColor;
        var preview = new SolidColorBrush(ColorUtil.Parse(hex));
        var slider = new Slider { Style = (Style)FindResource("HueSliderStyle"), Width = 260, Value = ColorUtil.GetHue(ColorUtil.Parse(hex)), VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) =>
        {
            A.Settings.CustomAccentColor = ColorUtil.ToHex(ColorUtil.FromHsl(e.NewValue, AccentSaturation, AccentLightness));
            preview.Color = ColorUtil.Parse(A.Settings.CustomAccentColor);
            Save();
            A.ApplyThemeAndAccent();
        };
        var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = preview, BorderThickness = new Thickness(1.5), Margin = new Thickness(12, 0, 0, 0) };
        dot.Themed(Border.BorderBrushProperty, "BorderStrong");
        var hue = new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, dot } };

        var card = Section("Appearance",
            ("Accent colour", "Use Windows accent or pick one", _accentBox),
            ("Custom accent", "Drag to pick the hue", hue),
            ("Reduce motion", "Turns off switcher slides and other transitions", Switch(s.ReduceMotion, on => { A.Settings.ReduceMotion = on; Save(); })),
            ("Quick switcher style", "Rolling loop keeps the highlight centred and wraps; full list shows every project and stops at the ends", SwitcherStyle(s)),
            ("Show pill", "Floating timer on the desktop", Switch(s.PillVisible, A.SetPillVisible)));
        _accentRow = _cards[card][0].El;
        _hueRow = _cards[card][1].El;
        _accentSub = (TextBlock)((StackPanel)((Grid)((Border)_accentRow).Child).Children[0]).Children[1];
        RefreshAccentRows();
    }

    private static FrameworkElement SwitcherStyle(Settings s)
    {
        var seg = Viz.Segmented(["Rolling loop", "Full list"], s.QuickSwitcherStyle == "Rolling" ? 0 : 1,
            i => A.SetSwitcherStyle(i == 0 ? "Rolling" : "List"), "Quick switcher style");
        var tryIt = new Button { Content = "Try it", Style = (Style)Application.Current.FindResource("LinkBtn"), Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Opens the switcher (Ctrl+↑). Esc closes it without switching." };
        tryIt.Click += (_, _) => A.OpenSwitcher();
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { seg, tryIt } };
    }

    private void FillThemes()
    {
        _tiles.Children.Clear();
        _tiles.Children.Add(Tile("Light", "Light", null, null));
        _tiles.Children.Add(Tile("Dark", "Dark", null, null));
        _tiles.Children.Add(Tile("System", "System", null, null));
        foreach (var name in A.Themes.CustomThemeNames) _tiles.Children.Add(Tile(name, "Custom", name, "json"));

        var warnings = A.Themes.Warnings;
        _themeWarning.Visibility = warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var text = Viz.Text("▲ " + string.Join(Environment.NewLine + "▲ ", warnings), 13);
        text.TextWrapping = TextWrapping.Wrap;
        _themeWarning.Child = text;
        AutomationProperties.SetLiveSetting(_themeWarning, AutomationLiveSetting.Polite);
    }

    private Button Tile(string label, string mode, string? custom, string? tag)
    {
        var s = A.Settings;
        bool selected = s.ThemeMode == mode && (custom is null || custom.Equals(s.CustomThemeName, StringComparison.OrdinalIgnoreCase))
            || (mode == "System" && s.ThemeMode is not ("Light" or "Dark" or "Custom"));

        UIElement swatch;
        if (mode == "System")
        {
            var g = new Grid { Height = 54 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var l = Preview(ThemeCatalog.Light, new CornerRadius(4, 0, 0, 4));
            var d = Preview(ThemeCatalog.Dark, new CornerRadius(0, 4, 4, 0));
            Grid.SetColumn(d, 1);
            g.Children.Add(l);
            g.Children.Add(d);
            swatch = g;
        }
        else swatch = Preview(custom ?? mode, new CornerRadius(4));

        var name = Viz.Text(label + (selected ? " ✓" : ""), 13);
        if (tag is not null) name.Inlines.Add(new System.Windows.Documents.Run(" · " + tag) { Foreground = (Brush)FindResource("TextDim") });
        name.Margin = new Thickness(0, 6, 0, 0);
        var b = new Button { Content = new StackPanel { Children = { swatch, name } }, Style = (Style)FindResource("RowBtn"), Margin = new Thickness(6) };
        AutomationProperties.SetName(b, label + " theme" + (selected ? ", selected" : ""));
        AutomationProperties.SetAutomationId(b, "Theme" + label);
        if (selected)
            b.Loaded += (_, _) => { if (b.Template.FindName("b", b) is Border bd) { bd.SetResourceReference(Border.BorderBrushProperty, "Accent"); bd.BorderThickness = new Thickness(2); } };
        b.Click += (_, _) =>
        {
            A.Settings.ThemeMode = mode;
            if (custom is not null) A.Settings.CustomThemeName = custom;
            ApplyAppearance();
        };
        return b;
    }

    /// <summary>The theme's background with an accent chip, from its derived tokens.</summary>
    private static Border Preview(string theme, CornerRadius radius)
    {
        var t = A.Themes.Preview(theme);
        static SolidColorBrush B(Rgb c) => new(Color.FromRgb(c.R, c.G, c.B));
        var chip = new Border { Width = 30, Height = 8, CornerRadius = new CornerRadius(2), Background = B(t["Accent"]),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6) };
        return new Border { Height = 54, CornerRadius = radius, Background = B(t["Bg"]), Child = chip };
    }

    private void ApplyAppearance()
    {
        Save();
        A.ApplyThemeAndAccent();
        FillThemes();
        RefreshAccentRows();
    }

    /// <summary>Custom themes carry their own accent, so the accent picker only applies to Light/Dark/System.</summary>
    private void RefreshAccentRows()
    {
        bool own = A.Settings.ThemeMode == "Custom";
        _accentBox.IsEnabled = !own;
        _accentSub.Text = own ? "This theme sets its own accent" : "Use Windows accent or pick one";
        if (!own && A.Settings.AccentMode == "Custom") _off.Remove(_hueRow); else _off.Add(_hueRow);
        ApplyFilter();
    }

    private void ImportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Theme files (*.json)|*.json", Title = "Import theme" };
        if (dlg.ShowDialog() != true) return;
        // Check the file in a scratch folder first so a broken theme never lands in the themes folder.
        var tmp = Directory.CreateTempSubdirectory("tt-theme-");
        try
        {
            File.Copy(dlg.FileName, Path.Combine(tmp.FullName, Path.GetFileName(dlg.FileName)));
            var (themes, errors) = ThemeCatalog.LoadFolder(tmp.FullName);
            if (themes.Count == 0) { InfoPrompt.Show("Couldn't import theme", errors.FirstOrDefault() ?? "The file has no theme in it."); return; }
            File.Copy(dlg.FileName, Path.Combine(A.Themes.ThemesFolder, Path.GetFileName(dlg.FileName)), overwrite: true);
            A.Settings.ThemeMode = "Custom";
            A.Settings.CustomThemeName = themes[0].Name;
            ApplyAppearance(); // the folder watcher refreshes the tiles again shortly; harmless
        }
        catch (Exception ex) { InfoPrompt.Show("Couldn't import theme", ex.Message); }
        finally { try { tmp.Delete(true); } catch { } }
    }

    /// <summary>Writes the theme guide (schema + a ready prompt for Claude) next to the theme files and opens it.</summary>
    private void HowTo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("themes.md");
            if (stream is null) return;
            var path = Path.Combine(A.Themes.ThemesFolder, "How to make a theme.md");
            using (var f = File.Create(path)) stream.CopyTo(f);
            Open(path);
        }
        catch (Exception ex) { InfoPrompt.Show("Couldn't open the guide", ex.Message); }
    }

    private static void Open(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { InfoPrompt.Show("Couldn't open", ex.Message); }
    }

    // ================= Tracking =================

    private void BuildTracking(Settings s)
    {
        Section("Tracking",
            ("Daily target", "Hours a full day should reach; drives the Today meter and the Reports target line",
                Suffix(NumberBox(s.DailyTargetHours.ToString("0.##"), v =>
                {
                    if (!double.TryParse(v, out var h) || h <= 0 || h > 24) return false;
                    A.Settings.DailyTargetHours = h; Save(); return true;
                }), "h")),
            ("Idle threshold", "Minutes without input before asking to keep or discard the idle time",
                Suffix(NumberBox(s.IdleThresholdMinutes.ToString(), v =>
                {
                    if (!int.TryParse(v, out var m) || m <= 0) return false;
                    A.Settings.IdleThresholdMinutes = m; Save(); A.RefreshIdleThreshold(); return true;
                }), "min")),
            ("Prompt for a note", "Ask for an optional note when you stop or switch", Switch(s.PromptForNote, on => { A.Settings.PromptForNote = on; Save(); })),
            ("Show milliseconds", "On the live timer", Switch(s.ShowTimerMilliseconds, A.SetShowTimerMilliseconds)));

        Section("Tracking",
            ("Ctrl+Alt+mouse wheel opens the switcher", "Keep holding Ctrl and scroll to move; let go of Ctrl to switch", Switch(s.WheelSwitcherEnabled, A.SetWheelSwitcherEnabled)),
            ("Show the tray icon", "Left-click opens the flyout, right-click the menu", Switch(s.ShowTrayIcon, A.SetTrayIconVisible)),
            ("Minimise app only", "The window can't be closed by accident; reopen it from the pill or tray icon", Switch(s.MinimizeAppOnly, A.SetMinimizeAppOnly)));

        Section("Tracking",
            ("Start with Windows", "Not reliable from a OneDrive-synced folder: sync may still be mounting the file at sign-in", Switch(StartupRegistration.IsEnabled(), StartupRegistration.SetEnabled)),
            ("Start minimised", "Tray and pill only, no window", Switch(s.StartMinimized, on => { A.Settings.StartMinimized = on; Save(); })));
    }

    private static FrameworkElement Suffix(TextBox box, string unit)
    {
        var u = Viz.Text(unit, 13, "TextDim");
        u.Margin = new Thickness(8, 0, 0, 0);
        u.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { box, u } };
    }

    // ================= AI =================

    private void BuildAi(Settings s)
    {
        Section("AI",
            ("Track AI coding sessions", "Session cost on Today and Reports, and a coding-session lane in the timesheet", Switch(s.AiTrackingEnabled, A.SetAiTrackingEnabled)),
            ("Remember directory", "New sessions in a directory you've already assigned go straight to that project", Switch(s.AiRememberDirectory, on => { A.Settings.AiRememberDirectory = on; Save(); })));

        var endpoints = new WrapPanel();
        foreach (var cls in Enum.GetNames<EndpointClass>())
        {
            var cb = new CheckBox { Content = cls, IsChecked = s.AiEndpointsToTrack.Contains(cls, StringComparer.OrdinalIgnoreCase), Margin = new Thickness(0, 4, 18, 4) };
            cb.SetResourceReference(ForegroundProperty, "Text");
            void Changed(object? _, RoutedEventArgs __)
            {
                A.Settings.AiEndpointsToTrack = endpoints.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Content).ToList();
                Save();
            }
            cb.Checked += Changed;
            cb.Unchecked += Changed;
            endpoints.Children.Add(cb);
        }

        var overrides = new TextBox
        {
            Style = (Style)FindResource("Input"), AcceptsReturn = true, MinHeight = 56, TextWrapping = TextWrapping.NoWrap,
            FontFamily = (FontFamily)FindResource("MonoFont"), Margin = new Thickness(0, 8, 0, 0),
            Text = string.Join(Environment.NewLine, s.AiEndpointOverrides.Select(kv => $"{kv.Key}={kv.Value}")),
        };
        AutomationProperties.SetName(overrides, "Endpoint overrides");
        overrides.LostFocus += (_, _) =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in overrides.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Trim().Split('=', 2);
                if (parts.Length == 2 && parts[0].Trim().Length > 0 && Enum.TryParse<EndpointClass>(parts[1].Trim(), true, out var c))
                    map[parts[0].Trim()] = c.ToString();
            }
            A.Settings.AiEndpointOverrides = map;
            Save();
        };

        Section("AI",
            (null, "endpoints to track api", Stacked("Endpoints to track", "Which API endpoints count as AI sessions", endpoints)),
            (null, "endpoint overrides proxy host", Stacked("Endpoint overrides", "host=Class, one per line. Declare a local proxy, e.g. localhost:4000=Foundry", overrides)));
    }

    /// <summary>Title and hint above a wide control (lists, multi-line boxes).</summary>
    private static FrameworkElement Stacked(string title, string sub, UIElement control)
    {
        var sp = new StackPanel();
        sp.Children.Add(Viz.Text(title, 14));
        var t = Viz.Text(sub, 12, "TextDim");
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 0, 0, 6);
        sp.Children.Add(t);
        sp.Children.Add(control);
        return sp;
    }

    // ================= Data =================

    private void BuildData(Settings s)
    {
        var path = Viz.Text(A.Paths.DataFolder, 12.5, "TextDim", mono: true);
        path.TextWrapping = TextWrapping.Wrap;
        path.Margin = new Thickness(0, 0, 0, 8);
        var open = Btn("Open data folder", (_, _) => Open(A.Paths.DataFolder));
        open.HorizontalAlignment = HorizontalAlignment.Left;
        var folder = new StackPanel { Children = { path, open } };

        var box = new TextBox { Style = (Style)FindResource("Input"), Text = s.DataFolderOverride ?? "", FontSize = 12 };
        AutomationProperties.SetName(box, "Override folder");
        box.LostFocus += (_, _) => { A.Settings.DataFolderOverride = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim(); Save(); };
        var browse = Btn("Browse…", (_, _) =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Choose a folder for IFS Time Tracker data", ShowNewFolderButton = true,
                SelectedPath = string.IsNullOrWhiteSpace(box.Text) ? A.Paths.DataFolder : box.Text,
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                box.Text = dlg.SelectedPath;
                A.Settings.DataFolderOverride = dlg.SelectedPath;
                Save();
            }
        });
        browse.Margin = new Thickness(8, 0, 0, 0);
        var g = new DockPanel { Children = { browse, box } };
        DockPanel.SetDock(browse, Dock.Right);

        Section("Data",
            (null, "data folder location onedrive open", Stacked("Data folder", "Lives in OneDrive by default, so it syncs automatically", folder)),
            (null, "override data folder location browse", Stacked("Override folder", "Leave blank for the default above. Takes effect after restarting the app", g)));
    }

    // ================= Updates =================

    private void BuildUpdates(Settings s)
    {
        _updateStatus = Viz.Text(A.Updates.LastResult ?? "Not checked yet.", 12, "TextDim");
        _updateStatus.TextWrapping = TextWrapping.Wrap;
        _updateStatus.MaxWidth = 360;
        _updateStatus.Margin = new Thickness(0, 0, 12, 0);
        _updateStatus.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_updateStatus, AutomationLiveSetting.Polite);
        var check = Btn("Check now", async (_, _) =>
        {
            _updateStatus.Text = "Checking…";
            _updateStatus.Text = await A.Updates.CheckAsync(force: true) ?? "No update available.";
        });
        Section("Updates",
            ("Check for updates automatically", "Checks GitHub Releases at most once a day and offers to update", Switch(s.CheckForUpdates, on => { A.Settings.CheckForUpdates = on; Save(); })),
            ("Check now", "", new StackPanel { Orientation = Orientation.Horizontal, Children = { _updateStatus, check } }));
    }

    // ================= About =================

    private void BuildAbout()
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        string version = v is null ? "" : $"{v.Major}.{v.Minor}.{v.Build}";
        var notes = Btn("What's new", (_, _) =>
        {
            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("CHANGELOG.md");
                if (stream is null) return;
                using var reader = new StreamReader(stream);
                var text = ReleaseNotes.Extract(reader.ReadToEnd(), version);
                if (text is null) InfoPrompt.Show("What's new", $"No release notes for {version}.");
                else ReleaseNotesPrompt.Show(version, text);
            }
            catch (Exception ex) { InfoPrompt.Show("What's new", ex.Message); }
        });
        Section("About",
            ("IFS Time Tracker", $"Version {version} (beta)", notes),
            ("Log files", "Diagnostic logs for bug reports", Btn("Open logs folder", (_, _) => { Directory.CreateDirectory(Path.Combine(A.Paths.DataFolder, "logs")); Open(Path.Combine(A.Paths.DataFolder, "logs")); })));
    }
}
