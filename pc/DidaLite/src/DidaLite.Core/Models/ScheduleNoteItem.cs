namespace DidaLite.Core.Models;

/// <summary>
/// 课表备注的同步单元。键的语义**以电脑端为准**，两端都按同一套规则算：
/// <list type="bullet">
///   <item>长期备注 = 课程名，这门课每次上课看到同一份；</item>
///   <item>单次备注 = 日期 + 节次段 + 课程名，只对某一天的某一次课生效。</item>
/// </list>
/// <para>
/// Id 就是上面两种键加前缀拼出来的稳定字符串。服务端只把它当不透明字符串存取，
/// 不需要理解语义——这样以后想改键规则，只动两端、不动库。
/// </para>
/// <para>
/// 节次段用的是课表事件里的 Slot（1 = 第 1-2 节、2 = 第 3-4 节 …… 6 = 第 11-12 节），
/// 不是单节课的序号：连排两节在课表里本来就是一个块。
/// </para>
/// </summary>
public sealed class ScheduleNoteItem
{
    /// <summary>长期备注的 Id 前缀。</summary>
    public const string LongPrefix = "long:";

    /// <summary>单次备注的 Id 前缀。</summary>
    public const string OncePrefix = "once:";

    public string Id { get; set; } = string.Empty;

    /// <summary>正文；墓碑时为空串。</summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>墓碑标记，删除不做物理删除——否则另一端会把"没收到"当成"没改过"。</summary>
    public bool Deleted { get; set; }

    /// <summary>最后修改时间，UTC 毫秒；冲突裁决依据。</summary>
    public long UpdatedAt { get; set; }

    /// <summary>服务端权威版本号，客户端只读。</summary>
    public long Rev { get; set; }

    /// <summary>长期备注的 Id：<c>long:高等数学 I</c>。</summary>
    public static string LongId(string? course) => LongPrefix + NormalizeCourse(course);

    /// <summary>单次备注的 Id：<c>once:2026-09-14|1|高等数学 I</c>。</summary>
    public static string OnceId(string? date, int slot, string? course) =>
        OncePrefix + NormalizeDate(date) + "|" + NormalizeSlot(slot) + "|" + NormalizeCourse(course);

    /// <summary>
    /// 课程名归一：去首尾空白 + 连续空白折成一个空格。
    /// <para>
    /// 手机端的课程名是从教务 HTML 的文本里切出来的，中间可能带双空格或全角空格；
    /// 电脑端的课程名来自结构化导入。两边不归一，键就差一个空格，备注永远对不上同一条。
    /// </para>
    /// </summary>
    public static string NormalizeCourse(string? course)
    {
        if (string.IsNullOrWhiteSpace(course)) return string.Empty;

        var sb = new System.Text.StringBuilder(course.Length);
        var space = false;
        foreach (var ch in course.Trim())
        {
            // 全角空格也算空白，教务页里两种都有
            if (char.IsWhiteSpace(ch) || ch == '\u3000')
            {
                space = true;
                continue;
            }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>日期归一：只留 yyyy-MM-dd，去掉可能的空白与分隔符变体。</summary>
    public static string NormalizeDate(string? date) => (date ?? string.Empty).Trim().Replace('/', '-');

    /// <summary>
    /// 把课表事件的 Slot（1..6 的连排段）归一化。
    /// 老数据里偶尔出现越界值，夹到 1..6 免得拼出两种键指向同一节课。
    /// </summary>
    public static int NormalizeSlot(int slot) => Math.Clamp(slot, 1, 6);
}
