using TimeTracker.Core;
using TimeTracker.Core.Timesheet;
using Xunit;

namespace TimeTracker.Tests;

public class AggregatorTests
{
    private static readonly DateTime D = new(2026, 11, 26);

    private static TimeBlock B(string code, DateTime s, DateTime e, bool unscheduled = false)
        => new() { ProjectCode = code, StartLocal = s, EndLocal = e, DurationSeconds = (long)(e - s).TotalSeconds, Unscheduled = unscheduled };

    [Fact]
    public void SplitsAtMidnight_AndClipsToRange()
    {
        var blocks = new[]
        {
            B("A", D.AddHours(23), D.AddDays(1).AddHours(1)), // 1h on D, 1h on D+1
            B("B", D.AddHours(9), D.AddHours(10)),
            B("A", D.AddDays(-1).AddHours(9), D.AddDays(-1).AddHours(10)), // outside range
        };

        var byDay = Aggregator.SecondsByDay(blocks, D, D.AddDays(1), b => b.ProjectCode);

        Assert.Equal(3600, byDay[D]["A"]);
        Assert.Equal(3600, byDay[D]["b"]); // keys are case-insensitive, like project codes
        Assert.Equal(3600, byDay[D.AddDays(1)]["A"]);
        Assert.False(byDay.ContainsKey(D.AddDays(-1)));
        Assert.Equal(7200, Aggregator.Seconds(blocks, D, D.AddDays(1), b => b.ProjectCode)["A"]);
    }

    [Fact]
    public void UnscheduledCountsOnItsDay()
    {
        var amount = B("A", D, D.AddHours(2), unscheduled: true);
        Assert.Equal(7200, Aggregator.Seconds(new[] { amount }, D, D, b => b.ProjectCode)["A"]);
    }
}

public class LiveBlockTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tt-live-" + Guid.NewGuid().ToString("N"));
    private DateTime _nowUtc;
    private readonly TrackerService _svc;

    public LiveBlockTests()
    {
        var paths = new AppPaths(_dir);
        // Just before local midnight, whatever the test machine's zone.
        _nowUtc = DateTime.Today.AddDays(1).AddMinutes(-30).ToUniversalTime();
        _svc = new TrackerService(new JsonStore(paths), new CsvLog(paths), () => _nowUtc);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void NullWhenStopped_AndGrowsWhileRunning()
    {
        Assert.Null(_svc.LiveBlock());
        var p = new Project { Code = "A", Name = "A" };
        _svc.AddProject(p);
        _svc.StartOrSwitch(p);
        _nowUtc = _nowUtc.AddMinutes(10);

        var live = Assert.IsType<TimeBlock>(_svc.LiveBlock());
        Assert.Equal((p.Id, 600L), (live.ProjectId, live.DurationSeconds));
        Assert.Equal(TimeSpan.FromMinutes(10), live.EndLocal - live.StartLocal);
    }

    [Fact]
    public void TodayTotals_CountOnlyPartAfterMidnight()
    {
        var p = new Project { Code = "A", Name = "A" };
        _svc.AddProject(p);
        _svc.StartOrSwitch(p);
        _nowUtc = _nowUtc.AddMinutes(45); // 30 min yesterday, 15 min today

        Assert.Equal(900, _svc.TodaySecondsByProject()["A"]);
    }
}
