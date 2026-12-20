using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DidaLite.Data.Sync;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DidaLite.Tests;

/// <summary>
/// v2 同步三根支柱的确定性验证：服务器 seq 有序、base_version 三方合并、mutation_id 幂等。
/// 用真实 SQLite，建最小实体表 schema，SyncLogStore 负责建自己的 v2 表。
/// </summary>
public sealed class SyncLogStoreV2Tests : IDisposable
{
    private readonly string _dir;
    private readonly string _db;
    private readonly SyncLogStore _store;

    public SyncLogStoreV2Tests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"dida-v2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "dida.db");
        using var conn = new SqliteConnection($"Data Source={_db}");
        conn.Open();
        Exec(conn, @"CREATE TABLE task(user_id INTEGER NOT NULL,id TEXT NOT NULL,title TEXT,note TEXT,location TEXT,start_at INTEGER,due_at INTEGER,remind_at INTEGER,repeat_rule TEXT,done INTEGER,deleted INTEGER,updated_at INTEGER,rev INTEGER,all_day INTEGER,dirty INTEGER,PRIMARY KEY(user_id,id));");
        Exec(conn, @"CREATE TABLE note_sync(user_id INTEGER NOT NULL,id TEXT NOT NULL,title TEXT,body TEXT,pinned INTEGER,deleted INTEGER,updated_at INTEGER,rev INTEGER,PRIMARY KEY(user_id,id));");
        Exec(conn, @"CREATE TABLE alarm_sync(user_id INTEGER NOT NULL,id TEXT NOT NULL,label TEXT,hour INTEGER,minute INTEGER,repeat_rule TEXT,once_at INTEGER,enabled INTEGER,last_fired_at INTEGER,deleted INTEGER,updated_at INTEGER,rev INTEGER,PRIMARY KEY(user_id,id));");
        Exec(conn, @"CREATE TABLE schedule_note_sync(user_id INTEGER NOT NULL,id TEXT NOT NULL,body TEXT,deleted INTEGER,updated_at INTEGER,rev INTEGER,PRIMARY KEY(user_id,id));");
        _store = new SyncLogStore(_db);
        _store.InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
    }

    private static V2Mutation NewMut(string id, string entityId, long baseVer, string title)
    {
        var e = new JsonObject();
        e["id"] = entityId; e["title"] = title; e["done"] = false; e["deleted"] = false;
        e["updated_at"] = 1000L; e["rev"] = 0L; e["repeat_rule"] = "none"; e["all_day"] = false;
        return new V2Mutation { MutationId = id, EntityType = "task", EntityId = entityId, BaseVersion = baseVer, Op = "upsert", Entity = e };
    }

    [Fact]
    public async Task Push_assigns_monotonic_seq_and_pull_is_in_order()
    {
        var r1 = await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m1", "a", 0, "A1") } });
        var r2 = await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m2", "b", 0, "B1") } });
        Assert.Equal("accepted", r1.Results[0].Status);
        Assert.Equal(1, r1.Results[0].Version);
        Assert.Equal(1, r2.Results[0].Version); // version 是 per-entity：b 是新实体，也从 1 起
        Assert.True(r2.Cursor > r1.Cursor);

        var pull = await _store.PullAsync(1, 0, 500);
        Assert.Equal(2, pull.Changes.Count);
        Assert.True(pull.Changes[0].Seq < pull.Changes[1].Seq);
        Assert.Equal("a", pull.Changes[0].EntityId);
        Assert.Equal("b", pull.Changes[1].EntityId);
    }

    [Fact]
    public async Task Same_mutation_id_is_idempotent()
    {
        var mut = NewMut("same-id", "a", 0, "A1");
        var r1 = await _store.PushAsync(1, new V2PushRequest { Mutations = { mut } });
        var cursor1 = r1.Cursor;
        var r2 = await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("same-id", "a", 0, "DIFFERENT") } });
        Assert.Equal(cursor1, r2.Cursor); // 未新增日志
        var pull = await _store.PullAsync(1, 0, 500);
        Assert.Single(pull.Changes); // 只有一条
        Assert.Equal("A1", pull.Changes[0].Entity["title"]!.GetValue<string>()); // 内容未被第二次覆盖
    }

    [Fact]
    public async Task Stale_base_merges_three_ways_field_by_field()
    {
        await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m1", "a", 0, "A1") } }); // v1
        var serverEdit = NewMut("m2", "a", 1, "A-server"); // 服务器只改 title，note 保持基线（不存在）
        await _store.PushAsync(1, new V2PushRequest { Mutations = { serverEdit } }); // v2

        // 客户端基于 v1，改的是 note（不是 title）→ 应三方合并：title 取服务端，note 取客户端
        var clientEdit = NewMut("m3", "a", 1, "A1"); // title 仍是基线 A1（没改）
        clientEdit.Entity["note"] = "client-note";
        var r = await _store.PushAsync(1, new V2PushRequest { Mutations = { clientEdit } });

        var merged = r.Results[0];
        Assert.Equal("merged", merged.Status);
        Assert.Empty(merged.Conflicts);
        Assert.Equal("A-server", merged.Entity!["title"]!.GetValue<string>());
        Assert.Equal("client-note", merged.Entity["note"]!.GetValue<string>());
    }

    [Fact]
    public async Task Both_sides_edit_same_field_reports_conflict_server_wins()
    {
        await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m1", "a", 0, "A1") } });
        await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m2", "a", 1, "server-title") } });

        var clientEdit = NewMut("m3", "a", 1, "client-title"); // 双方都改 title，不同值
        var r = await _store.PushAsync(1, new V2PushRequest { Mutations = { clientEdit } });
        Assert.Equal("conflict", r.Results[0].Status);
        Assert.Contains("title", r.Results[0].Conflicts);
        Assert.Equal("server-title", r.Results[0].Entity!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ahead_base_triggers_reset()
    {
        var r = await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m1", "a", 99, "A1") } });
        Assert.Equal("reset", r.Results[0].Status);
        Assert.Equal("base_version_ahead_of_server", r.Results[0].Reason);
    }

    [Fact]
    public async Task Snapshot_returns_latest_version_per_entity()
    {
        await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m1", "a", 0, "v1") } });
        await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m2", "a", 1, "v2") } });
        await _store.PushAsync(1, new V2PushRequest { Mutations = { NewMut("m3", "b", 0, "B") } });
        var snap = await _store.SnapshotAsync(1);
        var tasks = snap.Items["task"];
        Assert.Equal(2, tasks.Count); // a、b 两条，不是三条历史
        var a = tasks.Single(x => x["id"]!.GetValue<string>() == "a");
        Assert.Equal("v2", a["title"]!.GetValue<string>()); // 最新一版
    }
}