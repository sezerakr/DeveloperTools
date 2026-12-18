using Avalonia;
using DeveloperTools.Views;
using Xunit;

namespace DeveloperTools.Tests;

public class AutoScrollTests
{
    [Fact] public void Speed_is_zero_in_dead_zone() => Assert.Equal(0, AutoScroll.Speed(10));
    [Fact] public void Speed_grows_with_distance() => Assert.Equal(10, AutoScroll.Speed(52));
    [Fact] public void Speed_is_capped() => Assert.Equal(80, AutoScroll.Speed(1000));
    [Fact] public void Speed_keeps_sign() => Assert.Equal(-10, AutoScroll.Speed(-52));
    [Fact] public void Speed_dead_zone_edge_is_zero() { Assert.Equal(0, AutoScroll.Speed(12)); Assert.Equal(0, AutoScroll.Speed(-12)); }

    private static AutoScroll.ScrollInfo Info(double ox, double oy, double ew, double eh, double vw, double vh) =>
        new(new Vector(ox, oy), new Size(ew, eh), new Size(vw, vh));

    [Fact]
    public void CanScroll_reports_each_direction()
    {
        Assert.Equal((false, true), AutoScroll.CanScroll(Info(0, 0, 100, 500, 100, 100)));
        Assert.Equal((true, false), AutoScroll.CanScroll(Info(0, 0, 500, 100, 100, 100)));
        Assert.Equal((false, false), AutoScroll.CanScroll(Info(0, 0, 100, 100, 100, 100)));
        Assert.Equal((false, false), AutoScroll.CanScroll(Info(0, 0, 100.4, 100.4, 100, 100))); // sub-pixel overflow is not scrollable
    }

    [Fact]
    public void ChooseTarget_takes_the_nearest_scrollable_candidate()
    {
        var none = Info(0, 0, 100, 100, 100, 100);
        var tall = Info(0, 0, 100, 900, 100, 100);
        Assert.Equal(1, AutoScroll.ChooseTarget(new[] { none, tall, tall }));
        Assert.Equal(0, AutoScroll.ChooseTarget(new[] { tall, none }));
        Assert.Equal(-1, AutoScroll.ChooseTarget(new[] { none, none }));
        Assert.Equal(-1, AutoScroll.ChooseTarget(System.Array.Empty<AutoScroll.ScrollInfo>()));
    }

    [Fact]
    public void DecideMode_is_click_for_a_still_short_press()
    {
        Assert.Equal(AutoScroll.Mode.Click, AutoScroll.DecideMode(new Point(50, 50), new Point(52, 53), 150, false));
    }

    [Theory]
    [InlineData(50, 60, 150, false)] // moved past the threshold
    [InlineData(50, 50, 900, false)] // held too long
    [InlineData(50, 50, 100, true)]  // went out and came back
    public void DecideMode_is_drag_otherwise(double rx, double ry, long ms, bool wentOut)
    {
        Assert.Equal(AutoScroll.Mode.Drag, AutoScroll.DecideMode(new Point(50, 50), new Point(rx, ry), ms, wentOut));
    }

    [Fact]
    public void ExceedsThreshold_compares_distance_from_the_press()
    {
        Assert.False(AutoScroll.ExceedsThreshold(new Point(0, 0), new Point(3, 2)));
        Assert.True(AutoScroll.ExceedsThreshold(new Point(0, 0), new Point(0, 5)));
    }

    [Fact]
    public void Step_moves_by_the_speed_in_scrollable_directions_only()
    {
        var info = Info(0, 100, 100, 1000, 100, 100);
        var next = AutoScroll.Step(info, 30, 52); // dx ignored (cannot scroll x), dy 52 px -> 10
        Assert.Equal(new Vector(0, 110), next);
    }

    [Fact]
    public void Step_clamps_to_the_scrollable_range()
    {
        var info = Info(0, 895, 500, 1000, 100, 100);
        Assert.Equal(new Vector(0, 900), AutoScroll.Step(info, 0, 1000));
        var top = Info(5, 3, 500, 1000, 100, 100);
        Assert.Equal(new Vector(0, 0), AutoScroll.Step(top, -1000, -1000));
    }
}
