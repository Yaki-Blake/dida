namespace DidaLite.App.Services;

/// <summary>课表里的一节课：星期几（1=周一 … 7=周日）+ 第几节 + 一个唯一编号。</summary>
public sealed record CourseEntry(int Id, int Weekday, int Slot);

/// <summary>方向键 / WASD 在课表里的四个方向。</summary>
public enum CourseDirection
{
    Up,
    Down,
    Left,
    Right,
}

/// <summary>
/// 右侧课程详情开着时，方向键 / WASD 在课程之间挪动的规则：
/// <list type="bullet">
///   <item>上下：按时间顺序走——上一节课 / 下一节课（跨天也照时间走）；</item>
///   <item>左右：只到紧挨着的那一天；那天没课就不动，不往更远的天跳。</item>
/// </list>
/// 纯函数，不碰 UI，顺序和边界都能直接用单元测试盯住。
/// </summary>
public static class CourseNavigator
{
    /// <summary>
    /// 找下一门课。ordered 必须按时间顺序排好（星期几 → 节次 → 开始时间）。
    /// 返回 null 表示这个方向上没有课了。
    /// </summary>
    public static CourseEntry? Step(IReadOnlyList<CourseEntry> ordered, CourseEntry current, CourseDirection direction)
    {
        if (ordered.Count == 0) return null;

        var index = -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Id == current.Id) { index = i; break; }
        }
        if (index < 0) return null;

        switch (direction)
        {
            case CourseDirection.Up:
                // 上一节课：时间顺序里的前一个
                return index > 0 ? ordered[index - 1] : null;

            case CourseDirection.Down:
                // 下一节课：时间顺序里的后一个
                return index < ordered.Count - 1 ? ordered[index + 1] : null;

            default:
            {
                // 左右：只找紧挨着的那一天，那天没课就不动
                var targetDay = direction == CourseDirection.Right ? current.Weekday + 1 : current.Weekday - 1;
                if (targetDay is < 1 or > 7) return null;

                var column = ordered.Where(e => e.Weekday == targetDay).ToList();
                if (column.Count == 0) return null;

                // 同一节次优先；没有就挑离当前节次最近的一节，一样近取时间靠前的
                CourseEntry? best = null;
                foreach (var entry in column)
                {
                    if (best is null) { best = entry; continue; }
                    if (entry.Slot == current.Slot) { best = entry; break; }

                    var candidateGap = Math.Abs(entry.Slot - current.Slot);
                    var bestGap = Math.Abs(best.Slot - current.Slot);
                    if (candidateGap < bestGap) best = entry;
                }

                return best;
            }
        }
    }
}
