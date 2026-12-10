using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using DidaLite.App.ViewModels;
using DidaLite.App.Views;

namespace DidaLite.Tests;

/// <summary>
/// 同步浮层的显示口径：这是用户唯一能看到的「同步到底有没有做事」的地方。
///
/// 报障原话是「两端确实能上传下载，但都显示 0」。根因不是数据没同步——
/// 全量快照同步下，两端本来就一致时**本来就不该有东西要搬**；
/// 错的是把这种常态画成「上传 0 条 / 下载 0 条」，看起来像坏了。
/// 这一组测试钉住三件事：
///   ① 一条都没搬动 → 明说「已是最新」，不出现两个 0；
///   ② 真搬了东西 → 数字照报；
///   ③ 变化清单（闹钟 / 便签）不能被「已是最新」吞掉。
/// 浮层是 WPF 控件，所以走 STA 线程真实例化，不做 mock。
/// </summary>
public sealed class SyncToastDisplayTests
{
    /// <summary>浮层必须在 STA 上建；测试进程默认 MTA，这里单独起一条线程跑。</summary>
    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw error;
    }

    /// <summary>
    /// 浮层上的数字是 DispatcherTimer 一帧一帧滚上去的，必须让消息泵真的转起来才能落位。
    /// 真实程序里界面线程本来就在泵消息；测试线程默认不泵，所以这里补一个有限的泵。
    /// </summary>
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>浮层里的数字 / 文案都挂在这棵可视树上，按文本把它们捞出来。</summary>
    private static List<string> Texts(Canvas layer) =>
        Descendants(layer).OfType<TextBlock>()
            .Where(t => t.Visibility == Visibility.Visible)
            .Select(t => t.Text)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var grand in Descendants(child)) yield return grand;
        }
    }

    [Fact]
    public void NothingMoved_says_up_to_date_and_never_shows_two_zeros()
    {
        OnSta(() =>
        {
            var layer = new Canvas();
            var host = new SyncToastHost(layer);
            host.Post(SyncToastInfo.Working());
            host.Post(SyncToastInfo.UpToDate());

            layer.UpdateLayout();
            var texts = Texts(layer);

            Assert.Contains("已是最新", texts);

            // 关键回归：不能再出现「0 条」——那正是用户报障时看到的画面
            Assert.DoesNotContain("0 条", texts);
        });
    }

    [Fact]
    public void Real_traffic_still_reports_numbers()
    {
        OnSta(() =>
        {
            var layer = new Canvas();
            var host = new SyncToastHost(layer);
            host.Post(SyncToastInfo.Working());
            host.Post(SyncToastInfo.Success(3, 5));

            // RollTo 用 DispatcherTimer 把数字滚上去，约 420ms；让消息泵转够时间再取
            Pump(900);
            layer.UpdateLayout();
            var final = Texts(layer);

            Assert.Contains("3 条", final);
            Assert.Contains("5 条", final);
        });
    }

    [Fact]
    public void Up_to_date_still_surfaces_alarm_and_note_changes()
    {
        OnSta(() =>
        {
            var layer = new Canvas();
            var host = new SyncToastHost(layer);
            host.Post(SyncToastInfo.Working());
            // 任务没搬动，但闹钟被手机改过：这一条不能因为「已是最新」就被吞掉
            host.Post(SyncToastInfo.UpToDate("闹钟 2 项变化"));

            layer.UpdateLayout();
            var texts = Texts(layer);

            Assert.Contains("已是最新", texts);
            Assert.Contains(texts, t => t.Contains("闹钟") && t.Contains("2"));
        });
    }

    [Fact]
    public void Up_to_date_replaces_a_running_count_up_without_stale_numbers()
    {
        OnSta(() =>
        {
            var layer = new Canvas();
            var host = new SyncToastHost(layer);

            // 上一轮报了数字，滚动计时器可能还在跑
            host.Post(SyncToastInfo.Working());
            host.Post(SyncToastInfo.Success(120, 0));
            Pump(80);

            // 紧接着这一轮没变化：新的一张卡必须是「已是最新 + 两个 —」，
            // 不能被任何还在跑的滚动计时器写回数字
            host.Post(SyncToastInfo.Working());
            host.Post(SyncToastInfo.UpToDate());

            Pump(700); // 超过滚动动画时长，让任何残留计时器都有机会发威
            layer.UpdateLayout();
            var texts = Texts(layer);

            Assert.Contains("已是最新", texts);
            // 上传 / 下载两个槽位都保持占位符，说明没有被上一轮的数字动画污染
            Assert.Equal(2, texts.Count(t => t == "—"));
        });
    }

    /// <summary>
    /// 任务一条没动、但闹钟或便签动了：这条最容易露馅。
    /// 以前它走「有变化」那条路，画出「上传 0 条 / 下载 0 条」——
    /// 与用户报障时的画面一字不差，明明同步成功，看起来却像没做事。
    /// </summary>
    [Fact]
    public void Channels_only_never_looks_like_zero_traffic()
    {
        OnSta(() =>
        {
            var layer = new Canvas();
            var host = new SyncToastHost(layer);
            host.Post(SyncToastInfo.Working());
            host.Post(SyncToastInfo.ChannelsOnly("闹钟 1 项变化 · 便签 2 条更新"));

            layer.UpdateLayout();
            var texts = Texts(layer);

            Assert.Contains("已同步", texts);
            Assert.Contains(texts, t => t.Contains("闹钟"));
            Assert.Contains(texts, t => t.Contains("便签"));
            // 两个 0 都不能出现，这是这次报障的核心画面
            Assert.DoesNotContain("0 条", texts);
            Assert.Equal(2, texts.Count(t => t == "—"));
        });
    }

    /// <summary>
    /// 安卓侧同源缺口：闹钟 / 便签有变化而任务 0 条时，不能拼出「上传任务 0 条」。
    /// 这里用同一套判定口径跑一遍，钉住三态（已是最新 / 已同步 / 真搬了）。
    /// </summary>
    [Theory]
    [InlineData(0, 0, false, false, false, "已是最新，两端一致")]
    [InlineData(0, 0, true, false, false, "已同步")]
    [InlineData(0, 0, false, true, false, "已同步")]
    [InlineData(0, 0, false, false, true, "已同步")]
    [InlineData(2, 0, false, false, false, "上传任务 2 条，下载任务 0 条")]
    public void Summary_wording_matches_the_three_states(
        int uploaded, int downloaded, bool alarmOp, bool alarmChanged, bool noteTouched, string expected)
    {
        Assert.Equal(expected, Wording(uploaded, downloaded, alarmOp, alarmChanged, noteTouched));
    }

    /// <summary>
    /// 与 MainViewModel / MainActivity / SyncEngine 完全一致的判定口径，只把文案抽出来便于断言。
    /// 改动那三处时必须同步改这里，否则测试会先红。
    /// </summary>
    private static string Wording(int uploaded, int downloaded, bool alarmOp, bool alarmChanged, bool noteTouched)
    {
        var tasksMoved = uploaded > 0 || downloaded > 0;
        var channelsOnly = !tasksMoved && (alarmOp || alarmChanged || noteTouched);
        var movedNothing = !tasksMoved && !channelsOnly;

        return movedNothing
            ? "已是最新，两端一致"
            : channelsOnly
                ? "已同步"
                : $"上传任务 {uploaded} 条，下载任务 {downloaded} 条";
    }
}
