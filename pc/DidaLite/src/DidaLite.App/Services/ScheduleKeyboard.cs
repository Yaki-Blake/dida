using System.Windows.Input;

namespace DidaLite.App.Services;

/// <summary>课表页的一次按键该做什么。</summary>
public enum ScheduleKeyAction
{
    /// <summary>不归课表页管（不在课表页、或正在输入框里打字）。</summary>
    None,

    /// <summary>左右翻整周。</summary>
    SwitchWeek,

    /// <summary>在附近有课的格子之间挪一格。</summary>
    MoveCourse,

    /// <summary>进第一个备注框。</summary>
    EditFirstNote,

    /// <summary>收起右侧详情栏。</summary>
    CloseDetail,
}

/// <summary>一次按键的结论：做什么，往哪个方向挪。</summary>
public readonly record struct ScheduleKeyDecision(ScheduleKeyAction Action, CourseDirection Direction)
{
    public bool Handled => Action != ScheduleKeyAction.None;
}

/// <summary>
/// 课表页的键盘分工，单独放一份纯逻辑：
/// <list type="bullet">
///   <item>右侧详情开着：方向键和 WASD 都在「附近有课的格子」之间挪（上下=上一节/下一节，左右=紧挨着的那天），Enter 进第一个备注，Esc 收起详情；</item>
///   <item>详情没开：只有左右翻周；</item>
///   <item>正在写备注：键盘全部让给输入框——方向键移光标、WASD 打字、Tab 跳下一个备注框。</item>
/// </list>
/// </summary>
public static class ScheduleKeyboard
{
    /// <summary>判一次按键。</summary>
    public static ScheduleKeyDecision Decide(
        Key key,
        bool scheduleMode,
        bool detailOpen,
        bool editingNote,
        bool focusInTextBox)
    {
        if (!scheduleMode) return new(ScheduleKeyAction.None, default);

        if (key == Key.Escape)
            return detailOpen
                ? new(ScheduleKeyAction.CloseDetail, default)
                : new(ScheduleKeyAction.None, default);

        // 正在写备注（或焦点在输入框）：键盘全归输入框
        if (editingNote || focusInTextBox) return new(ScheduleKeyAction.None, default);

        if (key == Key.Enter)
            return detailOpen
                ? new(ScheduleKeyAction.EditFirstNote, default)
                : new(ScheduleKeyAction.None, default);

        if (detailOpen)
        {
            var direction = DirectionOf(key);
            if (direction is { } d) return new(ScheduleKeyAction.MoveCourse, d);
            return new(ScheduleKeyAction.None, default);
        }

        // 详情没开：左右翻周
        if (key is Key.Left or Key.Right) return new(ScheduleKeyAction.SwitchWeek, default);

        return new(ScheduleKeyAction.None, default);
    }

    /// <summary>方向键 / WASD 各自对应的方向；其它键返回 null。</summary>
    public static CourseDirection? DirectionOf(Key key) => key switch
    {
        Key.Up or Key.W => CourseDirection.Up,
        Key.Down or Key.S => CourseDirection.Down,
        Key.Left or Key.A => CourseDirection.Left,
        Key.Right or Key.D => CourseDirection.Right,
        _ => null,
    };
}
