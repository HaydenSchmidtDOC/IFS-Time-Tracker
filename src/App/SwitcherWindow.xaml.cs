using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TimeTracker.App.Interop;
using TimeTracker.App.UI;
using TimeTracker.Core;
using Drawing = System.Drawing;

namespace TimeTracker.App;

/// <summary>Quick switcher. Two presentations over the same list (Settings.QuickSwitcherStyle):
/// "List" — rows at natural height, the highlight slides and stops at the ends; "Rolling" — a
/// fixed centre highlight with the rows rolling past it, wrapping around, edges faded.
/// Opened with Ctrl held (hotkey or Ctrl+Alt+wheel), releasing Ctrl commits, like Alt+Tab;
/// typing filters and makes it stay open until Enter. Also used as the AI-session picker.</summary>
public partial class SwitcherWindow : Window
{
    private const double RowH = 32, AnimMs = 160;
    private static App A => App.Current;

    private readonly AiSession? _pickFor;
    private readonly IntPtr _returnFocusTo;
    private readonly bool _rolling;
    private readonly List<Project> _all;
    private List<Project> _rows = new();
    private readonly List<(Grid Row, Border Badge, TextBlock BadgeText)> _visuals = new();
    private readonly Border _highlight = new() { CornerRadius = new CornerRadius(7), Height = RowH, IsHitTestVisible = false };

    private int _sel;
    // Animated selection position in rows (unwrapped in rolling mode) and list scroll offset in DIPs.
    private double _pos, _fromPos, _toPos, _scroll, _fromScroll, _toScroll, _animStart = -1;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _viewH, _lastNotchMs = -1000;
    private int _wheelAcc;
    private string _filter = "";
    private bool _closing, _moved, _deactivated;
    private readonly DispatcherTimer? _ctrlPoll;

    /// <param name="centerOn">Physical pixels (the terminal) to centre over, for the AI picker.</param>
    /// <param name="at">Physical pixels to centre on (the mouse, when opened from the wheel).</param>
    public SwitcherWindow(AiSession? pickFor = null, Drawing.Rectangle? centerOn = null, Drawing.Point? at = null)
    {
        InitializeComponent();
        _pickFor = pickFor;
        _rolling = pickFor is null && A.Settings.QuickSwitcherStyle == "Rolling";
        _returnFocusTo = ForceForeground.Current();

        var cursor = System.Windows.Forms.Cursor.Position;
        var centre = centerOn is { } area
            ? new Drawing.Point(area.Left + area.Width / 2, Centre(System.Windows.Forms.Screen.FromRectangle(area).WorkingArea).Y)
            : at ?? Centre(System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea);
        // On SizeChanged the HWND still has the old size, so place from the new one.
        SizeChanged += (_, e) => WindowPlacement.CentreOn(this, centre, e.NewSize);

        var today = DateTime.Today;
        _all = SwitcherList.Order(A.Tracker.Projects.Where(p => p.Enabled), A.Tracker.Active?.Id,
                                  A.Log.ReadRange(today.AddDays(-30), today));
        _sel = pickFor is null ? SwitcherList.InitialIndex(_all.Count, A.Tracker.IsRunning) : 0;
        Rows.SizeChanged += (_, _) => Layout();
        Rebuild();

        if (_pickFor is not null)
        {
            PickTitle.Visibility = Visibility.Visible;
            TitleText.Text = _pickFor.Provider.ToUpperInvariant();
        }
        else if (CtrlDown())
        {
            _ctrlPoll = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) =>
            {
                if (!CtrlDown()) Commit(viaCtrlRelease: true);
            }, Dispatcher);
            _ctrlPoll.Start();
        }
        UpdateHint();

        // Takes focus so keys work at once (ForceForeground: a plain Activate() from a background
        // app is refused), and hands it back to whatever had it on close.
        Loaded += (_, _) =>
        {
            ForceForeground.Apply(new WindowInteropHelper(this).Handle);
            Activate();
            Focus();
        };
        Closed += (_, _) =>
        {
            _ctrlPoll?.Stop();
            CompositionTarget.Rendering -= OnFrame;
            // Not after a click elsewhere: that click chose where focus goes.
            if (!_deactivated && _returnFocusTo != IntPtr.Zero) ForceForeground.Apply(_returnFocusTo);
        };
    }

    private static Drawing.Point Centre(Drawing.Rectangle r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    // ---------------- list ----------------

    private void Rebuild()
    {
        var selectedId = _rows.Count > 0 ? _rows[_sel].Id : null;
        _rows = SwitcherList.Filter(_all, _filter);
        int i = _filter.Length > 0 ? 0 : selectedId is null ? _sel : _rows.FindIndex(p => p.Id == selectedId);
        _sel = Math.Clamp(i, 0, Math.Max(0, _rows.Count - 1));

        Rows.Children.Clear();
        _visuals.Clear();
        Rows.Children.Add(_highlight);
        foreach (var p in _rows)
        {
            var v = BuildRow(p);
            _visuals.Add(v);
            Rows.Children.Add(v.Row);
        }
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        double maxRows = Math.Max(3, Math.Floor(SystemParameters.WorkArea.Height * 0.7 / RowH));
        int visible;
        if (_rolling)
        {
            // About 90% of the rows, odd so there's a true centre; the gap shows where it wraps.
            visible = _rows.Count <= 3 ? 3 : (int)Math.Ceiling(_rows.Count * 0.9);
            visible = (int)Math.Min(visible, maxRows);
            if (visible % 2 == 0) visible--;
        }
        else visible = (int)Math.Min(Math.Max(_rows.Count, 1), maxRows);
        _viewH = visible * RowH;
        Rows.Height = _viewH;

        _pos = _fromPos = _toPos = _sel;
        _scroll = _fromScroll = _toScroll = ScrollFor(_sel);
        _animStart = -1;
        Layout();
        UpdateBadges();
    }

    private (Grid Row, Border Badge, TextBlock BadgeText) BuildRow(Project p)
    {
        var g = new Grid { Height = RowH, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse { Width = 10, Height = 10, Fill = ColorUtil.Brush(p.Color), Margin = new Thickness(12, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var code = new Run(p.Code) { FontWeight = FontWeights.SemiBold };
        code.SetResourceReference(TextElement.ForegroundProperty, "Text");
        text.Inlines.Add(code);
        var secondary = string.IsNullOrWhiteSpace(p.Name) ? p.Asn : p.Name;
        if (!string.IsNullOrWhiteSpace(secondary))
        {
            var sub = new Run("  " + secondary) { FontSize = 11.5 };
            sub.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
            text.Inlines.Add(sub);
        }
        Grid.SetColumn(text, 1);

        var badgeText = new TextBlock { Text = "LIVE", FontSize = 8.5, FontWeight = FontWeights.Bold };
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Live");
        var badge = new Border { Child = badgeText, Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(8, 0, 10, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        badge.SetResourceReference(Border.BorderBrushProperty, "Live");
        Grid.SetColumn(badge, 2);

        g.Children.Add(dot);
        g.Children.Add(text);
        g.Children.Add(badge);
        g.MouseLeftButtonUp += (_, _) =>
        {
            int i = _rows.IndexOf(p);
            if (i < 0) return;
            _sel = i;
            _moved = true;
            Commit(viaCtrlRelease: false);
        };
        AutomationProperties.SetName(g, p.Code);
        return (g, badge, badgeText);
    }

    private double ScrollFor(int sel)
    {
        double content = _rows.Count * RowH;
        if (_rolling || content <= _viewH) return 0;
        return Math.Clamp(sel * RowH - _viewH / 2 + RowH / 2, 0, content - _viewH);
    }

    /// <summary>Wrap a row offset into [-n/2, n/2) so the rolling list loops.</summary>
    private static double Wrap(double d, int n) => d - n * Math.Floor((d + n / 2.0) / n);

    private void Layout()
    {
        double width = Rows.ActualWidth;
        int n = _rows.Count;
        double hiY;
        if (_rolling)
        {
            double centreY = _viewH / 2 - RowH / 2, half = _viewH / RowH / 2;
            hiY = centreY;
            for (int i = 0; i < n; i++)
            {
                double d = Wrap(i - _pos, n), t = Math.Abs(d) / half;
                var row = _visuals[i].Row;
                Canvas.SetTop(row, centreY + d * RowH);
                row.Opacity = t >= 1 ? 0 : 1 - 0.7 * t * t;
                row.Width = width;
            }
        }
        else
        {
            hiY = _pos * RowH - _scroll;
            for (int i = 0; i < n; i++)
            {
                var row = _visuals[i].Row;
                Canvas.SetTop(row, i * RowH - _scroll);
                row.Opacity = 1;
                row.Width = width;
            }
        }
        _highlight.Width = width;
        _highlight.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
        Canvas.SetTop(_highlight, hiY);
        if (n > 0)
        {
            var c = ColorUtil.Parse(_rows[_sel].Color);
            _highlight.Background = new SolidColorBrush(Color.FromArgb(52, c.R, c.G, c.B));
        }
    }

    // ---------------- movement ----------------

    private void Move(int delta)
    {
        int n = _rows.Count;
        if (n == 0 || delta == 0) return;
        int next = SwitcherList.Step(_sel, delta, n, _rolling);
        if (!_rolling && next == _sel) return;
        _toPos = _rolling ? _toPos + delta : next;
        _sel = next;
        _moved = true;
        _toScroll = ScrollFor(_sel);
        _fromPos = _pos;
        _fromScroll = _scroll;
        if ((!SystemParameters.ClientAreaAnimation || App.Current.Settings.ReduceMotion))
        {
            _pos = _toPos;
            _scroll = _toScroll;
            Layout();
        }
        else
        {
            if (_animStart < 0) CompositionTarget.Rendering += OnFrame;
            _animStart = _clock.Elapsed.TotalMilliseconds;
        }
        UpdateBadges();
        UpdateHint();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double t = Math.Min(1, (_clock.Elapsed.TotalMilliseconds - _animStart) / AnimMs);
        double k = 1 - Math.Pow(1 - t, 3); // ease-out
        _pos = _fromPos + (_toPos - _fromPos) * k;
        _scroll = _fromScroll + (_toScroll - _fromScroll) * k;
        Layout();
        if (t >= 1)
        {
            CompositionTarget.Rendering -= OnFrame;
            _animStart = -1;
        }
    }

    /// <summary>One wheel event (delta in 120ths of a notch), from WPF or the global wheel hook.</summary>
    public void Wheel(int delta)
    {
        _wheelAcc += delta;
        int notches = _wheelAcc / 120;
        if (notches == 0) return;
        _wheelAcc -= notches * 120;
        double now = _clock.Elapsed.TotalMilliseconds;
        int steps = SwitcherList.WheelSteps(now - _lastNotchMs);
        _lastNotchMs = now;
        Move(-notches * steps);
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e) => Wheel(e.Delta);

    private bool SelectedIsLive => _rows.Count > 0 && A.Tracker.IsRunning && _rows[_sel].Id == A.Tracker.Active?.Id;

    private void UpdateBadges()
    {
        for (int i = 0; i < _visuals.Count; i++)
        {
            bool live = A.Tracker.IsRunning && _rows[i].Id == A.Tracker.Active?.Id;
            _visuals[i].Badge.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            // Confirming the live row stops tracking; say so while it's highlighted.
            _visuals[i].BadgeText.Text = live && i == _sel && _pickFor is null ? "■ STOP" : "LIVE";
        }
    }

    private void UpdateHint()
    {
        FilterText.Text = _filter;
        if (_pickFor is not null) { HintText.Text = "Click · Enter · Esc = unassigned"; return; }
        bool onRelease = _ctrlPoll is { IsEnabled: true };
        HintText.Text = SelectedIsLive
            ? (onRelease ? "Release Ctrl to stop · Esc cancel" : "Enter to stop · Esc cancel")
            : onRelease ? "Release Ctrl to switch · type to filter · Esc cancel" : "Enter to switch · Esc cancel";
        HintText.SetResourceReference(TextBlock.ForegroundProperty, SelectedIsLive ? "Live" : "TextFaint");
    }

    // ---------------- keys ----------------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        char? ch = key switch
        {
            >= Key.A and <= Key.Z => (char)('a' + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (key - Key.D0)),
            >= Key.NumPad0 and <= Key.NumPad9 => (char)('0' + (key - Key.NumPad0)),
            Key.OemMinus or Key.Subtract => '-',
            Key.Space => ' ',
            _ => null,
        };
        switch (key)
        {
            case Key.Up: Move(-1); break;
            case Key.Down: Move(1); break;
            case Key.PageUp: Move(-5); break;
            case Key.PageDown: Move(5); break;
            case Key.Enter: Commit(viaCtrlRelease: false); break;
            case Key.Escape: Dismiss(); break;
            case Key.Back when _filter.Length > 0: SetFilter(_filter[..^1]); break;
            default:
                if (ch is null) { base.OnPreviewKeyDown(e); return; }
                SetFilter(_filter + ch);
                break;
        }
        e.Handled = true;
    }

    private void SetFilter(string text)
    {
        _filter = text;
        _ctrlPoll?.Stop(); // typing means "let me pick": stay open until Enter
        Rebuild();
        UpdateHint();
    }

    // ---------------- commit ----------------

    private void Commit(bool viaCtrlRelease)
    {
        if (_closing) return;
        if (_pickFor is not null)
        {
            var picked = _rows.Count == 0 ? null : _rows[_sel];
            _closing = true;
            Close();
            A.AiSessions.Assign(_pickFor.Provider, _pickFor.SessionId, picked);
            if (picked is not null) A.RememberAiDirectory(_pickFor, picked);
            return;
        }
        if (_rows.Count == 0) { Dismiss(); return; }
        var chosen = _rows[_sel];
        bool isLive = SelectedIsLive;
        // Closed before switching: stopping or switching can queue the note prompt.
        _closing = true;
        Close();
        if (isLive)
        {
            // A tap that never moved off the live row (only one project) does nothing.
            if (!viaCtrlRelease || _moved) A.StopWithPrompt();
        }
        else A.StartOrSwitch(chosen);
    }

    /// <summary>Close without choosing; in pick mode that leaves the session unassigned.</summary>
    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        Close();
        if (_pickFor is not null) A.AiSessions.Assign(_pickFor.Provider, _pickFor.SessionId, null);
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_pickFor is not null || _closing) return;
        _deactivated = true;
        Dismiss(); // like a spotlight: losing focus cancels
    }

    private static bool CtrlDown() => (GetAsyncKeyState(0x11) & 0x8000) != 0;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
