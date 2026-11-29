using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using TimeTracker.Core;

namespace TimeTracker.App.Interop;

/// <summary>
/// Win32/WPF shell around <see cref="IdleTracker"/>: polls GetLastInputInfo every 15s and feeds
/// session lock/unlock in. Raises <see cref="IdleEnded"/> on return with the UTC instant the away
/// span began, so the app can offer to keep or discard that time.
/// </summary>
public sealed class IdleWatcher : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private readonly DispatcherTimer _timer;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly IdleTracker _tracker;

    public int ThresholdMinutes { get => _tracker.ThresholdMinutes; set => _tracker.ThresholdMinutes = value; }

    /// <summary>Raised on return from an idle/locked span longer than the threshold.</summary>
    public event Action<DateTime>? IdleEnded;

    public IdleWatcher(Func<bool> isRunning, int thresholdMinutes)
    {
        _tracker = new IdleTracker(isRunning, thresholdMinutes, () => DateTime.UtcNow,
            () => unchecked((uint)Environment.TickCount - GetLastInputTick()), GetLastInputTick);
        _tracker.IdleEnded += s => IdleEnded?.Invoke(s);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => _tracker.Poll();

        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public void Start() => _timer.Start();

    // SystemEvents raises on its own thread; hop to the UI thread so state isn't raced with Poll
    // and the prompt isn't created (and shown modally) on the wrong thread.
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock: _ui.BeginInvoke(_tracker.Lock); break;
            case SessionSwitchReason.SessionUnlock: _ui.BeginInvoke(_tracker.Unlock); break;
        }
    }

    private static uint GetLastInputTick()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? info.dwTime : 0;
    }

    public void Dispose()
    {
        _timer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }
}
