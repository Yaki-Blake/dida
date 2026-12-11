using System.Windows.Input;
using DidaLite.App.Services;
using Xunit;

namespace DidaLite.Tests;

/// <summary>课表页的键盘分工：详情开着时方向键挪课程，详情没开时左右翻周。</summary>
public sealed class ScheduleKeyboardTests
{
    [Fact]
    public void Detail_open_uses_arrows_for_course_navigation()
    {
        var d = ScheduleKeyboard.Decide(Key.Up, scheduleMode: true, detailOpen: true,
            editingNote: false, focusInTextBox: false);

        Assert.Equal(ScheduleKeyAction.MoveCourse, d.Action);
        Assert.Equal(CourseDirection.Up, d.Direction);
    }

    [Theory]
    [InlineData(Key.Up, CourseDirection.Up)]
    [InlineData(Key.Down, CourseDirection.Down)]
    [InlineData(Key.Left, CourseDirection.Left)]
    [InlineData(Key.Right, CourseDirection.Right)]
    [InlineData(Key.W, CourseDirection.Up)]
    [InlineData(Key.S, CourseDirection.Down)]
    [InlineData(Key.A, CourseDirection.Left)]
    [InlineData(Key.D, CourseDirection.Right)]
    public void Both_arrows_and_wasd_navigate_when_detail_is_open(Key key, CourseDirection expected)
    {
        var d = ScheduleKeyboard.Decide(key, scheduleMode: true, detailOpen: true,
            editingNote: false, focusInTextBox: false);

        Assert.Equal(ScheduleKeyAction.MoveCourse, d.Action);
        Assert.Equal(expected, d.Direction);
    }

    [Fact]
    public void Detail_closed_uses_left_right_for_weeks()
    {
        foreach (var key in new[] { Key.Left, Key.Right })
        {
            var d = ScheduleKeyboard.Decide(key, scheduleMode: true, detailOpen: false,
                editingNote: false, focusInTextBox: false);
            Assert.Equal(ScheduleKeyAction.SwitchWeek, d.Action);
        }
    }

    [Fact]
    public void Editing_a_note_hands_everything_to_the_textbox()
    {
        foreach (var key in new[] { Key.Up, Key.Down, Key.Left, Key.Right, Key.W, Key.A, Key.Enter })
        {
            var d = ScheduleKeyboard.Decide(key, scheduleMode: true, detailOpen: true,
                editingNote: true, focusInTextBox: false);
            Assert.Equal(ScheduleKeyAction.None, d.Action);
        }
    }

    [Fact]
    public void Focus_in_textbox_hands_everything_to_the_textbox()
    {
        var d = ScheduleKeyboard.Decide(Key.Left, scheduleMode: true, detailOpen: true,
            editingNote: false, focusInTextBox: true);
        Assert.Equal(ScheduleKeyAction.None, d.Action);
    }

    [Fact]
    public void Enter_opens_the_first_note_when_detail_is_open()
    {
        var d = ScheduleKeyboard.Decide(Key.Enter, scheduleMode: true, detailOpen: true,
            editingNote: false, focusInTextBox: false);
        Assert.Equal(ScheduleKeyAction.EditFirstNote, d.Action);
    }

    [Fact]
    public void Escape_closes_the_detail()
    {
        var d = ScheduleKeyboard.Decide(Key.Escape, scheduleMode: true, detailOpen: true,
            editingNote: false, focusInTextBox: false);
        Assert.Equal(ScheduleKeyAction.CloseDetail, d.Action);
    }

    [Fact]
    public void Not_on_schedule_page_nothing_happens()
    {
        var d = ScheduleKeyboard.Decide(Key.Left, scheduleMode: false, detailOpen: false,
            editingNote: false, focusInTextBox: false);
        Assert.Equal(ScheduleKeyAction.None, d.Action);
    }
}
