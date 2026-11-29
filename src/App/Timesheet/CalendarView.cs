using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using TimeTracker.App.Shell;
using TimeTracker.App.UI;
using TimeTracker.Core;
using TimeTracker.Core.Timesheet;

namespace TimeTracker.App.Timesheet;

/// <summary>
/// The week calendar (ADR 0004): pinned day headers over a scrolling 24 h grid. Elements are
/// built once per data change (<see cref="Load"/>) and only repositioned on resize, zoom and the
/// 1 s tick, so the element under the cursor keeps its identity (no hover flicker).
/// Drag on empty space draws a span, drag a block to move it, drag its edge to resize; rules
/// come from Core (SnapEngine, BlockEditRules) and every edit goes through TimesheetEditor.
/// </summary>
public sealed class CalendarView : Grid
{
    private static App A => App.Current;

    private const double Gutter = 56, EdgePx = 6, MagnetPx = 8, ClickPx = 3, AiLaneW = 6, ChipH = 18;
    public const double MinPxPerHour = 24, MaxPxPerHour = 160;

    /// <summary>One rendered block (a per-day slice of a stored row, or of the live session).</summary>
    public sealed class Item
    {
        public required TimeBlock Block { get; set; }
        public required Border El { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Time { get; init; }
        public bool Live { get; init; }
        public DateTime Day => Block.StartLocal.Date;
        public TimeBlock Row => Block.Whole ?? Block;
        /// <summary>Stored row id; the live block has none.</summary>
        public string Key => Live ? "live" : Row.Id;
        public bool MultiDay => Block.Whole is { } w && (w.StartLocal != Block.StartLocal || w.EndLocal != Block.EndLocal);
    }

    private readonly Grid _header = new() { Margin = new Thickness(0, 0, 0, 0) };
    private readonly ScrollViewer _scroll;
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly List<Item> _items = new();
    private readonly List<(Border El, DateTime Start, DateTime End)> _ai = new();
    private readonly List<TextBlock> _dayTotals = new();
    private List<DateTime> _days = new();
    private Line? _nowLine;
    private readonly Line _guide;
    private readonly Border _tip;
    private readonly TextBlock _tipText = new() { FontSize = 12 };
    private Border? _draft;
    private double? _scrollOffset;
    private Item? _selected;

    public DateTime WeekStart { get; private set; }
    public double PxPerHour { get; private set; } = 60;
    public IReadOnlyList<Item> Items => _items;
    public IReadOnlyList<DateTime> Days => _days;
    public Item? Selected => _selected;

    /// <summary>The selected block changed (null = cleared).</summary>
    public event Action<Item?>? SelectionChanged;
    /// <summary>A span was drawn on empty space (already snapped and clipped to free time).</summary>
    public event Action<DateTime, DateTime>? SpanDrawn;
    /// <summary>Right-click on a block, with the time under the cursor (for "split here").</summary>
    public event Action<Item, DateTime>? ContextRequested;
    /// <summary>A move or resize was dropped: the stored rows to rewrite, as one undo step.</summary>
    public event Action<string, (TimeBlock Row, DateTime Start, DateTime End)[]>? EditDropped;

    /// <summary>Scroll, zoom or layout moved the blocks (popovers re-anchor).</summary>
    public event Action? ViewChanged;

    public FrameworkElement HeaderStrip => _header;

    public CalendarView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var headerLine = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = _header };
        headerLine.SetResourceReference(Border.BorderBrushProperty, "Border");
        Children.Add(headerLine);

        _scroll = new ScrollViewer { Content = _canvas, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        SetRow(_scroll, 1);
        Children.Add(_scroll);

        _guide = new Line { StrokeThickness = 1, StrokeDashArray = [4, 3], IsHitTestVisible = false, Visibility = Visibility.Collapsed, SnapsToDevicePixels = true };
        _guide.SetResourceReference(Shape.StrokeProperty, "Accent");
        Panel.SetZIndex(_guide, 900);
        _tip = new Border { Child = _tipText, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _tip.SetResourceReference(Border.BackgroundProperty, "Bg");
        _tip.SetResourceReference(Border.BorderBrushProperty, "Accent");
        _tipText.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        Panel.SetZIndex(_tip, 901);

        // Ctrl+wheel zooms around the hour in the middle of the view; plain wheel scrolls.
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            e.Handled = true;
            Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15);
        };
        // The viewport width is only known after layout, so relayout when it changes.
        _scroll.ScrollChanged += (_, e) => { if (e.ViewportWidthChange != 0) Relayout(); };
        _scroll.Loaded += (_, _) =>
        {
            // First view centres on midday, as the old window did; later loads keep the user's spot.
            _scroll.ScrollToVerticalOffset(_scrollOffset ?? Math.Max(0, 12 * PxPerHour - _scroll.ViewportHeight / 2));
            _scroll.ScrollChanged += (_, e) => { _scrollOffset = e.VerticalOffset; ViewChanged?.Invoke(); };
        };

        _canvas.MouseLeftButtonDown += Canvas_Down;
        _canvas.MouseMove += Canvas_Move;
        _canvas.MouseLeftButtonUp += Canvas_Up;
        _canvas.LostMouseCapture += (_, _) => { if (_drag is not null) CancelDrag(); };
        _canvas.MouseRightButtonUp += (_, e) =>
        {
            var pos = e.GetPosition(_canvas);
            if (ItemAt(pos) is not { } it) return;
            Select(it);
            ContextRequested?.Invoke(it, TimeAt(it.Day, pos.Y));
            e.Handled = true;
        };
    }

    // ================= data =================

    /// <summary>Rebuilds for a week. <paramref name="weekends"/> false still shows a weekend day
    /// that has time on it, so logged time is never hidden.</summary>
    public void Load(DateTime weekStart, bool weekends, bool aiLane)
    {
        string? keep = _selected?.Key;
        WeekStart = weekStart;
        var blocks = A.Tracker.BlocksIn(weekStart, weekStart.AddDays(6));
        if (A.Tracker.LiveBlock() is { } live)
        {
            // BlocksIn adds the live block unsliced; split it per day like stored rows.
            blocks.RemoveAll(b => string.IsNullOrEmpty(b.Id) && b.StartLocal == live.StartLocal);
            blocks.AddRange(CsvLog.SliceDays(live, weekStart, weekStart.AddDays(6)).Select(s => { s.Id = ""; return s; }));
        }
        _days = Enumerable.Range(0, 7).Select(i => weekStart.AddDays(i))
            .Where(d => weekends || d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) || blocks.Any(b => b.StartLocal.Date == d))
            .ToList();

        _canvas.Children.Clear();
        _items.Clear();
        _ai.Clear();
        _selected = null;
        _draft = null;
        _nowLine = null;

        BuildGrid();
        var projects = A.Tracker.Projects;
        foreach (var b in blocks.Where(b => !b.Unscheduled && _days.Contains(b.StartLocal.Date)))
            _items.Add(BuildItem(b, projects));
        if (aiLane) BuildAiLane(projects);
        if (_days.Contains(DateTime.Today))
        {
            _nowLine = new Line { StrokeThickness = 2, IsHitTestVisible = false };
            _nowLine.SetResourceReference(Shape.StrokeProperty, "Live");
            Panel.SetZIndex(_nowLine, 800);
            _canvas.Children.Add(_nowLine);
        }
        _canvas.Children.Add(_guide);
        _canvas.Children.Add(_tip);
        BuildHeader(blocks);
        Relayout();
        if (keep is not null && _items.FirstOrDefault(i => i.Key == keep) is { } again) Select(again, raise: false);
        else SelectionChanged?.Invoke(null);
    }

    private void BuildGrid()
    {
        for (int h = 0; h <= 24; h++)
        {
            var line = new Line { StrokeThickness = 1, SnapsToDevicePixels = true, Opacity = h % 6 == 0 ? 1 : 0.55, Tag = h, IsHitTestVisible = false };
            line.SetResourceReference(Shape.StrokeProperty, "Border");
            _canvas.Children.Add(line);
            if (h == 24) continue;
            var label = Viz.Text($"{h:00}:00", 11, "TextFaint", mono: true);
            label.Width = Gutter - 10;
            label.TextAlignment = TextAlignment.Right;
            label.Tag = -1 - h; // hour labels: negative tags
            label.IsHitTestVisible = false;
            _canvas.Children.Add(label);
        }
        for (int i = 0; i < _days.Count; i++)
        {
            var col = new Border { BorderThickness = new Thickness(1, 0, 0, 0), IsHitTestVisible = false, Tag = _days[i] };
            col.SetResourceReference(Border.BorderBrushProperty, "Border");
            if (_days[i] == DateTime.Today) col.SetResourceReference(Border.BackgroundProperty, "Surface2");
            Panel.SetZIndex(col, -1);
            _canvas.Children.Add(col);
        }
    }

    private Item BuildItem(TimeBlock b, IReadOnlyList<Project> projects)
    {
        bool live = string.IsNullOrEmpty(b.Id);
        var p = projects.FirstOrDefault(x => x.Id == b.ProjectId) ?? projects.FirstOrDefault(x => x.Code == b.ProjectCode);
        var fill = p is null ? (Brush)FindResource("TextFaint") : ColorUtil.Brush(p.Color);
        var ink = InkFor(fill);
        var title = new TextBlock { Text = b.ProjectCode + (live ? " · live" : ""), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis };
        var time = new TextBlock { FontSize = 11, Foreground = ink, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis };
        var el = new Border
        {
            Background = fill, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 3, 6, 3), ClipToBounds = true,
            Child = new StackPanel { Children = { title, time } },
            ToolTip = string.IsNullOrWhiteSpace(b.Notes) ? $"{b.ProjectCode} {b.ProjectName}" : $"{b.ProjectCode} {b.ProjectName}\n{b.Notes}",
        };
        System.Windows.Automation.AutomationProperties.SetName(el, $"{b.ProjectCode} {b.StartLocal:ddd HH:mm} to {(live ? "now" : b.EndLocal.ToString("HH:mm"))}");
        if (live)
        {
            el.BorderThickness = new Thickness(2);
            el.SetResourceReference(Border.BorderBrushProperty, "Live");
            if (!WeekNav.ReduceMotion)
                el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.78, TimeSpan.FromSeconds(1.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        }
        Panel.SetZIndex(el, 10);
        _canvas.Children.Add(el);
        var item = new Item { Block = b, El = el, Title = title, Time = time, Live = live };
        UpdateItemText(item);
        return item;
    }

    private static Brush InkFor(Brush fill)
    {
        if (fill is not SolidColorBrush { Color: var c }) return Brushes.White;
        double l = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return l > 0.6 ? new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)) : Brushes.White;
    }

    private static void UpdateItemText(Item it)
    {
        var b = it.Block;
        var len = b.EndLocal - b.StartLocal;
        it.Time.Text = $"{b.StartLocal:HH:mm}–{(it.Live ? "now" : b.EndLocal.ToString("HH:mm"))} · {(int)len.TotalHours}:{len.Minutes:00}";
    }

    private void BuildAiLane(IReadOnlyList<Project> projects)
    {
        var first = _days[0];
        var last = _days[^1].AddDays(1);
        foreach (var s in A.AiSessions.Snapshot())
        {
            var start = s.StartedUtc.ToLocalTime();
            var end = s.LastSeenUtc.ToLocalTime();
            if (end <= start) end = start.AddMinutes(1);
            if (start >= last || end <= first || !_days.Contains(start.Date)) continue;
            if (end > start.Date.AddDays(1)) end = start.Date.AddDays(1);
            var el = new Border { CornerRadius = new CornerRadius(2), Opacity = 0.9,
                ToolTip = $"AI · {s.Model ?? s.Provider} · {AiChartMath.FormatCost(s.CostUsd)}\n{s.ProjectCode ?? "Unassigned"}\n{start:HH:mm}–{end:HH:mm}" };
            el.SetResourceReference(Border.BackgroundProperty, "Accent");
            Panel.SetZIndex(el, 5);
            _canvas.Children.Add(el);
            _ai.Add((el, start, end));
        }
    }

    private void BuildHeader(List<TimeBlock> blocks)
    {
        _header.Children.Clear();
        _header.ColumnDefinitions.Clear();
        _dayTotals.Clear();
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gutter) });
        for (int i = 0; i < _days.Count; i++)
        {
            var day = _days[i];
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bool today = day == DateTime.Today;
            var sp = new StackPanel { Margin = new Thickness(8, 8, 6, 6) };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(Viz.Text(day.ToString("ddd d"), 12.5, today ? "Text" : "TextDim", bold: today));
            var total = Viz.Text("", 12, "TextFaint", mono: true);
            total.Margin = new Thickness(8, 0, 0, 0);
            line.Children.Add(total);
            _dayTotals.Add(total);
            sp.Children.Add(line);

            // Time logged by amount has no clock position: a chip under the day name.
            var chips = blocks.Where(b => b.Unscheduled && b.StartLocal.Date == day).ToList();
            foreach (var c in chips.Take(2))
            {
                var len = TimeSpan.FromSeconds(c.DurationSeconds);
                var chip = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 3, 0, 0), Height = ChipH,
                    HorizontalAlignment = HorizontalAlignment.Left, ToolTip = $"{c.ProjectCode} · {(int)len.TotalHours}:{len.Minutes:00} with no set time" + (string.IsNullOrWhiteSpace(c.Notes) ? "" : $"\n{c.Notes}"),
                    Child = Viz.Text($"{c.ProjectCode} {(int)len.TotalHours}:{len.Minutes:00}", 11, "TextDim") };
                chip.SetResourceReference(Border.BackgroundProperty, "Surface3");
                sp.Children.Add(chip);
            }
            if (chips.Count > 2) sp.Children.Add(Viz.Text($"+{chips.Count - 2} more", 11, "TextFaint"));

            var cell = new Border { Child = sp, BorderThickness = new Thickness(0, 0, 0, today ? 2 : 0), Background = Brushes.Transparent };
            if (today) cell.SetResourceReference(Border.BorderBrushProperty, "Accent");
            SetColumn(cell, i + 1);
            _header.Children.Add(cell);
        }
        UpdateTotals();
    }

    /// <summary>Hours per shown day (timed + unscheduled), including the live block.</summary>
    public double DayHours(DateTime day)
    {
        double secs = _items.Where(i => i.Day == day).Sum(i => (i.Block.EndLocal - i.Block.StartLocal).TotalSeconds);
        return secs / 3600 + _unscheduledHours.GetValueOrDefault(day);
    }

    private Dictionary<DateTime, double> _unscheduledHours = new();

    private void UpdateTotals()
    {
        var unscheduled = A.Tracker.BlocksIn(WeekStart, WeekStart.AddDays(6)).Where(b => b.Unscheduled)
            .GroupBy(b => b.StartLocal.Date).ToDictionary(g => g.Key, g => g.Sum(b => b.DurationSeconds) / 3600.0);
        _unscheduledHours = unscheduled;
        RefreshTotalTexts();
    }

    private void RefreshTotalTexts()
    {
        for (int i = 0; i < _days.Count && i < _dayTotals.Count; i++)
        {
            double h = DayHours(_days[i]);
            _dayTotals[i].Text = h > 0 ? $"{h:0.0} h" : "";
        }
    }

    /// <summary>Hours across the whole week (hidden empty weekend days have none).</summary>
    public double WeekHours => _days.Sum(DayHours);

    // ================= layout =================

    private double DayW => Math.Max(40, (_scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth) - Gutter) / Math.Max(1, _days.Count);
    private double Y(DateTime t, DateTime day) => (t - day).TotalHours * PxPerHour;
    private double ColX(int i) => Gutter + i * DayW;

    private void Relayout()
    {
        double w = Math.Max(0, _scroll.ViewportWidth);
        double h = 24 * PxPerHour;
        _canvas.Width = w;
        _canvas.Height = h;
        foreach (var child in _canvas.Children.OfType<FrameworkElement>())
        {
            switch (child)
            {
                case TextBlock { Tag: int t } label when t < 0:
                    Canvas.SetLeft(label, 0);
                    Canvas.SetTop(label, (-1 - t) * PxPerHour + 2);
                    break;
                case Border { Tag: DateTime d } col:
                    Canvas.SetLeft(col, ColX(_days.IndexOf(d)));
                    col.Width = DayW;
                    col.Height = h;
                    break;
            }
        }
        foreach (var line in _canvas.Children.OfType<Line>().Where(l => l.Tag is int))
        {
            double y = (int)line.Tag * PxPerHour;
            line.X1 = Gutter; line.X2 = w; line.Y1 = y; line.Y2 = y;
        }
        foreach (var it in _items) Place(it, it.Block.StartLocal, it.Block.EndLocal, it.Day);
        foreach (var (el, s, e) in _ai)
        {
            int i = _days.IndexOf(s.Date);
            Canvas.SetLeft(el, ColX(i) + DayW - AiLaneW - 2);
            Canvas.SetTop(el, Y(s, s.Date));
            el.Width = AiLaneW;
            el.Height = Math.Max(2, Y(e, s.Date) - Y(s, s.Date));
        }
        PlaceNow();
        ViewChanged?.Invoke();
    }

    private double BlockW => Math.Max(12, DayW - 8 - (_ai.Count > 0 ? AiLaneW + 2 : 0));

    private void Place(Item it, DateTime start, DateTime end, DateTime day)
    {
        int i = _days.IndexOf(day);
        if (i < 0) { it.El.Visibility = Visibility.Hidden; return; }
        it.El.Visibility = Visibility.Visible;
        double top = Y(start, day), height = Math.Max(3, Y(end, day) - top);
        Canvas.SetLeft(it.El, ColX(i) + 4);
        Canvas.SetTop(it.El, top);
        it.El.Width = BlockW;
        it.El.Height = height;
        it.Title.Visibility = height >= 16 ? Visibility.Visible : Visibility.Collapsed;
        it.Time.Visibility = height >= 34 ? Visibility.Visible : Visibility.Collapsed;
        it.El.Padding = height >= 16 ? new Thickness(6, 2, 6, 2) : new Thickness(0);
    }

    private void PlaceNow()
    {
        if (_nowLine is null) return;
        int i = _days.IndexOf(DateTime.Today);
        double y = Y(DateTime.Now, DateTime.Today);
        _nowLine.X1 = ColX(i); _nowLine.X2 = ColX(i) + DayW; _nowLine.Y1 = y; _nowLine.Y2 = y;
    }

    public void Zoom(double factor)
    {
        double view = _scroll.ViewportHeight;
        double centreHour = (_scroll.VerticalOffset + view / 2) / PxPerHour;
        PxPerHour = Math.Clamp(PxPerHour * factor, MinPxPerHour, MaxPxPerHour);
        Relayout();
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(Math.Max(0, centreHour * PxPerHour - view / 2));
    }

    public void ResetZoom() => Zoom(60 / PxPerHour);

    /// <summary>1 s tick: grow the live block and move the now line in place.</summary>
    public void Tick()
    {
        if (_drag is null && A.Tracker.LiveBlock() is { } live)
            foreach (var it in _items.Where(i => i.Live && i.Day == DateTime.Today))
            {
                it.Block.EndLocal = live.EndLocal > it.Day.AddDays(1) ? it.Day.AddDays(1) : live.EndLocal;
                Place(it, it.Block.StartLocal, it.Block.EndLocal, it.Day);
                UpdateItemText(it);
            }
        PlaceNow();
        RefreshTotalTexts();
    }

    // ================= selection =================

    public void Select(Item? it, bool raise = true)
    {
        if (_selected is { } old && !old.Live) old.El.BorderThickness = new Thickness(0);
        _selected = it;
        if (it is not null && !it.Live)
        {
            it.El.BorderThickness = new Thickness(2);
            it.El.SetResourceReference(Border.BorderBrushProperty, "Text");
        }
        if (it is not null) it.El.BringIntoView();
        if (raise) SelectionChanged?.Invoke(it);
    }

    /// <summary>Bounds of an element relative to <paramref name="relativeTo"/>, for anchoring popovers.</summary>
    public Rect BoundsOf(FrameworkElement el, Visual relativeTo)
        => el.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

    public Rect? DraftBounds(Visual relativeTo) => _draft is null ? null : BoundsOf(_draft, relativeTo);

    public void ClearDraft()
    {
        if (_draft is not null) _canvas.Children.Remove(_draft);
        _draft = null;
    }

    // ================= hit testing =================

    private Item? ItemAt(Point p) => _items.LastOrDefault(i =>
    {
        if (i.El.Visibility != Visibility.Visible) return false;
        double l = Canvas.GetLeft(i.El), t = Canvas.GetTop(i.El);
        return p.X >= l && p.X <= l + i.El.Width && p.Y >= t && p.Y <= t + i.El.Height;
    });

    private enum Zone { Move, Top, Bottom }

    private Zone ZoneOf(Item it, Point p)
    {
        if (it.Live) return Zone.Move;
        double t = Canvas.GetTop(it.El), h = it.El.Height;
        if (h < 14) return Zone.Move;
        // Only a slice's real ends can be dragged; a cut at midnight is not an edge.
        if (p.Y - t <= EdgePx && it.Block.StartLocal == it.Row.StartLocal) return Zone.Top;
        if (t + h - p.Y <= EdgePx && it.Block.EndLocal == it.Row.EndLocal) return Zone.Bottom;
        return Zone.Move;
    }

    private int DayIndexAt(double x) => Math.Clamp((int)((x - Gutter) / DayW), 0, _days.Count - 1);

    private DateTime TimeAt(DateTime day, double y)
        => day.AddMinutes(Math.Clamp(y / PxPerHour * 60, 0, 24 * 60));

    // ================= dragging =================

    private sealed class Drag
    {
        public Zone Zone;
        public Item? Item;          // null = drawing a new span
        public Point Start;
        public bool Moved;
        public DateTime Grab;        // time under the cursor at press
        public DateTime AnchorDay;
        public required SnapEngine Snap;
        public DateTime NewStart, NewEnd;
        public Item? Neighbour;
        public DateTime NbStart, NbEnd;
        public string? Problem;
    }

    private Drag? _drag;
    public bool IsInteracting => _drag is not null;

    private SnapEngine NewSnapper(string? except)
    {
        var s = new SnapEngine(A.Settings.DragSnapMinutes, MagnetPx / PxPerHour * 60);
        foreach (var it in _items.Where(i => i.Key != except)) s.AddBlock(it.Key, it.Row.StartLocal, it.Live ? DateTime.Now : it.Row.EndLocal);
        s.AddNow(DateTime.Now);
        return s;
    }

    private void Canvas_Down(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(_canvas);
        if (pos.X < Gutter || _days.Count == 0) return;
        ClearDraft();
        var it = ItemAt(pos);
        var day = it?.Day ?? _days[DayIndexAt(pos.X)];
        _drag = new Drag
        {
            Item = it, Zone = it is null ? Zone.Move : ZoneOf(it, pos), Start = pos,
            Grab = TimeAt(day, pos.Y), AnchorDay = day, Snap = NewSnapper(it?.Key),
        };
        _canvas.CaptureMouse();
        e.Handled = true;
    }

    private void Canvas_Move(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(_canvas);
        if (_drag is not { } d)
        {
            var hover = pos.X < Gutter ? null : ItemAt(pos);
            _canvas.Cursor = pos.X < Gutter ? Cursors.Arrow
                : hover is null ? CustomCursors.SmallPlus
                : hover.Live ? Cursors.Hand
                : ZoneOf(hover, pos) == Zone.Move ? Cursors.SizeAll : Cursors.SizeNS;
            return;
        }
        if (!d.Moved && Math.Abs(pos.X - d.Start.X) < ClickPx && Math.Abs(pos.Y - d.Start.Y) < ClickPx) return;
        if (d.Item is { Live: true }) return; // the running block only selects
        d.Moved = true;
        bool free = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var day = _days[DayIndexAt(pos.X)];
        var raw = TimeAt(d.Item is null || d.Zone != Zone.Move ? (d.Item?.Day ?? d.AnchorDay) : day, pos.Y);
        SnapResult snap;
        if (d.Item is null) snap = Draw(d, raw, day, free);
        else if (d.Zone == Zone.Move) snap = MoveTo(d, raw, free);
        else snap = ResizeTo(d, raw, free);
        ShowGuide(d, snap, pos, free);
    }

    private SnapResult SnapOne(SnapEngine s, DateTime raw, string? except, bool free)
        => free ? new SnapResult(new DateTime(raw.Ticks - raw.Ticks % TimeSpan.TicksPerMinute), SnapTarget.None) : s.Snap(raw, except);

    private SnapResult Draw(Drag d, DateTime raw, DateTime day, bool free)
    {
        // A drawn span stays on the day it started on.
        raw = TimeAt(d.AnchorDay, (raw - raw.Date).TotalHours * PxPerHour);
        var a = SnapOne(d.Snap, d.Grab, null, free).Time;
        var b = SnapOne(d.Snap, raw, null, free);
        d.NewStart = a < b.Time ? a : b.Time;
        d.NewEnd = a < b.Time ? b.Time : a;
        if (_draft is null)
        {
            _draft = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), IsHitTestVisible = false, Opacity = 0.9 };
            _draft.SetResourceReference(Border.BackgroundProperty, "Surface3");
            _draft.SetResourceReference(Border.BorderBrushProperty, "Accent");
            Panel.SetZIndex(_draft, 700);
            _canvas.Children.Add(_draft);
        }
        int i = _days.IndexOf(d.AnchorDay);
        Canvas.SetLeft(_draft, ColX(i) + 4);
        Canvas.SetTop(_draft, Y(d.NewStart, d.AnchorDay));
        _draft.Width = BlockW;
        _draft.Height = Math.Max(2, Y(d.NewEnd, d.AnchorDay) - Y(d.NewStart, d.AnchorDay));
        d.Problem = null;
        return b;
    }

    private SnapResult MoveTo(Drag d, DateTime raw, bool free)
    {
        var it = d.Item!;
        var row = it.Row;
        var len = row.EndLocal - row.StartLocal;
        var rawStart = row.StartLocal + (raw - d.Grab);
        var snap = free ? new SnapResult(new DateTime(rawStart.Ticks - rawStart.Ticks % TimeSpan.TicksPerMinute), SnapTarget.None)
                        : d.Snap.SnapSpanStart(rawStart, len, it.Key);
        d.NewStart = snap.Time;
        d.NewEnd = snap.Time + len;
        // Preview this slice shifted by the same amount (other slices of a multi-day row stay put until drop).
        var shift = d.NewStart - row.StartLocal;
        var ps = it.Block.StartLocal + shift;
        Place(it, ps, it.Block.EndLocal + shift, ps.Date);
        d.Problem = !BlockEditRules.StaysInMonthFile(row.StartLocal, d.NewStart) ? "Can't move into another month"
            : !IsFree(d.NewStart, d.NewEnd, it.Key) ? "Overlaps another block" : null;
        it.El.Opacity = d.Problem is null ? 1 : 0.5;
        return snap with { Time = d.NewStart };
    }

    private SnapResult ResizeTo(Drag d, DateTime raw, bool free)
    {
        var it = d.Item!;
        var row = it.Row;
        int grid = Math.Max(1, A.Settings.DragSnapMinutes);
        var snap = SnapOne(d.Snap, raw, it.Key, free);
        var t = snap.Time;
        bool top = d.Zone == Zone.Top;
        // The neighbour this edge runs into gets pushed (shrunk), never below one grid step;
        // the live block and multi-day rows are hard stops instead.
        var nb = top
            ? _items.Where(i => i.Day == it.Day && i != it && i.Block.EndLocal <= it.Block.StartLocal).MaxBy(i => i.Block.EndLocal)
            : _items.Where(i => i.Day == it.Day && i != it && i.Block.StartLocal >= it.Block.EndLocal).MinBy(i => i.Block.StartLocal);
        bool pushable = nb is { Live: false, MultiDay: false };
        d.Neighbour = null;
        if (top)
        {
            t = Min(t, row.EndLocal.AddMinutes(-grid));
            if (t < it.Day) t = it.Day;
            if (nb is not null && t < nb.Block.EndLocal)
            {
                if (pushable) { t = Max(t, nb.Block.StartLocal.AddMinutes(grid)); d.Neighbour = nb; d.NbStart = nb.Block.StartLocal; d.NbEnd = t; }
                else t = Max(t, nb.Block.EndLocal);
            }
            d.NewStart = t; d.NewEnd = row.EndLocal;
            Place(it, t, it.Block.EndLocal, it.Day);
        }
        else
        {
            t = Max(t, row.StartLocal.AddMinutes(grid));
            if (t > it.Day.AddDays(1)) t = it.Day.AddDays(1);
            if (nb is not null && t > nb.Block.StartLocal)
            {
                if (pushable) { t = Min(t, nb.Block.EndLocal.AddMinutes(-grid)); d.Neighbour = nb; d.NbStart = t; d.NbEnd = nb.Block.EndLocal; }
                else t = Min(t, nb.Block.StartLocal);
            }
            d.NewStart = row.StartLocal; d.NewEnd = t;
            Place(it, it.Block.StartLocal, t, it.Day);
        }
        foreach (var other in _items.Where(i => i.Day == it.Day && i != it && i != d.Neighbour)) Place(other, other.Block.StartLocal, other.Block.EndLocal, other.Day);
        if (d.Neighbour is { } n) Place(n, d.NbStart, d.NbEnd, n.Day);
        d.Problem = null;
        return snap with { Time = t };
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private void ShowGuide(Drag d, SnapResult snap, Point pos, bool free)
    {
        int i = _days.IndexOf(snap.Time.Date);
        var guideDay = i >= 0 ? snap.Time.Date : snap.Time.AddTicks(-1).Date;
        double y = Y(snap.Time, guideDay);
        _guide.X1 = Gutter; _guide.X2 = _canvas.Width; _guide.Y1 = y; _guide.Y2 = y;
        _guide.Visibility = Visibility.Visible;
        var len = d.NewEnd - d.NewStart;
        string why = free ? "no snap" : snap.Target switch
        {
            SnapTarget.BlockEdge => "snapped to block edge",
            SnapTarget.Now => "snapped to now",
            _ => $"{A.Settings.DragSnapMinutes} min grid",
        };
        _tipText.Text = d.Problem ?? $"{d.NewStart:HH:mm} → {d.NewEnd:HH:mm} · {(int)len.TotalHours}:{len.Minutes:00} · {why}";
        _tip.Visibility = Visibility.Visible;
        _tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_tip, Math.Clamp(pos.X + 14, Gutter, Math.Max(Gutter, _canvas.Width - _tip.DesiredSize.Width - 4)));
        Canvas.SetTop(_tip, Math.Max(0, y - _tip.DesiredSize.Height - 6));
    }

    private void HideGuide()
    {
        _guide.Visibility = Visibility.Collapsed;
        _tip.Visibility = Visibility.Collapsed;
    }

    private void Canvas_Up(object sender, MouseButtonEventArgs e)
    {
        if (_drag is not { } d) return;
        _drag = null;
        _canvas.ReleaseMouseCapture();
        HideGuide();
        if (!d.Moved)
        {
            ClearDraft();
            if (d.Item is not null && e.ClickCount == 1) Select(d.Item);
            else if (d.Item is null) Select(null);
            return;
        }
        if (d.Item is null)
        {
            var occupied = Occupied(null, d.AnchorDay);
            var (s, en) = BlockEditRules.ClipToEdges(d.NewStart, d.NewEnd, occupied);
            if (en - s < TimeSpan.FromMinutes(1)) { ClearDraft(); return; }
            Canvas.SetTop(_draft!, Y(s, d.AnchorDay));
            _draft!.Height = Math.Max(2, Y(en, d.AnchorDay) - Y(s, d.AnchorDay));
            SpanDrawn?.Invoke(s, en);
            return;
        }
        d.Item.El.Opacity = 1;
        if (d.Problem is not null || (d.NewStart == d.Item.Row.StartLocal && d.NewEnd == d.Item.Row.EndLocal)) { Relayout(); return; }
        var edits = new List<(TimeBlock, DateTime, DateTime)> { (d.Item.Row, d.NewStart, d.NewEnd) };
        if (d.Neighbour is { } n) edits.Add((n.Row, d.NbStart, d.NbEnd));
        EditDropped?.Invoke(d.Zone == Zone.Move ? "Move block" : "Resize block", edits.ToArray());
    }

    private void CancelDrag()
    {
        if (_drag?.Item is { } it) it.El.Opacity = 1;
        _drag = null;
        HideGuide();
        ClearDraft();
        Relayout();
    }

    // ================= rules =================

    /// <summary>Occupied ranges touching a day (sorted), other than <paramref name="exceptKey"/>'s row.</summary>
    private List<(DateTime Start, DateTime End)> Occupied(string? exceptKey, DateTime day)
        => _items.Where(i => i.Key != exceptKey)
            .Select(i => (i.Row.StartLocal, i.Live ? DateTime.Now : i.Row.EndLocal))
            .Distinct()
            .Where(r => r.Item1 < day.AddDays(1) && r.Item2 > day)
            .OrderBy(r => r.Item1).ToList();

    /// <summary>True when [start, end) is clear of every block except <paramref name="exceptKey"/>'s row.
    /// Checks the log, so time outside the shown days counts too.</summary>
    public bool IsFree(DateTime start, DateTime end, string? exceptKey, string? alsoExcept = null)
    {
        var rows = A.Log.ReadRange(start.Date, BlockEditRules.LastDay(start, end))
            .Where(b => !b.Unscheduled)
            .Select(b => b.Whole ?? b)
            .Where(r => r.Id != exceptKey && r.Id != alsoExcept)
            .Select(r => (r.StartLocal, r.EndLocal)).ToList();
        if (A.Tracker.LiveBlock() is { } live && exceptKey != "live") rows.Add((live.StartLocal, live.EndLocal));
        return !BlockEditRules.OverlapsAny(start, end, rows);
    }
}
