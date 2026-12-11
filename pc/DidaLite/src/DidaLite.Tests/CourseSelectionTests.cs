using DidaLite.App.Services;
using Xunit;

namespace DidaLite.Tests;

/// <summary>格子里「当前选中那门课」的判定：只有右侧详情开着的那门带框。</summary>
public sealed class CourseSelectionTests
{
    private static ScheduleEvent Course(
        int week = 12, int weekday = 1, int slot = 2,
        string start = "10:20", string name = "高等数学 I") =>
        new()
        {
            Week = week,
            Weekday = weekday,
            Slot = slot,
            Start = start,
            Name = name,
        };

    [Fact]
    public void Same_course_in_the_same_slot_counts_as_the_same_one()
    {
        var a = Course();
        var b = Course();

        Assert.True(CourseSelection.IsSame(a, b));
    }

    [Fact]
    public void Different_day_is_not_the_same_course()
    {
        Assert.False(CourseSelection.IsSame(Course(weekday: 1), Course(weekday: 2)));
    }

    [Fact]
    public void Different_slot_is_not_the_same_course()
    {
        Assert.False(CourseSelection.IsSame(Course(slot: 2), Course(slot: 4, start: "15:50")));
    }

    [Fact]
    public void Different_name_is_not_the_same_course()
    {
        Assert.False(CourseSelection.IsSame(Course(name: "高等数学 I"), Course(name: "离散数学")));
    }

    [Fact]
    public void Null_is_never_the_same_course()
    {
        Assert.False(CourseSelection.IsSame(null, Course()));
        Assert.False(CourseSelection.IsSame(Course(), null));
        Assert.False(CourseSelection.IsSame(null, null));
    }

    [Fact]
    public void Mark_selects_exactly_one_course()
    {
        var math = Course();
        var mathAgain = Course();
        var other = Course(weekday: 3, name: "离散数学");
        var events = new[] { math, mathAgain, other };

        CourseSelection.Mark(events, math);

        Assert.True(math.IsSelected);
        Assert.True(mathAgain.IsSelected);   // 同一门课同一节，两个事件都算
        Assert.False(other.IsSelected);
    }

    [Fact]
    public void Mark_with_nothing_selected_clears_every_course()
    {
        var math = Course();
        math.IsSelected = true;

        CourseSelection.Mark([math], null);

        Assert.False(math.IsSelected);
    }
}
