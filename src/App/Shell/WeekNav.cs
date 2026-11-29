using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TimeTracker.App.Shell;

/// <summary>Week stepping carried over from the old timesheet window: Left/Right keys and
/// Shift+wheel step one week, and plain wheel does too over a strip that has nothing to scroll
/// (the calendar's day headers). A trackpad swipe fires many wheel events, so only the first per
/// gesture counts.</summary>
internal static class WeekNav
{
    private const int WheelCooldownMs = 380;

    /// <summary><paramref name="active"/> says whether the page is on a one-week view right now.</summary>
    public static void Attach(FrameworkElement page, Func<bool> active, Action<int> step, params FrameworkElement[] plainWheelAreas)
    {
        var last = DateTime.MinValue;
        void Wheel(MouseWheelEventArgs e)
        {
            e.Handled = true;
            var now = DateTime.UtcNow;
            if ((now - last).TotalMilliseconds < WheelCooldownMs) return;
            last = now;
            step(e.Delta < 0 ? 1 : -1);
        }

        page.PreviewKeyDown += (_, e) =>
        {
            if (!active() || Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right)) return;
            if (Keyboard.FocusedElement is TextBoxBase or ComboBox or Slider or PasswordBox) return; // arrows edit there
            step(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        };
        // Preview, so it wins over any ScrollViewer underneath.
        page.PreviewMouseWheel += (_, e) =>
        {
            if (active() && (Keyboard.Modifiers & ModifierKeys.Shift) != 0) Wheel(e);
        };
        foreach (var area in plainWheelAreas)
            area.MouseWheel += (_, e) => { if (active()) Wheel(e); };

        // Keys only reach the page while focus is inside it, so take focus on a plain click.
        page.Focusable = true;
        page.FocusVisualStyle = null;
        page.AddHandler(UIElement.MouseDownEvent, new MouseButtonEventHandler((_, _) => { if (!page.IsKeyboardFocusWithin) page.Focus(); }), handledEventsToo: true);
        page.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) page.Dispatcher.BeginInvoke(() => { if (!page.IsKeyboardFocusWithin) page.Focus(); }); };
    }

    /// <summary>True when animations should be skipped (Windows setting or ours).</summary>
    public static bool ReduceMotion => !SystemParameters.ClientAreaAnimation || App.Current.Settings.ReduceMotion;

    /// <summary>Slides fresh content in from the side the user is stepping towards.</summary>
    public static void Slide(FrameworkElement content, int direction)
    {
        if (direction == 0 || ReduceMotion) return;
        var tt = new TranslateTransform(direction * 40, 0);
        content.RenderTransform = tt;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(direction * 40, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(200)));
    }
}
