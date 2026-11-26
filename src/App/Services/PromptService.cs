using System.Windows;

namespace TimeTracker.App.Services;

public enum PromptPriority { High, Normal, Low }

/// <summary>Shows small prompt windows one at a time, highest priority first, anchored to the
/// bottom-right of the work area (above the tray). Callers await the answer instead of blocking
/// in ShowDialog, so prompts never stack on top of each other.</summary>
public sealed class PromptService
{
    private sealed record Item(PromptPriority Priority, long Seq, bool Activate, Func<Window> Build, Action<Window> Done);

    private readonly List<Item> _pending = new();
    private long _seq;
    private Window? _current;

    public Task<T> Show<TWindow, T>(PromptPriority priority, Func<TWindow> build, Func<TWindow, T> result, bool activate = false)
        where TWindow : Window
    {
        var tcs = new TaskCompletionSource<T>();
        _pending.Add(new Item(priority, _seq++, activate, build, w =>
        {
            try { tcs.TrySetResult(result((TWindow)w)); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }));
        ShowNext();
        return tcs.Task;
    }

    private void ShowNext()
    {
        if (_current is not null || _pending.Count == 0) return;
        var item = _pending.OrderBy(i => i.Priority).ThenBy(i => i.Seq).First();
        _pending.Remove(item);

        var w = item.Build();
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.ShowActivated = item.Activate;
        w.Topmost = true;
        w.SizeChanged += (_, _) => Anchor(w);
        w.Closed += (_, _) =>
        {
            _current = null;
            item.Done(w);
            ShowNext();
        };
        _current = w;
        w.Show();
        Anchor(w);
        if (item.Activate) w.Activate();
    }

    // Prompt windows carry their own 12 px shadow margin, so flush to the corner still leaves a gap.
    private static void Anchor(Window w)
    {
        var wa = SystemParameters.WorkArea;
        w.Left = wa.Right - w.ActualWidth;
        w.Top = wa.Bottom - w.ActualHeight;
    }
}
