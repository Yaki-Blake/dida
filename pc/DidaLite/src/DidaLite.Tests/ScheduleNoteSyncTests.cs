using System;
using System.IO;
using System.Linq;
using DidaLite.App.Services;
using DidaLite.Core.Models;
using DidaLite.Data.Sync;
using Xunit;

namespace DidaLite.Tests;

/// <summary>
/// 课表备注的同步面：键的语义、快照形态、服务端版本的落库规则。
/// 这一组是「两端备注对不上」那个 bug 的回归——键算错时下面几条全挂。
/// </summary>
public sealed class ScheduleNoteSyncTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;
    private readonly string _dbPath;
    private readonly ScheduleNoteStore _store;

    public ScheduleNoteSyncTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"dida-snote-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "schedule_notes.json");
        _dbPath = Path.Combine(_dir, "dida.db");
        _store = new ScheduleNoteStore(_path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // 清理失败不影响断言结果
        }
    }

    private static ScheduleEvent Event(string date, int slot, string name) => new()
    {
        Uid = $"uid-{date}-{slot}-{name}",
        Date = date,
        Weekday = 1,
        Slot = slot,
        Name = name,
        Room = "A101",
        Start = "08:30",
        End = "10:00",
    };

    // ---------------- 键的语义 ----------------

    [Fact]
    public void Ids_match_the_shared_contract()
    {
        // 这两个格式就是两端约定，改一个字符手机端就对不上了
        Assert.Equal("long:高等数学 I", ScheduleNoteItem.LongId("高等数学 I"));
        Assert.Equal("long:高等数学 I", ScheduleNoteItem.LongId("  高等数学 I  "));
        Assert.Equal("once:2026-09-14|1|高等数学 I",
            ScheduleNoteItem.OnceId("2026-09-14", 1, "高等数学 I"));
    }

    [Fact]
    public void Course_name_is_normalized_so_both_ends_compute_the_same_key()
    {
        // 手机端的课程名从教务 HTML 文本里切出来，可能带双空格或全角空格；
        // 不归一化的话，同一个课程会算出两个键，备注永远对不上。
        Assert.Equal("高等数学 I", ScheduleNoteItem.NormalizeCourse("  高等数学 I  "));
        Assert.Equal("高等数学 I", ScheduleNoteItem.NormalizeCourse("高等数学  I"));
        Assert.Equal("大学 英语 II", ScheduleNoteItem.NormalizeCourse("大学\u3000英语\u3000II"));

        // 两条不同来源的同一个课程，键必须相同
        Assert.Equal(
            ScheduleNoteStore.OnceKey("2026-09-14", 1, "高等数学 I"),
            ScheduleNoteStore.OnceKey("2026-09-14", 1, "  高等数学  I "));
    }

    [Fact]
    public void SetLong_and_GetLong_share_the_same_normalization()
    {
        // 用带空格的写法写、用干净的写法读（以及反过来），都要命中同一条
        _store.SetLong("  高等数学  I  ", "期末闭卷");

        Assert.Equal("期末闭卷", _store.GetLong("高等数学 I"));
        Assert.True(_store.HasLong("高等数学 I"));
        Assert.Single(_store.Snapshot());
    }

    [Fact]
    public void Once_key_uses_the_lecture_block_not_the_single_period()
    {
        // 第 1-2 节是同一块（slot 1），第 3-4 节是下一块（slot 2）
        var morning = Event("2026-09-14", 1, "高等数学 I");
        var later = Event("2026-09-14", 2, "高等数学 I");

        Assert.Equal("2026-09-14|1|高等数学 I", ScheduleNoteStore.OnceKey(morning));
        Assert.Equal("2026-09-14|2|高等数学 I", ScheduleNoteStore.OnceKey(later));
    }

    [Fact]
    public void Out_of_range_slot_is_clamped_so_one_lecture_has_one_key()
    {
        Assert.Equal(6, ScheduleNoteItem.NormalizeSlot(12));
        Assert.Equal(1, ScheduleNoteItem.NormalizeSlot(0));

        var odd = Event("2026-09-14", 12, "高等数学 I");
        var normal = Event("2026-09-14", 6, "高等数学 I");
        Assert.Equal(ScheduleNoteStore.OnceKey(normal), ScheduleNoteStore.OnceKey(odd));
    }

    // ---------------- 快照 ----------------

    [Fact]
    public void Snapshot_carries_both_layers_with_timestamps()
    {
        _store.SetLong("高等数学 I", "期末闭卷");
        _store.SetOnce(ScheduleNoteStore.OnceKey(Event("2026-09-14", 1, "高等数学 I")), "带计算器");

        var snapshot = _store.Snapshot();

        Assert.Equal(2, snapshot.Count);

        var longNote = snapshot.Single(n => n.Id == "long:高等数学 I");
        Assert.Equal("期末闭卷", longNote.Body);
        Assert.False(longNote.Deleted);
        Assert.True(longNote.UpdatedAt > 0);

        var once = snapshot.Single(n => n.Id == "once:2026-09-14|1|高等数学 I");
        Assert.Equal("带计算器", once.Body);
    }

    [Fact]
    public void Clearing_a_note_leaves_a_tombstone_in_the_snapshot()
    {
        _store.SetLong("羽毛球", "带球拍");
        _store.RemoveLong("羽毛球");

        var note = _store.Snapshot().Single(n => n.Id == "long:羽毛球");

        // 墓碑必须留在快照里，否则另一端「没收到」会当成「没改过」，删掉的会自己长回来
        Assert.True(note.Deleted);
        Assert.Equal(string.Empty, note.Body);
        Assert.Equal(0, _store.LongCount);
    }

    [Fact]
    public void Tombstone_is_not_rewritten_when_cleared_twice()
    {
        _store.SetLong("羽毛球", "带球拍");
        _store.RemoveLong("羽毛球");
        var first = _store.Snapshot().Single(n => n.Id == "long:羽毛球").UpdatedAt;

        System.Threading.Thread.Sleep(5);
        _store.RemoveLong("羽毛球");

        // 重复清空不该顶时间戳，否则每次关面板都推一轮改动
        Assert.Equal(first, _store.Snapshot().Single(n => n.Id == "long:羽毛球").UpdatedAt);
    }

    // ---------------- 落服务端版本 ----------------

    [Fact]
    public void Newer_server_note_overwrites_local()
    {
        _store.SetLong("高等数学 I", "本地旧内容");
        var local = _store.Snapshot().Single(n => n.Id == "long:高等数学 I");

        var changed = _store.ApplyServer(
        [
            new ScheduleNoteItem
            {
                Id = "long:高等数学 I",
                Body = "电脑端新内容",
                UpdatedAt = local.UpdatedAt + 1000,
                Rev = 9,
            },
        ]);

        Assert.Equal(1, changed);
        Assert.Equal("电脑端新内容", _store.GetLong("高等数学 I"));
        Assert.Equal(9, _store.Snapshot().Single(n => n.Id == "long:高等数学 I").Rev);
    }

    [Fact]
    public void Older_server_note_does_not_clobber_local()
    {
        _store.SetLong("高等数学 I", "本地新内容");
        var local = _store.Snapshot().Single(n => n.Id == "long:高等数学 I");

        var changed = _store.ApplyServer(
        [
            new ScheduleNoteItem
            {
                Id = "long:高等数学 I",
                Body = "云端旧内容",
                UpdatedAt = local.UpdatedAt - 1000,
                Rev = 3,
            },
        ]);

        Assert.Equal(0, changed);
        Assert.Equal("本地新内容", _store.GetLong("高等数学 I"));
    }

    [Fact]
    public void Same_timestamp_only_aligns_rev()
    {
        _store.SetLong("高等数学 I", "内容");
        var local = _store.Snapshot().Single(n => n.Id == "long:高等数学 I");

        var changed = _store.ApplyServer(
        [
            new ScheduleNoteItem
            {
                Id = "long:高等数学 I",
                Body = "内容",
                UpdatedAt = local.UpdatedAt,
                Rev = 42,
            },
        ]);

        Assert.Equal(0, changed);
        Assert.Equal(42, _store.Snapshot().Single(n => n.Id == "long:高等数学 I").Rev);
        Assert.Equal("内容", _store.GetLong("高等数学 I"));
    }

    [Fact]
    public void Server_tombstone_deletes_local_note()
    {
        _store.SetLong("羽毛球", "带球拍");
        var local = _store.Snapshot().Single(n => n.Id == "long:羽毛球");

        var changed = _store.ApplyServer(
        [
            new ScheduleNoteItem
            {
                Id = "long:羽毛球",
                Deleted = true,
                UpdatedAt = local.UpdatedAt + 1000,
                Rev = 5,
            },
        ]);

        Assert.Equal(1, changed);
        Assert.False(_store.HasLong("羽毛球"));
    }

    [Fact]
    public void Local_only_note_survives_a_round_trip()
    {
        _store.SetLong("还没推上去", "内容");

        // 服务端什么都没有：本地不能被当成"云端删了"
        _store.ApplyServer([]);

        Assert.Equal("内容", _store.GetLong("还没推上去"));
    }

    [Fact]
    public void Server_tombstone_for_unknown_note_is_ignored()
    {
        var changed = _store.ApplyServer(
        [
            new ScheduleNoteItem { Id = "long:从没写过的课", Deleted = true, UpdatedAt = 1000, Rev = 1 },
        ]);

        Assert.Equal(0, changed);
        Assert.Empty(_store.Snapshot());
    }

    // ---------------- 老文件兼容 ----------------

    [Fact]
    public void Legacy_plain_string_file_migrates_to_entries()
    {
        File.WriteAllText(_path, """
            {"version":2,"notes":{"高等数学 I":"期末闭卷"},"once":{"2026-09-14|1|高等数学 I":"带计算器"}}
            """, System.Text.Encoding.UTF8);

        var store = new ScheduleNoteStore(_path);

        Assert.Equal("期末闭卷", store.GetLong("高等数学 I"));
        Assert.Equal("带计算器", store.GetOnce("2026-09-14|1|高等数学 I"));

        // 老格式没有时间戳：拿文件写入时间顶上，这样首次同步能压过手机端更早的版本
        var snapshot = store.Snapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.All(snapshot, n => Assert.True(n.UpdatedAt > 0));
    }

    [Fact]
    public void Version_three_file_round_trips()
    {
        _store.SetLong("高等数学 I", "期末闭卷");
        _store.SetOnce("2026-09-14|1|高等数学 I", "带计算器");

        var reopened = new ScheduleNoteStore(_path);

        Assert.Equal("期末闭卷", reopened.GetLong("高等数学 I"));
        Assert.Equal("带计算器", reopened.GetOnce("2026-09-14|1|高等数学 I"));
        Assert.Equal(_store.Snapshot().Count, reopened.Snapshot().Count);
    }

    [Fact]
    public void Notes_are_never_cleared_as_a_side_effect_of_syncing()
    {
        _store.SetLong("高等数学 I", "内容");
        _store.SetOnce("2026-09-14|1|高等数学 I", "单次");

        // 一轮空同步（服务端什么都没回）不能动本地内容
        _store.ApplyServer([]);

        Assert.Equal("内容", _store.GetLong("高等数学 I"));
        Assert.Equal("单次", _store.GetOnce("2026-09-14|1|高等数学 I"));
        Assert.Equal(2, _store.Snapshot().Count);

        // 换账号也不清：课表本身不跟账号走，备注是用户手写的内容
        Assert.Equal(2, new ScheduleNoteStore(_path).Snapshot().Count);
    }

    [Fact]
    public void Clearing_a_note_that_never_existed_leaves_no_tombstone()
    {
        // 点一次「清空」不该在快照里塞一条空壳，否则服务器会越积越多
        _store.RemoveLong("从没写过的课");

        Assert.Empty(_store.Snapshot());
    }

    [Fact]
    public void Once_get_and_set_agree_on_the_normalized_key()
    {
        // 老调用方可能拿带空白的键来读写，两个方向都得归一到同一个键
        _store.SetOnce("2026-09-14|1|  高等数学  I ", "带计算器");

        Assert.Equal("带计算器", _store.GetOnce("2026-09-14|1|高等数学 I"));
        Assert.Equal("带计算器", _store.GetOnce(ScheduleNoteStore.OnceKey("2026-09-14", 1, "高等数学 I")));
        Assert.Single(_store.Snapshot());
    }

    // ---------------- 与服务器实现串起来 ----------------

    [Fact]
    public async System.Threading.Tasks.Task Server_accepts_snapshot_and_echoes_rev()
    {
        var server = new LocalScheduleNoteStore(_dbPath);
        _store.SetLong("高等数学 I", "期末闭卷");

        var apply = await server.ApplyAsync(0, _store.Snapshot());
        Assert.Single(apply.Accepted);
        Assert.True(apply.Accepted[0].Rev > 0);

        // 同内容再推一轮：不分配新 rev，幂等
        var again = await server.ApplyAsync(0, _store.Snapshot());
        Assert.Equal(apply.Accepted[0].Rev, again.Accepted[0].Rev);

        var echoed = await server.GetAllAsync(0);
        Assert.Single(echoed);
        Assert.Equal("期末闭卷", echoed[0].Body);
    }

    [Fact]
    public async System.Threading.Tasks.Task Server_rejects_stale_write_and_bumps_rev_for_echo()
    {
        var server = new LocalScheduleNoteStore(_dbPath);

        await server.ApplyAsync(0,
        [
            new ScheduleNoteItem { Id = "long:高等数学 I", Body = "云端新", UpdatedAt = 2000 },
        ]);

        var stale = await server.ApplyAsync(0,
        [
            new ScheduleNoteItem { Id = "long:高等数学 I", Body = "本地旧", UpdatedAt = 1000 },
        ]);

        // 被压过的旧版本不写库、也不进 Accepted（内容没被接受）；
        // 但它会被顶一个新 rev，让游标往前走，客户端拿全量快照时必然覆盖到本地。
        Assert.Empty(stale.Accepted);

        var stored = await server.GetAllAsync(0);
        Assert.Equal("云端新", stored.Single().Body);
        Assert.True(stored.Single().Rev > 1, "被压过的那条也该被顶一个新 rev");
    }
}
