namespace TimeTracker.Core;

/// <summary>
/// Idle/away state machine (no Win32/WPF so it is unit-testable). Raises <see cref="IdleEnded"/>
/// once per away span with the UTC instant it began. Not thread-safe: call from one thread.
/// </summary>
public sealed class IdleTracker
{
    private readonly Func<bool> _isRunning;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<long> _idleMs;
    private readonly Func<uint> _inputTick;

    private DateTime? _idleStartUtc;
    private bool _locked;
    // Input tick at unlock: until fresh input, the OS still reports pre-lock idle time, which would
    // re-detect the span the unlock already handled.
    private uint? _lastInputTickAtUnlock;

    public int ThresholdMinutes { get; set; }
    public event Action<DateTime>? IdleEnded;

    public IdleTracker(Func<bool> isRunning, int thresholdMinutes, Func<DateTime> utcNow, Func<long> idleMs, Func<uint> inputTick)
    {
        _isRunning = isRunning; ThresholdMinutes = thresholdMinutes;
        _utcNow = utcNow; _idleMs = idleMs; _inputTick = inputTick;
    }

    public void Poll()
    {
        if (!_isRunning()) { _idleStartUtc = null; return; }

        var idleMs = _idleMs();
        var now = _utcNow();

        if (_lastInputTickAtUnlock is uint unlockTick && _inputTick() == unlockTick)
        {
            _idleStartUtc = null;
            return;
        }
        _lastInputTickAtUnlock = null;

        if (idleMs >= ThresholdMinutes * 60_000L)
            _idleStartUtc ??= now.AddMilliseconds(-idleMs);
        else if (_idleStartUtc is DateTime start && !_locked)
        {
            // Clear BEFORE firing: the handler shows a modal dialog whose nested pump keeps
            // ticking Poll, and a stale start would fire a second dialog.
            _idleStartUtc = null;
            FireIfSignificant(start, now);
        }
    }

    public void Lock()
    {
        _locked = true;
        if (_isRunning()) _idleStartUtc ??= _utcNow();
    }

    public void Unlock()
    {
        _locked = false;
        _lastInputTickAtUnlock = _inputTick();
        if (_idleStartUtc is DateTime start)
        {
            _idleStartUtc = null;
            FireIfSignificant(start, _utcNow());
        }
    }

    private void FireIfSignificant(DateTime start, DateTime now)
    {
        if ((now - start).TotalMinutes >= ThresholdMinutes)
            IdleEnded?.Invoke(start);
    }
}
