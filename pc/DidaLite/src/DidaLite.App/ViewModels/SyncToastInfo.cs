namespace DidaLite.App.ViewModels;

/// <summary>同步浮层的三种状态。</summary>
public enum SyncToastKind
{
    /// <summary>点了同步、结果还没回来：只有一句「正在同步…」。</summary>
    Working,

    /// <summary>同步完成：报上传 / 下载各几条。</summary>
    Success,

    /// <summary>失败或取消：报原因。</summary>
    Error,
}

/// <summary>
/// 一条同步浮层要显示的内容。这里只说「显示什么」，动画与排布交给窗口层，
/// 视图模型不碰任何界面类型。
/// </summary>
public sealed record SyncToastInfo(
    SyncToastKind Kind,
    int Uploaded = 0,
    int Downloaded = 0,
    string? Extra = null,
    string? Message = null,
    bool CountsHidden = false)
{
    public static SyncToastInfo Working() => new(SyncToastKind.Working);

    public static SyncToastInfo Success(int uploaded, int downloaded, string? extra = null) =>
        new(SyncToastKind.Success, uploaded, downloaded, extra);

    /// <summary>
    /// 任务一条都没搬动，闹钟 / 便签也没动：全量快照同步下这是常态（两端本来就一致）。
    /// 不能画成「上传 0 条 / 下载 0 条」—— 那看起来像同步坏了。
    /// </summary>
    public static SyncToastInfo UpToDate(string? extra = null) =>
        new(SyncToastKind.Success, Extra: extra, Message: "已是最新", CountsHidden: true);

    /// <summary>
    /// 任务一条都没搬动，但闹钟或便签这一轮有变化（手机端改了开关 / 删了闹钟 / 编辑了便签）。
    ///
    /// 这种情况以前会掉进「有变化」那条路，画出「上传 0 条 / 下载 0 条」，
    /// 与用户报障时的画面一字不差 —— 明明同步成功了，看起来却像没做事。
    /// 任务的 0 条只说明任务通道没动，不能说成「上传 0 条」：两栏改成占位符，
    /// 变化挂在下面那行小字里（「闹钟 2 项变化」「便签 1 条更新」）。
    /// </summary>
    public static SyncToastInfo ChannelsOnly(string? extra = null) =>
        new(SyncToastKind.Success, Extra: extra, Message: "已同步", CountsHidden: true);

    public static SyncToastInfo Error(string message) => new(SyncToastKind.Error, Message: message);
}
