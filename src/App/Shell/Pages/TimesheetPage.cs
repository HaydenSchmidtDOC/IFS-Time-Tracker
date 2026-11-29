using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TimeTracker.App.Timesheet;
using TimeTracker.Core;
using TimeTracker.Core.Timesheet;

namespace TimeTracker.App.Shell;

/// <summary>
/// Timesheet page: toolbar over the week calendar. Selecting or drawing a block opens a popover
/// beside it (in-tree, so it follows the window and theme). Every change goes through
/// <see cref="TimesheetEditor"/>; Editor.Changed reaches here through App.StateChanged.
/// Week navigation keeps the old window's controls (see <see cref="WeekNav"/>); Ctrl+wheel zooms.
/// </summary>
public sealed class TimesheetPage : UserControl
{
    private static App A => App.Current;

    private readonly CalendarView _cal = new();
    private readonly Canvas _overlay = new() { ClipToBounds = true };
    private readonly Border _pop = new() { Visibility = Visibility.Collapsed, Width = 280 };
    private Func<Rect?>? _popAnchor;
    private readonly Border _snack;
    private readonly TextBlock _snackText = Viz.Text("", 13);
    private readonly Button _snackUndo;
    private readonly DispatcherTimer _snackTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly Button _weekBtn, _undoBtn, _redoBtn, _layersBtn, _moreBtn;
    private readonly TextBlock _weekTotal = Viz.Text("", 13, "TextDim", mono: true);
    private DateTime _week = MondayOf(DateTime.Today);
    private bool _dirty = true;

    private static DateTime MondayOf(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    public TimesheetPage()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- toolbar ----
        var bar = new DockPanel { Margin = new Thickness(24, 18, 24, 12), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Icon("", "Previous week (Left)", () => Step(-1)));
        left.Children.Add(TextBtn("Today", "This week", () => GoTo(DateTime.Today), margin: 4));
        left.Children.Add(Icon("", "Next week (Right)", () => Step(1)));
        _weekBtn = TextBtn("", "Pick a week", OpenDatePicker, margin: 8);
        _weekBtn.FontSize = 15;
        left.Children.Add(_weekBtn);
        _weekTotal.Margin = new Thickness(12, 0, 0, 0);
        left.Children.Add(_weekTotal);
        _undoBtn = Icon("", "Undo (Ctrl+Z)", () => A.Editor.Undo());
        _undoBtn.Margin = new Thickness(20, 0, 0, 0);
        left.Children.Add(_undoBtn);
        _redoBtn = Icon("", "Redo (Ctrl+Y)", () => A.Editor.Redo());
        left.Children.Add(_redoBtn);
        bar.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _layersBtn = TextBtn("Layers ▾", "Choose what the calendar shows", () => OpenLayers(), margin: 0);
        right.Children.Add(_layersBtn);
        _moreBtn = Icon("", "Snap, zoom and shortcuts", () => OpenMore());
        _moreBtn.Margin = new Thickness(6, 0, 0, 0);
        right.Children.Add(_moreBtn);
        right.Children.Add(TextBtn("Add time", "Add time by hand", AddTime, margin: 12));
        var send = TextBtn("Send to IFS", "Open Submit on this week", SendToIfs, margin: 6);
        send.Style = (Style)FindResource("BtnAccent");
        right.Children.Add(send);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        root.Children.Add(bar);

        // ---- calendar + overlay (popover, snackbar) ----
        var body = new Grid { Margin = new Thickness(24, 0, 24, 16) };
        var card = new Border { Child = _cal, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), ClipToBounds = true };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        body.Children.Add(card);
        body.Children.Add(_overlay);
        _pop.Style = (Style)FindResource("Card");
        _pop.Padding = new Thickness(16, 14, 16, 14);
        _pop.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.25 };
        _overlay.Children.Add(_pop);
        _pop.KeyDown += (_, e) => { if (e.Key == Key.Escape) { ClosePopover(); _cal.Select(null); Focus(); e.Handled = true; } };

        _snackUndo = new Button { Content = "Undo", Style = (Style)FindResource("LinkBtn"), Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _snackUndo.Click += (_, _) => { A.Editor.Undo(); HideSnack(); };
        _snack = new Border
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _snackText, _snackUndo } },
            Padding = new Thickness(16, 10, 16, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 18),
            Visibility = Visibility.Collapsed,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.25 },
        };
        _snack.SetResourceReference(Border.BackgroundProperty, "Surface2");
        _snack.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_snackText, System.Windows.Automation.AutomationLiveSetting.Polite);
        body.Children.Add(_snack);
        _snackTimer.Tick += (_, _) => HideSnack();
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Content = root;
        System.Windows.Automation.AutomationProperties.SetAutomationId(_cal, "TimesheetCalendar");

        // ---- behaviour ----
        _cal.SelectionChanged += it => { if (it is null) ClosePopover(); else ShowBlockPopover(it); };
        _cal.SpanDrawn += ShowAddPopover;
        _cal.EditDropped += (label, edits) => Apply(label, edits);
        _cal.ContextRequested += ShowMenu;
        _cal.ViewChanged += PlacePopover;
        _cal.PreviewMouseDown += (_, _) => { if (!IsKeyboardFocused) Focus(); }; // keys go to the page, not a popover field
        PreviewKeyDown += OnKey; // before WeekNav, so arrows nudge a selected block instead of changing week
        WeekNav.Attach(this, () => true, Step, _cal.HeaderStrip);

        A.StateChanged += () => { if (IsVisible && !_cal.IsInteracting) Reload(); else _dirty = true; };
        A.Tick += () => { if (IsVisible) { _cal.Tick(); UpdateTotals(); } };
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue && _dirty) Reload(); if (!(bool)e.NewValue) { ClosePopover(); _cal.ClearDraft(); } };
    }

    // ================= toolbar =================

    private Button Icon(string glyph, string tip, Action click)
    {
        var b = new Button { Content = new TextBlock { Text = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 },
            Style = (Style)FindResource("IconBtn"), ToolTip = tip, Width = 32, Height = 32 };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private Button TextBtn(string text, string tip, Action click, double margin)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("Btn"), ToolTip = tip, Margin = new Thickness(margin, 0, 0, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private void Step(int weeks) => GoTo(_week.AddDays(7 * weeks), weeks);

    private void GoTo(DateTime day, int direction = 0)
    {
        var monday = MondayOf(day);
        if (direction == 0) direction = monday.CompareTo(_week);
        if (monday == _week && !_dirty) return;
        _week = monday;
        ClosePopover();
        Reload();
        WeekNav.Slide(_cal, direction);
    }

    private void Reload()
    {
        _dirty = false;
        _cal.Load(_week, A.Settings.TimesheetWeekends, A.Settings.TimesheetAiLane && A.Settings.AiTrackingEnabled);
        var end = _week.AddDays(6);
        _weekBtn.Content = (_week.Month == end.Month ? $"{_week:%d} – {end:d MMM yyyy}" : $"{_week:d MMM} – {end:d MMM yyyy}") + "  ▾";
        System.Windows.Automation.AutomationProperties.SetName(_weekBtn, $"Week of {_week:d MMMM yyyy}. Pick a week");
        _undoBtn.IsEnabled = A.Editor.CanUndo;
        _undoBtn.ToolTip = A.Editor.CanUndo ? $"Undo {A.Editor.UndoLabel?.ToLowerInvariant()} (Ctrl+Z)" : "Nothing to undo";
        _redoBtn.IsEnabled = A.Editor.CanRedo;
        _redoBtn.ToolTip = A.Editor.CanRedo ? $"Redo {A.Editor.RedoLabel?.ToLowerInvariant()} (Ctrl+Y)" : "Nothing to redo";
        UpdateTotals();
        if (_cal.Selected is { } sel) ShowBlockPopover(sel); else ClosePopover();
    }

    private void UpdateTotals()
    {
        double h = _cal.WeekHours;
        _weekTotal.Text = $"Week {h:0.0} h";
    }

    private void OpenDatePicker()
    {
        // shortcut: the stock Calendar control is only lightly themed; style it in the Phase 6 pass.
        var cal = new System.Windows.Controls.Calendar { SelectedDate = _week, DisplayDate = _week, IsTodayHighlighted = true, FirstDayOfWeek = DayOfWeek.Monday };
        var popup = new Popup { PlacementTarget = _weekBtn, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Child = cal, Padding = new Thickness(4), CornerRadius = new CornerRadius(6) } };
        ((Border)popup.Child).SetResourceReference(Border.BackgroundProperty, "Surface");
        cal.SelectedDatesChanged += (_, _) => { if (cal.SelectedDate is { } d) { popup.IsOpen = false; GoTo(d); } };
        popup.IsOpen = true;
        cal.Focus();
    }

    private ContextMenu Menu(UIElement target)
        => new() { PlacementTarget = target, Placement = PlacementMode.Bottom };

    private static MenuItem Item(string header, Action? click, string gesture = "", bool on = false, bool enabled = true)
    {
        var mi = new MenuItem { Header = (on ? "✓  " : "     ") + header, InputGestureText = gesture, IsEnabled = enabled };
        if (click is not null) mi.Click += (_, _) => click();
        return mi;
    }

    private void OpenLayers()
    {
        var m = Menu(_layersBtn);
        m.Items.Add(Item("Weekends", () => { A.Settings.TimesheetWeekends ^= true; Save(); Reload(); }, on: A.Settings.TimesheetWeekends));
        if (A.Settings.AiTrackingEnabled)
            m.Items.Add(Item("AI sessions lane", () => { A.Settings.TimesheetAiLane ^= true; Save(); Reload(); }, on: A.Settings.TimesheetAiLane));
        m.Items.Add(Item("Teams meetings (coming later)", null, enabled: false));
        m.IsOpen = true;
    }

    private void OpenMore()
    {
        var m = Menu(_moreBtn);
        foreach (var min in new[] { 1, 5, 10, 15, 30 })
            m.Items.Add(Item($"Snap to {min} min", () => { A.Settings.DragSnapMinutes = min; Save(); }, on: A.Settings.DragSnapMinutes == min));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Zoom in", () => _cal.Zoom(1.15), "Ctrl+wheel"));
        m.Items.Add(Item("Zoom out", () => _cal.Zoom(1 / 1.15)));
        m.Items.Add(Item("Reset zoom", _cal.ResetZoom, "Ctrl+0"));
        m.Items.Add(new Separator());
        foreach (var (what, keys) in new[]
        {
            ("Draw on empty space", "add"), ("Drag a block / its edge", "move / resize"), ("No snap while dragging", "Alt"),
            ("Nudge / change day", "↑↓ / ←→"), ("Resize end", "Shift+↑↓"), ("Duplicate", "Ctrl+D"), ("Delete", "Del"),
            ("Undo / redo", "Ctrl+Z / Ctrl+Y"), ("Change week", "←→, Shift+wheel"),
        })
            m.Items.Add(Item(what, null, keys, enabled: false));
        m.IsOpen = true;
    }

    private static void Save() => A.Store.SaveSettings(A.Settings);

    private void AddTime()
    {
        var day = DateTime.Today >= _week && DateTime.Today <= _week.AddDays(6) ? DateTime.Today : _week;
        AddTimeDialog.Ask(Window.GetWindow(this), day);
    }

    private void SendToIfs()
    {
        A.ShowPage("Submit");
        (Window.GetWindow(this) as AppWindow)?.Page<SubmitPage>("Submit")?.ShowWeekOf(_week);
    }

    // ================= editing =================

    private bool Apply(string label, params (TimeBlock Row, DateTime Start, DateTime End)[] edits)
    {
        var pairs = edits.Select(e => (e.Row, new TimeBlock
        {
            StartLocal = e.Start, EndLocal = e.End, DurationSeconds = (long)(e.End - e.Start).TotalSeconds,
            Notes = e.Row.Notes,
        })).ToArray();
        if (A.Editor.Execute(A.Editor.Update(label, pairs))) return true;
        Snack("Couldn't save that change: the block changed on disk. The view has been refreshed.", undo: false);
        Reload();
        return false;
    }

    /// <summary>Why [start, end) can't hold <paramref name="row"/>, or null if it can.</summary>
    private string? Problem(TimeBlock row, DateTime start, DateTime end)
    {
        if (end <= start) return "End must be after start";
        if (!BlockEditRules.StaysInMonthFile(row.StartLocal, start)) return "Can't move a block into another month";
        if (!_cal.IsFree(start, end, row.Id)) return "Overlaps another block";
        return null;
    }

    private void Nudge(CalendarView.Item it, TimeSpan startBy, TimeSpan endBy, string label)
    {
        if (it.Live) return;
        var row = it.Row;
        var (s, e) = (row.StartLocal + startBy, row.EndLocal + endBy);
        if (e - s < TimeSpan.FromMinutes(1)) return;
        if (Problem(row, s, e) is { } why) { Snack(why, undo: false); return; }
        Apply(label, (row, s, e));
    }

    private void Delete(CalendarView.Item it)
    {
        if (it.Live) return;
        var row = it.Row;
        ClosePopover();
        if (!A.Editor.Execute(A.Editor.Delete(row))) { Snack("Couldn't delete: the block changed on disk.", undo: false); Reload(); return; }
        var len = row.EndLocal - row.StartLocal;
        Snack($"Block deleted ({row.ProjectCode}, {(int)len.TotalHours}:{len.Minutes:00})", undo: true);
    }

    /// <summary>Copy placed right after the block, if that time is free.</summary>
    private void Duplicate(CalendarView.Item it)
    {
        if (it.Live) return;
        var row = it.Row;
        var len = row.EndLocal - row.StartLocal;
        var (s, e) = (row.EndLocal, row.EndLocal + len);
        if (Problem(row, s, e) is not null) { Snack("No free time right after this block to duplicate into", undo: false); return; }
        var copy = Copy(row, s, e);
        if (A.Editor.Execute(A.Editor.Add(copy))) Snack($"Duplicated {row.ProjectCode}", undo: true);
    }

    private void Split(CalendarView.Item it, DateTime at)
    {
        if (it.Live) return;
        var row = it.Row;
        int grid = Math.Max(1, A.Settings.DragSnapMinutes);
        at = row.StartLocal.Date.AddMinutes(Math.Round((at - row.StartLocal.Date).TotalMinutes / grid) * grid);
        var min = TimeSpan.FromMinutes(Math.Max(1, A.Settings.MinSplitBlockMinutes));
        if (at - row.StartLocal < min || row.EndLocal - at < min) { Snack($"Both parts need at least {min.TotalMinutes:0} min", undo: false); return; }
        var shorten = A.Editor.Update("Shorten", (row, new TimeBlock { StartLocal = row.StartLocal, EndLocal = at, DurationSeconds = (long)(at - row.StartLocal).TotalSeconds, Notes = row.Notes }));
        if (A.Editor.Execute(A.Editor.Batch("Split block", shorten, A.Editor.Add(Copy(row, at, row.EndLocal)))))
            Snack($"Split at {at:HH:mm}", undo: true);
    }

    private static TimeBlock Copy(TimeBlock row, DateTime s, DateTime e) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        ProjectId = row.ProjectId, ProjectCode = row.ProjectCode, Asn = row.Asn, ProjectName = row.ProjectName,
        StartLocal = s, EndLocal = e, DurationSeconds = (long)(e - s).TotalSeconds, Notes = row.Notes,
    };

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool typing = Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem;
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (mods == ModifierKeys.Control && !typing)
        {
            switch (key)
            {
                case Key.Z: A.Editor.Undo(); e.Handled = true; return;
                case Key.Y: A.Editor.Redo(); e.Handled = true; return;
                case Key.D0 or Key.NumPad0: _cal.ResetZoom(); e.Handled = true; return;
                case Key.D when _cal.Selected is { } d: Duplicate(d); e.Handled = true; return;
            }
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z && !typing) { A.Editor.Redo(); e.Handled = true; return; }
        if (key == Key.Escape)
        {
            if (_pop.Visibility == Visibility.Visible || _cal.Selected is not null) { ClosePopover(); _cal.ClearDraft(); _cal.Select(null); e.Handled = true; }
            return;
        }
        if (typing || _cal.Selected is not { } it) return;
        var step = TimeSpan.FromMinutes(Math.Max(1, A.Settings.DragSnapMinutes));
        switch (key, mods)
        {
            case (Key.Delete or Key.Back, ModifierKeys.None): Delete(it); break;
            case (Key.Up, ModifierKeys.None): Nudge(it, -step, -step, "Nudge block"); break;
            case (Key.Down, ModifierKeys.None): Nudge(it, step, step, "Nudge block"); break;
            case (Key.Left, ModifierKeys.None): Nudge(it, TimeSpan.FromDays(-1), TimeSpan.FromDays(-1), "Move block"); break;
            case (Key.Right, ModifierKeys.None): Nudge(it, TimeSpan.FromDays(1), TimeSpan.FromDays(1), "Move block"); break;
            case (Key.Up, ModifierKeys.Shift): Nudge(it, TimeSpan.Zero, -step, "Resize block"); break;
            case (Key.Down, ModifierKeys.Shift): Nudge(it, TimeSpan.Zero, step, "Resize block"); break;
            case (Key.Enter, ModifierKeys.None): ShowBlockPopover(it, focus: true); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ShowMenu(CalendarView.Item it, DateTime at)
    {
        var m = new ContextMenu { Placement = PlacementMode.MousePoint };
        if (it.Live)
            m.Items.Add(Item("Running now. Stop or switch from the tray", null, enabled: false));
        else
        {
            m.Items.Add(Item("Edit…", () => ShowBlockPopover(it, focus: true), "Enter"));
            m.Items.Add(Item($"Split at {at:HH:mm}", () => Split(it, at)));
            m.Items.Add(Item("Duplicate", () => Duplicate(it), "Ctrl+D"));
            m.Items.Add(new Separator());
            m.Items.Add(Item("Delete", () => Delete(it), "Del"));
        }
        m.IsOpen = true;
    }

    // ================= popovers =================

    private List<Project> PickableProjects(string? keepId)
        => A.Tracker.Projects.Where(p => p.Enabled || p.Id == keepId).OrderBy(p => p.Order).ToList();

    private ComboBox ProjectBox(string? selectedId)
    {
        var box = new ComboBox { Style = (Style)FindResource("Dropdown"), Margin = new Thickness(0, 4, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(box, "Project");
        foreach (var p in PickableProjects(selectedId))
        {
            var item = new ComboBoxItem { Content = string.IsNullOrWhiteSpace(p.Name) ? p.Code : $"{p.Code} · {p.Name}", Tag = p };
            box.Items.Add(item);
            if (p.Id == selectedId) box.SelectedItem = item;
        }
        if (box.SelectedIndex < 0 && box.Items.Count > 0) box.SelectedIndex = 0;
        return box;
    }

    private TextBox Field(string text, string name)
    {
        var tb = new TextBox { Text = text, Style = (Style)FindResource("Input"), Margin = new Thickness(0, 4, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(tb, name);
        return tb;
    }

    private static TextBlock Label(string text) => Viz.Text(text, 12, "TextDim");

    private void ShowBlockPopover(CalendarView.Item it, bool focus = false)
    {
        var row = it.Row;
        string key = it.Key;
        var sp = new StackPanel();
        sp.Children.Add(Viz.Text(it.Live ? "Running now" : "Selected block", 12, "TextFaint"));
        if (it.Live)
        {
            sp.Children.Add(Viz.Text($"{row.ProjectCode} · {row.ProjectName}", 14, bold: true));
            var hint = Viz.Text($"Started {row.StartLocal:ddd HH:mm}. Stop or switch from the tray or pill; it can be edited once it has stopped.", 12, "TextDim");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 6, 0, 0);
            sp.Children.Add(hint);
            OpenPopover(sp, () => Anchor(key), focus: null);
            return;
        }

        bool spansDays = row.EndLocal - row.StartLocal > TimeSpan.FromDays(1);
        sp.Children.Add(new FrameworkElement { Height = 6 });
        sp.Children.Add(Label("Project"));
        var project = ProjectBox(row.ProjectId);
        sp.Children.Add(project);
        var times = new Grid();
        times.ColumnDefinitions.Add(new ColumnDefinition());
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        times.ColumnDefinitions.Add(new ColumnDefinition());
        var start = Field(row.StartLocal.ToString("HH:mm"), "Start time");
        var end = Field(row.EndLocal == row.StartLocal.Date.AddDays(1) ? "24:00" : row.EndLocal.ToString("HH:mm"), "End time");
        start.IsEnabled = end.IsEnabled = !spansDays;
        var sCol = new StackPanel { Children = { Label("Start"), start } };
        var eCol = new StackPanel { Children = { Label("End"), end } };
        Grid.SetColumn(eCol, 2);
        times.Children.Add(sCol);
        times.Children.Add(eCol);
        sp.Children.Add(times);
        if (spansDays) sp.Children.Add(Hint("Spans more than a day: drag its edges to change the times."));
        sp.Children.Add(Label("Note"));
        var note = Field(row.Notes, "Note");
        note.AcceptsReturn = false;
        sp.Children.Add(note);
        var error = Hint("");
        error.SetResourceReference(TextBlock.ForegroundProperty, "Live");
        error.Visibility = Visibility.Collapsed;
        sp.Children.Add(error);

        void SaveEdits()
        {
            var p = (project.SelectedItem as ComboBoxItem)?.Tag as Project;
            DateTime s = row.StartLocal, e = row.EndLocal;
            if (!spansDays)
            {
                if (!TryTime(start.Text, out var st) || !TryTime(end.Text, out var et)) { Show(error, "Use times like 09:30"); return; }
                s = row.StartLocal.Date + st;
                e = row.StartLocal.Date + et;
                if (e <= s) e = e.AddDays(1); // past midnight
            }
            if (Problem(row, s, e) is { } why) { Show(error, why); return; }
            bool projectChanged = p is not null && p.Id != row.ProjectId;
            if (s == row.StartLocal && e == row.EndLocal && note.Text.Trim() == row.Notes && !projectChanged) { ClosePopover(); return; }
            var after = new TimeBlock { StartLocal = s, EndLocal = e, DurationSeconds = (long)(e - s).TotalSeconds, Notes = note.Text.Trim() };
            if (projectChanged) { after.ProjectId = p!.Id; after.ProjectCode = p.Code; after.Asn = p.Asn; after.ProjectName = p.Name; }
            if (A.Editor.Execute(A.Editor.Update("Edit block", (row, after)))) { ClosePopover(); Focus(); }
            else Show(error, "Couldn't save: the block changed on disk");
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var save = new Button { Content = "Save", Style = (Style)FindResource("BtnAccent"), Margin = new Thickness(0, 0, 6, 6) };
        save.Click += (_, _) => SaveEdits();
        buttons.Children.Add(save);
        foreach (var (text, act) in new (string, Action)[]
        {
            ("Split", () => Split(it, row.StartLocal + (row.EndLocal - row.StartLocal) / 2)),
            ("Duplicate", () => Duplicate(it)),
            ("Delete", () => Delete(it)),
        })
        {
            var b = new Button { Content = text, Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => act();
            buttons.Children.Add(b);
        }
        sp.Children.Add(buttons);
        sp.KeyDown += (_, e) => { if (e.Key == Key.Enter && e.OriginalSource is TextBox) { SaveEdits(); e.Handled = true; } };
        OpenPopover(sp, () => Anchor(key), focus ? note : null);
    }

    private void ShowAddPopover(DateTime start, DateTime end)
    {
        var sp = new StackPanel();
        var len = end - start;
        sp.Children.Add(Viz.Text("Add time", 12, "TextFaint"));
        sp.Children.Add(Viz.Text($"{start:ddd d MMM}  {start:HH:mm} – {(end == start.Date.AddDays(1) ? "24:00" : end.ToString("HH:mm"))} · {(int)len.TotalHours}:{len.Minutes:00}", 14, bold: true));
        sp.Children.Add(new FrameworkElement { Height = 8 });
        sp.Children.Add(Label("Project"));
        var defaultId = A.Tracker.Active?.Id ?? A.Tracker.LastActive?.Id;
        var project = ProjectBox(defaultId);
        sp.Children.Add(project);
        sp.Children.Add(Label("Note"));
        var note = Field("", "Note");
        sp.Children.Add(note);
        var error = Hint("");
        error.SetResourceReference(TextBlock.ForegroundProperty, "Live");
        error.Visibility = Visibility.Collapsed;
        sp.Children.Add(error);

        void Add()
        {
            if ((project.SelectedItem as ComboBoxItem)?.Tag is not Project p) { Show(error, "Add a project first (Projects page)"); return; }
            if (!_cal.IsFree(start, end, null)) { Show(error, "Overlaps another block"); return; }
            var block = new TimeBlock
            {
                Id = Guid.NewGuid().ToString("N"),
                ProjectId = p.Id, ProjectCode = p.Code, Asn = p.Asn, ProjectName = p.Name,
                StartLocal = start, EndLocal = end, DurationSeconds = (long)(end - start).TotalSeconds, Notes = note.Text.Trim(),
            };
            if (A.Editor.Execute(A.Editor.Add(block))) { ClosePopover(); _cal.ClearDraft(); Focus(); }
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var add = new Button { Content = "Add", Style = (Style)FindResource("BtnAccent"), Margin = new Thickness(0, 0, 6, 0) };
        add.Click += (_, _) => Add();
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("Btn") };
        cancel.Click += (_, _) => { ClosePopover(); _cal.ClearDraft(); Focus(); };
        buttons.Children.Add(add);
        buttons.Children.Add(cancel);
        sp.Children.Add(buttons);
        sp.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } else if (e.Key == Key.Escape) { _cal.ClearDraft(); } };
        _cal.Select(null, raise: false);
        OpenPopover(sp, () => _cal.DraftBounds(_overlay), project);
    }

    private static TextBlock Hint(string text)
    {
        var t = Viz.Text(text, 12, "TextDim");
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, -4, 0, 8);
        return t;
    }

    private static void Show(TextBlock error, string text) { error.Text = text; error.Visibility = Visibility.Visible; }

    private static bool TryTime(string text, out TimeSpan t)
    {
        text = text.Trim();
        if (text == "24:00") { t = TimeSpan.FromDays(1); return true; }
        return TimeSpan.TryParseExact(text, new[] { @"h\:mm", @"hh\:mm", "hhmm", "hmm" }, null, out t) && t < TimeSpan.FromDays(1);
    }

    private Rect? Anchor(string key)
        => _cal.Items.FirstOrDefault(i => i.Key == key && i.El.IsVisible) is { } it ? _cal.BoundsOf(it.El, _overlay) : null;

    private void OpenPopover(UIElement content, Func<Rect?> anchor, IInputElement? focus)
    {
        _pop.Child = content;
        _popAnchor = anchor;
        _pop.Visibility = Visibility.Visible;
        PlacePopover();
        if (focus is not null) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Keyboard.Focus(focus));
    }

    private void ClosePopover()
    {
        _pop.Visibility = Visibility.Collapsed;
        _pop.Child = null;
        _popAnchor = null;
    }

    /// <summary>Beside the anchor (right if it fits, else left), kept inside the calendar.</summary>
    private void PlacePopover()
    {
        if (_popAnchor is null || _pop.Visibility != Visibility.Visible) return;
        if (_popAnchor() is not { } r) return;
        _pop.Measure(new Size(_pop.Width, double.PositiveInfinity));
        var size = _pop.DesiredSize;
        double w = _overlay.ActualWidth, h = _overlay.ActualHeight;
        double x = r.Right + 8 + size.Width <= w - 8 ? r.Right + 8 : r.Left - 8 - size.Width;
        Canvas.SetLeft(_pop, Math.Clamp(x, 8, Math.Max(8, w - size.Width - 8)));
        Canvas.SetTop(_pop, Math.Clamp(r.Top, 8, Math.Max(8, h - size.Height - 8)));
    }

    // ================= snackbar =================

    private void Snack(string text, bool undo)
    {
        _snackText.Text = text;
        _snackUndo.Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
        _snack.Visibility = Visibility.Visible;
        _snackTimer.Stop();
        _snackTimer.Start();
    }

    private void HideSnack()
    {
        _snackTimer.Stop();
        _snack.Visibility = Visibility.Collapsed;
    }
}
