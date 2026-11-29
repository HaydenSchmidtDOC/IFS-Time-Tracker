using TimeTracker.Core;
using Xunit;

namespace TimeTracker.Tests;

public class IdleTrackerTests
{
    private DateTime _now = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
    private long _idleMs;
    private uint _tick = 1000;
    private readonly List<DateTime> _fired = new();
    private readonly IdleTracker _t;

    public IdleTrackerTests()
    {
        _t = new IdleTracker(() => true, 5, () => _now, () => _idleMs, () => _tick);
        _t.IdleEnded += _fired.Add;
    }

    private void Advance(int minutes) { _now = _now.AddMinutes(minutes); _idleMs += minutes * 60_000L; }
    private void Input() { _idleMs = 0; _tick++; }

    // Regression: the unlock prompt is modal and its nested pump keeps ticking Poll. Fresh input
    // arriving while the dialog is open used to fire a second dialog for the same away span.
    [Fact]
    public void Reentrant_poll_during_prompt_does_not_fire_twice()
    {
        _t.Poll();
        Advance(10);          // away; screen off then lock
        _t.Poll();            // idle detected
        _t.Lock();
        _t.IdleEnded += _ => { Input(); _t.Poll(); };   // user moves mouse while dialog is open
        _t.Unlock();
        Input(); _t.Poll();
        Assert.Single(_fired);
    }

    [Fact]
    public void Idle_then_lock_then_unlock_fires_once()
    {
        _t.Poll(); Advance(10); _t.Poll(); _t.Lock(); Advance(1); _t.Unlock();
        Input(); _t.Poll(); _t.Poll();
        Assert.Single(_fired);
    }

    [Fact]
    public void Poll_return_without_lock_fires_once()
    {
        _t.Poll(); Advance(10); _t.Poll(); Input(); _t.Poll(); _t.Poll();
        Assert.Single(_fired);
    }
}
