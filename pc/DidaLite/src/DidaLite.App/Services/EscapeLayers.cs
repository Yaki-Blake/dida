namespace DidaLite.App.Services;

/// <summary>按一下 Esc 该收起哪一层。</summary>
public enum EscapeTarget
{
    /// <summary>这一下不归窗口管（正在输入框里编辑，交给输入框自己）。</summary>
    None,

    /// <summary>课表页右侧的课程详情。</summary>
    ScheduleDetail,

    /// <summary>主界面右侧的课程详情面板。</summary>
    CourseDetail,

    /// <summary>主界面右侧的任务详情面板。</summary>
    TaskDetail,

    /// <summary>右侧都收干净了：把主窗口收进托盘。</summary>
    Window,
}

/// <summary>
/// Esc 的层级规则，单独放一份纯逻辑，方便直接用单元测试盯住顺序：
/// 设置窗 → 右侧边栏 → 主页面，每按一次只收一层，绝不一键把整窗关掉。
/// </summary>
public static class EscapeLayers
{
    /// <summary>
    /// 选这一下 Esc 的目标。入参都是「当前开着什么」，顺序即优先级。
    /// </summary>
    /// <param name="editingText">焦点在输入框里：Esc 交给输入框，窗口不抢。</param>
    /// <param name="scheduleViewShowing">现在显示的是课表页。</param>
    /// <param name="scheduleDetailOpen">课表页自己的课程详情开着。</param>
    /// <param name="courseDetailVisible">主界面右侧的课程详情开着。</param>
    /// <param name="taskDetailVisible">主界面右侧的任务详情开着。</param>
    public static EscapeTarget Pick(
        bool editingText,
        bool scheduleViewShowing,
        bool scheduleDetailOpen,
        bool courseDetailVisible,
        bool taskDetailVisible)
    {
        // 正在打字：Esc 很可能是要取消这次输入，窗口别伸手
        if (editingText) return EscapeTarget.None;

        // 右侧那一格只可能开着一个面板，先关它
        if (scheduleViewShowing && scheduleDetailOpen) return EscapeTarget.ScheduleDetail;
        if (courseDetailVisible) return EscapeTarget.CourseDetail;
        if (taskDetailVisible) return EscapeTarget.TaskDetail;

        // 面板都收完了，才轮到主页面
        return EscapeTarget.Window;
    }
}
