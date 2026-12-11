namespace DidaLite.App.Services;

/// <summary>
/// 「哪一门课被选中」的判定：只有右侧详情开着的那门课带框。
/// 单独放一份纯逻辑，格子上的框与角标就能被单元测试盯住。
/// </summary>
public static class CourseSelection
{
    /// <summary>两门课是不是同一节（同一教学周、同一天、同一节次、同一时间、同一门课）。</summary>
    public static bool IsSame(ScheduleEvent? a, ScheduleEvent? b)
    {
        if (a is null || b is null) return false;

        return a.Week == b.Week
            && a.Weekday == b.Weekday
            && a.Slot == b.Slot
            && a.Start == b.Start
            && a.Name == b.Name;
    }

    /// <summary>把选中状态写到每一门课上：只有选中那门为 true。</summary>
    public static void Mark(IEnumerable<ScheduleEvent> events, ScheduleEvent? selected)
    {
        foreach (var e in events)
        {
            e.IsSelected = IsSame(e, selected);
        }
    }
}
