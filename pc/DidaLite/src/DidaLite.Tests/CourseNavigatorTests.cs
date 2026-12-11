using DidaLite.App.Services;
using Xunit;

namespace DidaLite.Tests;

/// <summary>课表里的课程导航：上下走时间顺序（上一节 / 下一节），左右只到紧挨着的那天。</summary>
public sealed class CourseNavigatorTests
{
    // 一周的课，按时间顺序排好：
    //   周一 1-2 节、2-4 节
    //   周二 1-2 节
    //   周三 3-4 节、4-6 节
    private static readonly CourseEntry[] Week =
    [
        new(0, 1, 1),
        new(1, 1, 2),
        new(2, 2, 1),
        new(3, 3, 2),
        new(4, 3, 3),
    ];

    [Fact]
    public void Down_goes_to_the_next_class_in_time_order()
    {
        // 周一 1-2 节的下一节就是周一 2-4 节
        Assert.Equal(new CourseEntry(1, 1, 2), CourseNavigator.Step(Week, Week[0], CourseDirection.Down));
    }

    [Fact]
    public void Up_goes_to_the_previous_class_in_time_order()
    {
        Assert.Equal(new CourseEntry(1, 1, 2), CourseNavigator.Step(Week, Week[2], CourseDirection.Up));
    }

    [Fact]
    public void Down_can_cross_into_the_next_day()
    {
        // 周二 1-2 节的下一节是周三 3-4 节（时间上更晚）
        Assert.Equal(new CourseEntry(3, 3, 2), CourseNavigator.Step(Week, Week[2], CourseDirection.Down));
    }

    [Fact]
    public void Vertical_step_stops_at_the_edges()
    {
        Assert.Null(CourseNavigator.Step(Week, Week[0], CourseDirection.Up));
        Assert.Null(CourseNavigator.Step(Week, Week[^1], CourseDirection.Down));
    }

    [Fact]
    public void Right_goes_to_the_adjacent_day()
    {
        // 周一 → 周二
        Assert.Equal(new CourseEntry(2, 2, 1), CourseNavigator.Step(Week, Week[1], CourseDirection.Right));
    }

    [Fact]
    public void Right_prefers_the_same_period_on_the_adjacent_day()
    {
        // 周三 3-4 节往右没课了；但周二的 1-2 节和周一同节次，优先同节次
        Assert.Equal(new CourseEntry(2, 2, 1), CourseNavigator.Step(Week, Week[3], CourseDirection.Left));
    }

    [Fact]
    public void Left_stops_when_the_adjacent_day_has_no_class()
    {
        // 周三往左是周二，周二有课；再往左是周一，也有课；到最左就没了
        Assert.NotNull(CourseNavigator.Step(Week, Week[3], CourseDirection.Left));
        Assert.Null(CourseNavigator.Step(Week, Week[0], CourseDirection.Left));
    }

    [Fact]
    public void Right_does_not_skip_to_a_farther_day()
    {
        // 周三往右：周四没课、周五没课 → 不动，不跨到更远的天
        Assert.Null(CourseNavigator.Step(Week, Week[4], CourseDirection.Right));
    }

    [Fact]
    public void Empty_list_never_moves()
    {
        Assert.Null(CourseNavigator.Step([], new CourseEntry(0, 1, 1), CourseDirection.Down));
    }
}
