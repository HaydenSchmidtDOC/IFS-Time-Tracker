using TimeTracker.Core.Timesheet;
using Xunit;

namespace TimeTracker.Tests;

public class BlockEditRulesTests
{
    private static readonly DateTime D = new(2026, 11, 26);
    private static DateTime T(int h, int m = 0) => D.AddHours(h).AddMinutes(m);

    [Fact]
    public void TouchingEdges_DoNotOverlap()
    {
        Assert.False(BlockEditRules.Overlaps(T(9), T(10), T(10), T(11)));
        Assert.True(BlockEditRules.Overlaps(T(9), T(10, 1), T(10), T(11)));
    }

    [Fact]
    public void Clip_PullsEndsOutOfPartiallyOverlappedRanges()
    {
        var occ = new[] { (T(8), T(9, 30)), (T(11), T(12)) };
        Assert.Equal((T(9, 30), T(11)), BlockEditRules.ClipToEdges(T(9), T(11, 30), occ));
    }

    [Fact]
    public void Clip_LeavesFullyContainedRangesForSplitting()
    {
        var occ = new[] { (T(10), T(11)) };
        Assert.Equal((T(9), T(12)), BlockEditRules.ClipToEdges(T(9), T(12), occ));
    }

    [Fact]
    public void Split_ProducesGaps_AndAbsorbsSlivers()
    {
        var spanned = new[] { (T(10), T(11)), (T(11, 2), T(12)) };
        var segs = BlockEditRules.SplitAroundSpanned(T(9), T(13), spanned, TimeSpan.FromMinutes(5));
        Assert.Equal(new[] { (T(9), T(10)), (T(12), T(13)) }, segs);

        var none = BlockEditRules.SplitAroundSpanned(T(9), T(13), spanned, TimeSpan.Zero);
        Assert.Equal(3, none.Count); // the 2-minute gap survives when the minimum is off
    }

    [Fact]
    public void Split_ExactMatch_LeavesNothing()
        => Assert.Empty(BlockEditRules.SplitAroundSpanned(T(9), T(10), new[] { (T(9), T(10)) }, TimeSpan.Zero));

    [Fact]
    public void LastDay_MidnightEndStaysOnStartDay()
    {
        Assert.Equal(D, BlockEditRules.LastDay(T(22), D.AddDays(1)));
        Assert.Equal(D.AddDays(1), BlockEditRules.LastDay(T(22), D.AddDays(1).AddMinutes(30)));
        Assert.Equal(D, BlockEditRules.LastDay(T(9), T(9))); // empty span never goes before start
    }

    [Fact]
    public void MonthFile_RejectsCrossMonthMoves()
    {
        Assert.True(BlockEditRules.StaysInMonthFile(new(2026, 11, 1), new(2026, 11, 30)));
        Assert.False(BlockEditRules.StaysInMonthFile(new(2026, 11, 30), new(2026, 12, 1)));
    }
}
