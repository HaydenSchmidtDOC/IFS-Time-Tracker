using TimeTracker.Core;
using Xunit;

namespace TimeTracker.Tests;

public class SwitcherListTests
{
    private static Project P(string id, string code, string name = "", string asn = "")
        => new() { Id = id, Code = code, Name = name, Asn = asn, Enabled = true };

    private static TimeBlock B(string id, int hour) => new() { ProjectId = id, EndLocal = new DateTime(2026, 11, 26, hour, 0, 0) };

    [Fact]
    public void Order_is_running_then_most_recent_then_code()
    {
        var ps = new[] { P("a", "ZULU"), P("b", "ALPHA"), P("c", "MIKE"), P("d", "BRAVO") };
        var recent = new[] { B("c", 9), B("d", 11), B("c", 10) };
        var order = SwitcherList.Order(ps, activeId: "a", recent).Select(p => p.Id);
        Assert.Equal(new[] { "a", "d", "c", "b" }, order);
    }

    [Fact]
    public void Starts_on_previous_project_only_while_running()
    {
        Assert.Equal(1, SwitcherList.InitialIndex(3, running: true));
        Assert.Equal(0, SwitcherList.InitialIndex(3, running: false));
        Assert.Equal(0, SwitcherList.InitialIndex(1, running: true));
    }

    [Theory]
    [InlineData(0, -1, 3, true, 2)]
    [InlineData(2, 1, 3, true, 0)]
    [InlineData(1, -7, 3, true, 0)]
    [InlineData(0, -1, 3, false, 0)]
    [InlineData(2, 5, 3, false, 2)]
    [InlineData(0, 1, 0, true, 0)]
    public void Step_wraps_or_clamps(int index, int delta, int count, bool wrap, int expected)
        => Assert.Equal(expected, SwitcherList.Step(index, delta, count, wrap));

    [Fact]
    public void Filter_matches_code_name_asn_with_code_prefix_first()
    {
        var ps = new List<Project> { P("a", "XBRIDGE"), P("b", "OTHER", name: "bridge works"), P("c", "BRIDGE-2"), P("d", "NOPE", asn: "123") };
        Assert.Equal(new[] { "c", "a", "b" }, SwitcherList.Filter(ps, "bri").Select(p => p.Id));
        Assert.Equal(new[] { "d" }, SwitcherList.Filter(ps, "12").Select(p => p.Id));
        Assert.Equal(4, SwitcherList.Filter(ps, "  ").Count);
    }

    [Fact]
    public void Faster_wheel_moves_further()
    {
        Assert.Equal(1, SwitcherList.WheelSteps(200));
        Assert.Equal(2, SwitcherList.WheelSteps(30));
        Assert.Equal(3, SwitcherList.WheelSteps(5));
    }
}
