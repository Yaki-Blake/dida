using DidaLite.Core.Models;

namespace DidaLite.Data.Sync;

/// <summary>
/// 课表备注在**客户端**的读写口子。同步客户端（DidaLite.Data）不直接认识
/// App 里那份 JSON 文件，只通过这个接口取快照、落服务端版本。
///
/// 只有两个动作，因为备注走的是全量快照同步：推整份、收整份，
/// 不像便签那样需要记 sentUpdatedAt 清 dirty——服务端把没变的条目原样回传，
/// 客户端按 updated_at 对齐 rev 就够了。
/// </summary>
public interface IScheduleNoteHost
{
    /// <summary>本地全量快照（含墓碑），用于上传。</summary>
    IReadOnlyList<ScheduleNoteItem> Snapshot();

    /// <summary>
    /// 落服务端版本：服务端更新就覆盖本地，时间相同则只对齐 rev。
    /// 返回真正被改写的条数，供同步提示使用。
    /// </summary>
    int ApplyServer(IReadOnlyList<ScheduleNoteItem> items);
}
