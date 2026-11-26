using TimeTracker.Core.Timesheet;
using Xunit;

namespace TimeTracker.Tests;

public class SnapEngineTests
{
    private static readonly DateTime Day = new(2026, 11, 26);
    private static DateTime At(int h, int m, int s = 0) => Day.AddHours(h).AddMinutes(m).AddSeconds(s);

    [Fact]
    public void NoMagnets_RoundsToGrid()
    {
        var e = new SnapEngine(gridMinutes: 15, reachMinutes: 5);
        Assert.Equal(new SnapResult(At(9, 15), SnapTarget.Grid), e.Snap(At(9, 8)));
        Assert.Equal(new SnapResult(At(9, 0), SnapTarget.Grid), e.Snap(At(9, 7)));
    }

    [Fact]
    public void GridBelowOne_ActsAsOneMinute()
    {
        var e = new SnapEngine(0, 0);
        Assert.Equal(At(9, 8), e.Snap(At(9, 7, 40)).Time);
    }

    [Fact]
    public void MagnetInReach_BeatsGrid_AndIsTruncatedToMinute()
    {
        var e = new SnapEngine(15, 5);
        e.AddBlock("a", At(8, 0), At(10, 7, 59));
        Assert.Equal(new SnapResult(At(10, 7), SnapTarget.BlockEdge), e.Snap(At(10, 4)));
    }

    [Fact]
    public void MagnetOutOfReach_FallsBackToGrid()
    {
        var e = new SnapEngine(15, 2);
        e.AddBlock("a", At(8, 0), At(10, 7));
        Assert.Equal(SnapTarget.Grid, e.Snap(At(10, 2)).Target);
    }

    [Fact]
    public void ExcludedBlock_DoesNotAttractItself()
    {
        var e = new SnapEngine(15, 5);
        e.AddBlock("self", At(10, 7), At(11, 0));
        Assert.Equal(new SnapResult(At(10, 0), SnapTarget.Grid), e.Snap(At(10, 6), excludeId: "self"));
    }

    [Fact]
    public void NowIsAMagnet()
    {
        var e = new SnapEngine(15, 5);
        e.AddNow(At(14, 3, 30));
        Assert.Equal(new SnapResult(At(14, 3), SnapTarget.Now), e.Snap(At(14, 5)));
    }

    [Fact]
    public void Span_SnapsByCloserEdge()
    {
        var e = new SnapEngine(15, 5);
        e.AddBlock("a", At(12, 0), At(13, 0));
        // Dragged 60-min span: start 10:57 is 3 min from nothing; end 11:57 is 3 min from 12:00.
        var r = e.SnapSpanStart(At(10, 57), TimeSpan.FromHours(1));
        Assert.Equal(new SnapResult(At(11, 0), SnapTarget.BlockEdge), r);
    }

    [Fact]
    public void Span_StartWinsTies_AndGridIsFallback()
    {
        var e = new SnapEngine(15, 5);
        e.AddBlock("a", At(8, 0), At(9, 0));   // start magnet 9:00
        e.AddBlock("b", At(11, 0), At(12, 0)); // end magnet 11:00
        Assert.Equal(At(9, 0), e.SnapSpanStart(At(9, 2), TimeSpan.FromMinutes(116)).Time); // both 2 min away

        var empty = new SnapEngine(15, 5);
        Assert.Equal(new SnapResult(At(9, 0), SnapTarget.Grid), empty.SnapSpanStart(At(9, 6), TimeSpan.FromHours(1)));
    }
}
