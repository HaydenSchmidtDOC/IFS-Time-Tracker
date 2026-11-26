using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using TimeTracker.App.UI;
using TimeTracker.Core;

namespace TimeTracker.App.Shell;

/// <summary>Projects: a table with ASN, this week's hours and last use; add, edit, delete,
/// set active and drag to reorder.</summary>
public partial class ProjectsPage : UserControl
{
    private static App A => App.Current;

    private List<Project> _projects = new();
    private List<FrameworkElement> _rowElements = new();

    // drag state — all reset when not dragging
    private int    _dragFromIndex    = -1;
    private int    _dragToIndex      = -1;
    private double _dragCursorOffsetY;
    private double _dragRowHeight;
    private double[] _naturalRowTops  = [];
    private Popup?   _dragGhost;

    public ProjectsPage()
    {
        InitializeComponent();
        ShowAsn.IsChecked = A.Settings.ShowAsnInMainList;
        ShowAsn.Checked += (_, _) => A.SetShowAsnInMainList(true);
        ShowAsn.Unchecked += (_, _) => A.SetShowAsnInMainList(false);
        BuildHeader();
        // Re-read on every visit: projects can change elsewhere (Today's Add, the AI picker).
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Reload(); };
        Reload();
    }

    // Hours this week and last day used, keyed by project id (code for old rows without one).
    private Dictionary<string, double> _weekHours = [];
    private Dictionary<string, DateTime> _lastUsed = [];

    private void Reload()
    {
        _projects = A.Tracker.Projects.Select(Clone).ToList();
        var today = DateTime.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var blocks = A.Tracker.BlocksIn(today.AddDays(-90), today);
        static string Key(TimeBlock b) => string.IsNullOrEmpty(b.ProjectId) ? b.ProjectCode : b.ProjectId;
        _weekHours = blocks.Where(b => b.StartLocal >= monday).GroupBy(Key).ToDictionary(g => g.Key, g => g.Sum(b => b.DurationSeconds) / 3600.0);
        _lastUsed = blocks.GroupBy(Key).ToDictionary(g => g.Key, g => g.Max(b => b.StartLocal.Date));
        int active = _projects.Count(p => p.Enabled);
        Summary.Text = _projects.Count == 0 ? "Add a project to start tracking."
            : $"{active} active" + (active < _projects.Count ? $" · {_projects.Count - active} inactive" : "");
        RebuildProjectRows();
    }

    private static Project Clone(Project p) => new() { Id = p.Id, Code = p.Code, Asn = p.Asn, Name = p.Name, Color = p.Color, Order = p.Order, Enabled = p.Enabled };

    // Columns: handle, swatch, project, ASN, this week, last used, active, actions.
    private static void Columns(Grid g)
    {
        foreach (var w in new[] { 20.0, 24, -1, 170, 80, 100, 64, 110 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
    }

    private void BuildHeader()
    {
        Columns(Header);
        string[] titles = ["", "", "Project", "ASN (IFS activity)", "This week", "Last used", "Active", ""];
        for (int i = 0; i < titles.Length; i++)
        {
            var t = Viz.Text(titles[i], 12, "TextDim");
            if (i == 4) { t.HorizontalAlignment = HorizontalAlignment.Right; t.Margin = new Thickness(0, 0, 16, 0); }
            if (i is 5 or 6) t.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(t, i);
            Header.Children.Add(t);
        }
    }

    // ================= Projects =================
    // Drag uses mouse capture (not WPF DragDrop) so we can:
    //   • show a floating ghost that follows the cursor
    //   • animate the other rows sliding aside as the ghost crosses their midpoints
    // Items use TranslateTransform for the visual shift; layout positions are unchanged so the
    // StackPanel height stays constant throughout the drag.

    private void RebuildProjectRows()
    {
        CleanUpDrag();
        foreach (var el in _rowElements) { el.Opacity = 1; el.RenderTransform = null; }

        ProjectsList.Items.Clear();
        _rowElements.Clear();

        foreach (var p in _projects)
        {
            var row = (FrameworkElement)BuildProjectRow(p);
            _rowElements.Add(row);
            ProjectsList.Items.Add(row);
        }

        if (_projects.Count == 0)
        {
            var empty = Viz.Text("No projects yet. Use ＋ New project to add one.", 13, "TextDim");
            empty.Margin = new Thickness(18, 10, 18, 18);
            ProjectsList.Items.Add(empty);
        }
    }

    // Controls inside a row (switch, buttons, ASN link) are tagged so a press on them never starts a drag.
    private static readonly object NoDragZone = new();

    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private UIElement BuildProjectRow(Project p)
    {
        // Background is set (even though transparent) so the row's blank space is hit-testable and can start a drag.
        var grid = new Grid { Background = Brushes.Transparent, MinHeight = 48, Margin = new Thickness(12, 0, 12, 0) };
        Columns(grid);
        var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false, Margin = new Thickness(-12, 0, -12, 0) };
        line.SetResourceReference(Border.BorderBrushProperty, "Border");
        var hoverBg = new Border { IsHitTestVisible = false, Margin = new Thickness(-12, 1, -12, 0) };
        Grid.SetColumnSpan(line, 8);
        Grid.SetColumnSpan(hoverBg, 8);
        grid.MouseEnter += (_, _) => hoverBg.SetResourceReference(Border.BackgroundProperty, "Surface3");
        grid.MouseLeave += (_, _) => hoverBg.Background = null;
        grid.Children.Add(hoverBg);
        grid.Children.Add(line);

        var handle = Viz.Text("\uE76F", 14, "TextFaint");
        handle.FontFamily = Icons;
        handle.VerticalAlignment = VerticalAlignment.Center;
        handle.Cursor = Cursors.SizeNS;
        handle.ToolTip = "Drag to reorder";
        grid.Children.Add(handle);

        var dot = new Rectangle { Width = 12, Height = 12, RadiusX = 3, RadiusY = 3, VerticalAlignment = VerticalAlignment.Center };
        ApplySwatchAppearance(dot, p);
        Grid.SetColumn(dot, 1);
        grid.Children.Add(dot);

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
        var code = Viz.Text(p.Code, 13.5, bold: true);
        code.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Children.Add(code);
        if (!string.IsNullOrWhiteSpace(p.Name) && p.Name != p.Code)
        {
            var name = Viz.Text(p.Name, 12.5, "TextDim");
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Children.Add(name);
        }
        Grid.SetColumn(label, 2);
        grid.Children.Add(label);

        FrameworkElement asn;
        if (string.IsNullOrWhiteSpace(p.Asn))
        {
            var add = new Button { Content = "▲ add ASN", Style = (Style)FindResource("LinkBtn"), HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Submit needs an ASN to map this project to an IFS activity" };
            add.Click += (_, _) => EditProject(p);
            asn = add;
        }
        else asn = Viz.Text(p.Asn, 13, "TextDim", mono: true);
        asn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(asn, 3);
        grid.Children.Add(asn);

        double wk = _weekHours.GetValueOrDefault(p.Id) + _weekHours.GetValueOrDefault(p.Code);
        var week = Viz.Text(wk > 0 ? $"{wk:0.0} h" : "—", 13, wk > 0 ? "Text" : "TextFaint", mono: true);
        week.HorizontalAlignment = HorizontalAlignment.Right;
        week.VerticalAlignment = VerticalAlignment.Center;
        week.Margin = new Thickness(0, 0, 16, 0);
        Grid.SetColumn(week, 4);
        grid.Children.Add(week);

        var used = new[] { p.Id, p.Code }.Where(_lastUsed.ContainsKey).Select(k => _lastUsed[k]).DefaultIfEmpty().Max();
        var lastText = Viz.Text(used == default ? "—" : LastUsed(used), 13, "TextDim");
        lastText.VerticalAlignment = VerticalAlignment.Center;
        lastText.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(lastText, 5);
        grid.Children.Add(lastText);

        var active = new CheckBox { IsChecked = p.Enabled, Style = (Style)FindResource("Switch"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(active, $"{p.Code} active");
        RoutedEventHandler toggle = (_, _) => { p.Enabled = active.IsChecked == true; A.Tracker.UpdateProjects(_projects); Reload(); };
        active.Checked += toggle;
        active.Unchecked += toggle;
        Grid.SetColumn(active, 6);
        grid.Children.Add(active);

        var editBtn = new Button { Content = "Edit", Style = (Style)FindResource("Btn"), FontSize = 12, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        editBtn.Click += (_, _) => EditProject(p);
        System.Windows.Automation.AutomationProperties.SetName(editBtn, $"Edit {p.Code}");
        var delBtn = new Button { Content = "\uE74D", FontFamily = Icons, Style = (Style)FindResource("Btn"),
            FontSize = 12, Padding = new Thickness(8, 5, 8, 5), ToolTip = "Delete project (its logged time stays in your history)" };
        System.Windows.Automation.AutomationProperties.SetName(delBtn, $"Delete {p.Code}");
        delBtn.Click += (_, _) => { _projects.Remove(p); A.Tracker.UpdateProjects(_projects); Reload(); };
        editBtn.SetResourceReference(BackgroundProperty, "Surface3");
        delBtn.SetResourceReference(BackgroundProperty, "Surface3");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Children = { editBtn, delBtn } };
        Grid.SetColumn(actions, 7);
        grid.Children.Add(actions);

        if (!p.Enabled) { label.Opacity = 0.55; dot.Opacity = 0.55; asn.Opacity = 0.55; }

        // Whole row starts a drag except its controls, which still need their own clicks.
        grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (IsInsideDragExclusion(e.OriginalSource as DependencyObject)) return;
            BeginDrag(p.Id, e, grid);
        };
        return grid;
    }

    private static string LastUsed(DateTime d)
    {
        int days = (DateTime.Today - d).Days;
        return days <= 0 ? "Today" : days == 1 ? "Yesterday" : days < 7 ? d.ToString("dddd") : d.ToString("d MMM");
    }

    private void EditProject(Project p)
    {
        var updated = AddProjectDialog.Edit(Window.GetWindow(this), p, _projects.Where(x => x.Id != p.Id).ToList());
        if (updated is not null) { A.Tracker.UpdateProjects(_projects); Reload(); }
    }

    private static void ApplySwatchAppearance(Rectangle swatch, Project p) => swatch.Fill = ColorUtil.Brush(p.Color);

    // A click on the label's text can hand back a Run as OriginalSource — Run is a
    // FrameworkContentElement, not a Visual, and VisualTreeHelper.GetParent throws on anything
    // that isn't a Visual/Visual3D. Fall back to the logical tree for those (a Run's logical
    // parent is its owning TextBlock) so this ever reaches Grid.GetParent instead of crashing.
    private static bool IsInsideDragExclusion(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is ButtonBase) return true; // buttons, links and the Active switch
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    // ---- drag lifecycle ----

    private void BeginDrag(string projectId, MouseButtonEventArgs e, FrameworkElement row)
    {
        int from = _projects.FindIndex(x => x.Id == projectId);
        if (from < 0 || _rowElements.Count <= 1) return;

        _dragFromIndex = from;
        _dragToIndex   = from;

        var rowEl  = _rowElements[from];
        rowEl.UpdateLayout();
        _dragRowHeight   = rowEl.ActualHeight + rowEl.Margin.Top + rowEl.Margin.Bottom;
        _dragCursorOffsetY = e.GetPosition(rowEl).Y;

        // snapshot natural tops before any TranslateTransform is applied
        _naturalRowTops = new double[_rowElements.Count];
        for (int i = 0; i < _rowElements.Count; i++)
            _naturalRowTops[i] = _rowElements[i].TransformToAncestor(ProjectsList).Transform(default).Y;

        rowEl.Opacity = 0; // invisible placeholder keeps the layout slot open

        var ghost = BuildGhostContent(from);
        const double shadowPad = 12; // room for drop-shadow bleed on all sides
        // rowEl's own ActualWidth (not ProjectsList's) — the ghost drops the Edit/Delete columns
        // the real row reserves space for, so sizing off ProjectsList left it too narrow for the
        // label to fit its content and it clipped mid-word instead of ellipsizing.
        ghost.Width = rowEl.ActualWidth - shadowPad * 2;
        // No forced Height: the ghost has its own vertical Padding (see BuildGhostContent), and
        // pinning Height to rowEl's (which has none) left too little room inside that padding for
        // the content — combined with ClipToBounds below, that hard-clipped text at the bottom.
        // Auto-sizing to content avoids the mismatch entirely.
        var ghostHost = new Border { Child = ghost, Padding = new Thickness(shadowPad) };
        _dragGhost = new Popup
        {
            AllowsTransparency = true, PopupAnimation = PopupAnimation.None,
            Placement = PlacementMode.Relative, PlacementTarget = ProjectsList, StaysOpen = true,
            Child = ghostHost,
        };
        PlaceGhost(e.GetPosition(this));
        _dragGhost.IsOpen = true;

        Mouse.Capture(row);
        row.MouseMove         += OnDragMouseMove;
        row.MouseLeftButtonUp += OnDragMouseUp;
        row.LostMouseCapture  += OnDragLostCapture;
        e.Handled = true;
    }

    private void OnDragMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFromIndex < 0) return;
        PlaceGhost(e.GetPosition(this));
        int newTo = ComputeDropIndex(e.GetPosition(ProjectsList).Y);
        if (newTo != _dragToIndex) { _dragToIndex = newTo; ApplyRowShifts(); }
    }

    private void OnDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        UnhookHandle(sender as FrameworkElement);
        Mouse.Capture(null);
        CommitDrag();
    }

    private void OnDragLostCapture(object sender, MouseEventArgs e)
    {
        UnhookHandle(sender as FrameworkElement);
        CommitDrag();
    }

    private void UnhookHandle(FrameworkElement? h)
    {
        if (h == null) return;
        h.MouseMove         -= OnDragMouseMove;
        h.MouseLeftButtonUp -= OnDragMouseUp;
        h.LostMouseCapture  -= OnDragLostCapture;
    }

    // Placement is relative to ProjectsList and computed via TranslatePoint rather than
    // PointToScreen — PointToScreen returns physical device pixels, but Popup's Horizontal/
    // VerticalOffset are DIPs, so feeding one into the other drifted the ghost away from the
    // cursor on any monitor not running at 100% DPI scale.
    private void PlaceGhost(Point windowPos)
    {
        if (_dragGhost == null || _dragFromIndex < 0) return;
        const double shadowPad = 12;
        double cursorYInList = TranslatePoint(windowPos, ProjectsList).Y;
        _dragGhost.HorizontalOffset = -shadowPad;
        _dragGhost.VerticalOffset   = cursorYInList - _dragCursorOffsetY - shadowPad;
    }

    private int ComputeDropIndex(double cursorYInList)
    {
        double ghostCenter = Math.Clamp(
            cursorYInList - _dragCursorOffsetY + _dragRowHeight / 2,
            _naturalRowTops[0],
            _naturalRowTops[^1] + _dragRowHeight);

        for (int i = 0; i < _naturalRowTops.Length; i++)
        {
            if (ghostCenter < _naturalRowTops[i] + _dragRowHeight / 2)
                return i <= _dragFromIndex ? i : i - 1;
        }
        return _naturalRowTops.Length - 1;
    }

    private void ApplyRowShifts()
    {
        int from = _dragFromIndex;
        int to   = _dragToIndex;
        for (int i = 0; i < _rowElements.Count; i++)
        {
            if (i == from) continue;  // invisible placeholder stays put

            double target =
                (to < from && i >= to && i < from) ?  _dragRowHeight :  // dragging up   → others shift down
                (to > from && i >  from && i <= to) ? -_dragRowHeight : 0; // dragging down → others shift up

            var el = _rowElements[i];
            if (el.RenderTransform is not TranslateTransform tt)
            {
                tt = new TranslateTransform();
                el.RenderTransform = tt;
            }
            if (Math.Abs(tt.Y - target) > 0.5)
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(target, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private Border BuildGhostContent(int fromIndex)
    {
        var p = _projects[fromIndex];

        var dot = new Rectangle { Width = 12, Height = 12, RadiusX = 3, RadiusY = 3, VerticalAlignment = VerticalAlignment.Center };
        ApplySwatchAppearance(dot, p);
        var lbl = new TextBlock
        {
            FontSize = 13, Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var codeRun = new Run(p.Code);
        codeRun.SetResourceReference(TextElement.ForegroundProperty, "Text");
        lbl.Inlines.Add(codeRun);
        if (!string.IsNullOrEmpty(p.Asn))
        {
            var asnRun = new Run($" - {p.Asn}") { FontSize = 11 };
            asnRun.SetResourceReference(TextElement.ForegroundProperty, "TextFaint");
            lbl.Inlines.Add(asnRun);
        }

        // ClipToBounds goes on `row`, not `border` — a Border doesn't clip its child by default
        // even with rounded corners, so long text was bleeding straight past the shape instead
        // of ellipsizing. Clipping `border` itself instead would also crop the DropShadowEffect
        // below, right back to the sharp edge shadowPad exists to avoid.
        var row = new Grid { ClipToBounds = true };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(dot, 0); Grid.SetColumn(lbl, 1);
        row.Children.Add(dot); row.Children.Add(lbl);

        var border = new Border
        {
            Child = row, Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
        };
        border.SetResourceReference(Border.BackgroundProperty,   "Surface2");
        border.SetResourceReference(Border.BorderBrushProperty,  "Accent");
        border.Effect = new System.Windows.Media.Effects.DropShadowEffect
        { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.28, Color = Colors.Black };
        // AllowsTransparency on the host Popup disables ClearType for its content by default;
        // this hints it back on since the ghost always sits over its own opaque background.
        RenderOptions.SetClearTypeHint(border, ClearTypeHint.Enabled);
        return border;
    }

    private void CommitDrag()
    {
        int from = _dragFromIndex;
        int to   = _dragToIndex;
        CleanUpDrag();

        if (from >= 0 && to >= 0 && to != from)
        {
            var proj = _projects[from];
            _projects.RemoveAt(from);
            _projects.Insert(to, proj);
            for (int i = 0; i < _projects.Count; i++) _projects[i].Order = i;
            A.Tracker.UpdateProjects(_projects);
            Reload();
        }
        else if (from >= 0 && from < _rowElements.Count)
        {
            // no move — restore opacity and animate shifts back to zero
            _rowElements[from].Opacity = 1;
            foreach (var el in _rowElements)
                if (el.RenderTransform is TranslateTransform tt)
                    tt.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(0, TimeSpan.FromMilliseconds(150))
                        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private void CleanUpDrag()
    {
        if (_dragGhost is { IsOpen: true }) _dragGhost.IsOpen = false;
        _dragGhost     = null;
        _dragFromIndex = -1;
        _dragToIndex   = -1;
    }

    private void AddProject_Click(object sender, RoutedEventArgs e)
    {
        var p = AddProjectDialog.Ask(Window.GetWindow(this), _projects);
        if (p is not null) { _projects.Add(p); A.Tracker.UpdateProjects(_projects); Reload(); }
    }
}
