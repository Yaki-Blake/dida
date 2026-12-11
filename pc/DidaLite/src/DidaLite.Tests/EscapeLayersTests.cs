using DidaLite.App.Services;
using Xunit;

namespace DidaLite.Tests;

/// <summary>Esc 收层顺序：右侧边栏先收，全空才收主页面；输入框里一律让路。</summary>
public sealed class EscapeLayersTests
{
    [Fact]
    public void Plain_main_page_closes_the_window()
    {
        Assert.Equal(EscapeTarget.Window,
            EscapeLayers.Pick(editingText: false, scheduleViewShowing: false,
                scheduleDetailOpen: false, courseDetailVisible: false, taskDetailVisible: false));
    }

    [Fact]
    public void Task_detail_closes_before_window()
    {
        Assert.Equal(EscapeTarget.TaskDetail,
            EscapeLayers.Pick(false, false, false, false, taskDetailVisible: true));
    }

    [Fact]
    public void Course_detail_closes_before_task_detail()
    {
        // 右侧那一格只放得下一个面板，但顺序要固定：课程先、任务后
        Assert.Equal(EscapeTarget.CourseDetail,
            EscapeLayers.Pick(false, false, false, courseDetailVisible: true, taskDetailVisible: true));
    }

    [Fact]
    public void Schedule_own_detail_closes_first()
    {
        Assert.Equal(EscapeTarget.ScheduleDetail,
            EscapeLayers.Pick(false, scheduleViewShowing: true, scheduleDetailOpen: true,
                courseDetailVisible: false, taskDetailVisible: false));
    }

    [Fact]
    public void Schedule_detail_is_ignored_when_that_page_is_hidden()
    {
        // 切到别的页了，看不见的详情不该被 Esc 关掉
        Assert.Equal(EscapeTarget.Window,
            EscapeLayers.Pick(false, scheduleViewShowing: false, scheduleDetailOpen: true,
                courseDetailVisible: false, taskDetailVisible: false));
    }

    [Fact]
    public void Editing_text_lets_the_textbox_keep_escape()
    {
        Assert.Equal(EscapeTarget.None,
            EscapeLayers.Pick(true, true, true, true, true));
    }

    [Fact]
    public void One_press_closes_one_layer_only()
    {
        // 全开着时第一下只收课表详情，剩下的下一按再收
        Assert.Equal(EscapeTarget.ScheduleDetail,
            EscapeLayers.Pick(false, true, true, true, true));
        Assert.Equal(EscapeTarget.CourseDetail,
            EscapeLayers.Pick(false, true, false, true, true));
        Assert.Equal(EscapeTarget.TaskDetail,
            EscapeLayers.Pick(false, true, false, false, true));
        Assert.Equal(EscapeTarget.Window,
            EscapeLayers.Pick(false, true, false, false, false));
    }
}
