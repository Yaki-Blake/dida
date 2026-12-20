using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DidaLite.Core.Models;
using Microsoft.Data.Sqlite;

namespace DidaLite.Data.Sync;

public sealed class SyncLogStore
{
    private readonly string _dbPath;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new FlexBoolConverter() },
    };

    /// <summary>兼容布尔字段：数据库 bootstrap 写入 0/1 数字，客户端可能传 true/false，统一收敛。</summary>
    private sealed class FlexBoolConverter : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.True: return true;
                case JsonTokenType.False: return false;
                case JsonTokenType.Number: return reader.GetInt64() != 0;
                case JsonTokenType.String: return bool.TryParse(reader.GetString(), out var b) && b;
                case JsonTokenType.Null: return false;
                default: return false;
            }
        }
        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
            => writer.WriteBooleanValue(value);
    }

    public SyncLogStore(string dbPath) => _dbPath = dbPath;

    public async Task InitializeAsync()
    {
        await using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();
        await ExecAsync(conn, "PRAGMA busy_timeout=30000;");
        await ExecAsync(conn, @"
CREATE TABLE IF NOT EXISTS sync_log (
    seq          INTEGER PRIMARY KEY AUTOINCREMENT,
    user_id      INTEGER NOT NULL,
    entity_type  TEXT    NOT NULL,
    entity_id    TEXT    NOT NULL,
    op           TEXT    NOT NULL,
    version      INTEGER NOT NULL,
    payload      TEXT    NOT NULL,
    mutation_id  TEXT    NOT NULL,
    occurred_at  INTEGER NOT NULL
);");
        await ExecAsync(conn, "CREATE INDEX IF NOT EXISTS ix_sync_log_user_seq ON sync_log(user_id, seq);");
        await ExecAsync(conn, "CREATE INDEX IF NOT EXISTS ix_sync_log_entity ON sync_log(user_id, entity_type, entity_id, version);");
        await ExecAsync(conn, @"
CREATE TABLE IF NOT EXISTS sync_mutation (
    user_id     INTEGER NOT NULL,
    mutation_id TEXT    NOT NULL,
    seq         INTEGER NOT NULL,
    response    TEXT    NOT NULL,
    PRIMARY KEY (user_id, mutation_id)
);");
        var logCount = await ScalarLongAsync(conn, "SELECT COUNT(*) FROM sync_log;");
        if (logCount == 0)
            await BootstrapAsync(conn);
    }
    private async Task BootstrapAsync(SqliteConnection conn)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await ExecAsync(conn, "BEGIN IMMEDIATE;");
        try
        {
            await BootstrapTableAsync(conn, "task", "task", now);
            await BootstrapTableAsync(conn, "note_sync", "note", now);
            await BootstrapTableAsync(conn, "alarm_sync", "alarm", now);
            await BootstrapTableAsync(conn, "schedule_note_sync", "schedule_note", now);
            await ExecAsync(conn, "COMMIT;");
        }
        catch
        {
            await ExecAsync(conn, "ROLLBACK;");
            throw;
        }
    }

    private async Task BootstrapTableAsync(SqliteConnection conn, string table, string entityType, long now)
    {
        // 同步子表由各 Local*Store 首次异步操作时才建；服务刚启动时可能还不存在，跳过即可
        if (!await TableExistsAsync(conn, table)) return;

        var rows = new List<(long uid, string json)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT * FROM {table};";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var obj = new JsonObject();
                for (int i = 0; i < r.FieldCount; i++)
                {
                    var name = r.GetName(i);
                    if (name == "user_id") continue;
                    if (await r.IsDBNullAsync(i)) { obj[name] = null; continue; }
                    obj[name] = ToJsonNode(r.GetValue(i));
                }
                var uid = r["user_id"] is DBNull ? 0L : Convert.ToInt64(r["user_id"]);
                rows.Add((uid, obj.ToJsonString(JsonOpts)));
            }
        }
        foreach (var (uid, json) in rows)
        {
            var idNode = JsonNode.Parse(json)?["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO sync_log
(user_id,entity_type,entity_id,op,version,payload,mutation_id,occurred_at)
VALUES ($u,$t,$id,'upsert',1,$p,$m,$a);";
            cmd.Parameters.AddWithValue("$u", uid);
            cmd.Parameters.AddWithValue("$t", entityType);
            cmd.Parameters.AddWithValue("$id", idNode);
            cmd.Parameters.AddWithValue("$p", json);
            cmd.Parameters.AddWithValue("$m", "bootstrap:" + entityType + ":" + idNode);
            cmd.Parameters.AddWithValue("$a", now);
            await cmd.ExecuteNonQueryAsync();
        }
    }
    public async Task<V2PushResponse> PushAsync(int userId, V2PushRequest req)
    {
        var results = new List<V2MutationResult>();
        await using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();
        await ExecAsync(conn, "PRAGMA busy_timeout=30000;");
        await ExecAsync(conn, "BEGIN IMMEDIATE;");
        try
        {
            foreach (var m in req.Mutations)
            {
                var cached = await ScalarStringAsync(conn,
                    "SELECT response FROM sync_mutation WHERE user_id=$u AND mutation_id=$m;",
                    ("$u", userId), ("$m", m.MutationId));
                if (cached is not null)
                {
                    var hit = JsonSerializer.Deserialize<V2MutationResult>(cached, JsonOpts) ?? new V2MutationResult();
                    results.Add(hit);
                    continue;
                }

                var head = await GetHeadVersionAsync(conn, userId, m.EntityType, m.EntityId);
                var result = new V2MutationResult { MutationId = m.MutationId };
                JsonObject? finalEntity = null;
                bool commit = false;

                if (m.BaseVersion > head)
                {
                    result.Status = "reset";
                    result.Version = head;
                    result.Reason = "base_version_ahead_of_server";
                }
                else if (m.BaseVersion < head && head > 0)
                {
                    var basePayload = await GetPayloadAsync(conn, userId, m.EntityType, m.EntityId, m.BaseVersion);
                    var serverPayload = await GetPayloadAsync(conn, userId, m.EntityType, m.EntityId, head);
                    var baseObj = basePayload is null ? null : JsonNode.Parse(basePayload) as JsonObject;
                    var serverObj = serverPayload is null ? new JsonObject() : (JsonNode.Parse(serverPayload) as JsonObject ?? new JsonObject());
                    var (merged, conflicts) = Merge3(baseObj, serverObj, m.Entity);
                    finalEntity = merged;
                    result.Status = conflicts.Count > 0 ? "conflict" : "merged";
                    result.Conflicts = conflicts;
                    result.Version = head + 1;
                    commit = true;
                }
                else
                {
                    finalEntity = (JsonObject)m.Entity.DeepClone();
                    result.Status = "accepted";
                    result.Version = head + 1;
                    commit = true;
                }

                long seq = await GetCursorAsync(conn, userId);
                if (commit && finalEntity is not null)
                {
                    var json = finalEntity.ToJsonString(JsonOpts);
                    var op = m.Op == "delete" ? "delete" : "upsert";
                    await using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = @"INSERT INTO sync_log
(user_id,entity_type,entity_id,op,version,payload,mutation_id,occurred_at)
VALUES ($u,$t,$id,$o,$v,$p,$m,$a); SELECT last_insert_rowid();";
                        cmd.Parameters.AddWithValue("$u", userId);
                        cmd.Parameters.AddWithValue("$t", m.EntityType);
                        cmd.Parameters.AddWithValue("$id", m.EntityId);
                        cmd.Parameters.AddWithValue("$o", op);
                        cmd.Parameters.AddWithValue("$v", result.Version);
                        cmd.Parameters.AddWithValue("$p", json);
                        cmd.Parameters.AddWithValue("$m", m.MutationId);
                        cmd.Parameters.AddWithValue("$a", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                        seq = Convert.ToInt64(await cmd.ExecuteScalarAsync() ?? seq);
                    }
                    await MaterializeAsync(conn, userId, m.EntityType, m.EntityId, finalEntity, op, result.Version);
                }

                result.Entity = finalEntity;
                var responseJson = JsonSerializer.Serialize(result, JsonOpts);
                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"INSERT OR REPLACE INTO sync_mutation(user_id,mutation_id,seq,response)
VALUES ($u,$m,$s,$r);";
                    cmd.Parameters.AddWithValue("$u", userId);
                    cmd.Parameters.AddWithValue("$m", m.MutationId);
                    cmd.Parameters.AddWithValue("$s", seq);
                    cmd.Parameters.AddWithValue("$r", responseJson);
                    await cmd.ExecuteNonQueryAsync();
                }
                results.Add(result);
            }
            await ExecAsync(conn, "COMMIT;");
        }
        catch
        {
            await ExecAsync(conn, "ROLLBACK;");
            throw;
        }

        var cursor = await GetCursorAsync(conn, userId);
        return new V2PushResponse
        {
            Results = results,
            Cursor = cursor,
            ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }
    public async Task<V2PullResponse> PullAsync(int userId, long cursor, int limit)
    {
        if (limit <= 0) limit = 500;
        if (limit > 2000) limit = 2000;
        await using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();
        var changes = new List<V2Change>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"SELECT seq,entity_type,entity_id,op,version,payload FROM sync_log
WHERE user_id=$u AND seq>$c ORDER BY seq LIMIT $l;";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$c", cursor);
            cmd.Parameters.AddWithValue("$l", limit);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                changes.Add(new V2Change
                {
                    Seq = r.GetInt64(0),
                    EntityType = r.GetString(1),
                    EntityId = r.GetString(2),
                    Op = r.GetString(3),
                    Version = r.GetInt64(4),
                    Entity = JsonNode.Parse(r.GetString(5)) as JsonObject ?? new JsonObject(),
                });
            }
        }
        var newCursor = changes.Count > 0 ? changes[^1].Seq : cursor;
        return new V2PullResponse
        {
            Changes = changes,
            Cursor = newCursor,
            HasMore = changes.Count >= limit,
            ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    public async Task<V2SnapshotResponse> SnapshotAsync(int userId)
    {
        await using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();
        var items = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"SELECT entity_type,payload FROM (
  SELECT entity_type,payload,ROW_NUMBER() OVER (PARTITION BY entity_type,entity_id ORDER BY version DESC) rn
  FROM sync_log WHERE user_id=$u
) WHERE rn=1;";
            cmd.Parameters.AddWithValue("$u", userId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var type = r.GetString(0);
                if (!items.TryGetValue(type, out var list)) { list = []; items[type] = list; }
                list.Add(JsonNode.Parse(r.GetString(1)) as JsonObject ?? new JsonObject());
            }
        }
        var cursor = await GetCursorAsync(conn, userId);
        return new V2SnapshotResponse
        {
            Items = items,
            Cursor = cursor,
            ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }
    private static async Task<long> GetHeadVersionAsync(SqliteConnection conn, int uid, string type, string id)
    {
        return await ScalarLongAsync(conn,
            "SELECT COALESCE(MAX(version),0) FROM sync_log WHERE user_id=$u AND entity_type=$t AND entity_id=$id;",
            ("$u", uid), ("$t", type), ("$id", id));
    }

    private static async Task<string?> GetPayloadAsync(SqliteConnection conn, int uid, string type, string id, long version)
    {
        return await ScalarStringAsync(conn,
            "SELECT payload FROM sync_log WHERE user_id=$u AND entity_type=$t AND entity_id=$id AND version=$v LIMIT 1;",
            ("$u", uid), ("$t", type), ("$id", id), ("$v", version));
    }

    private static async Task<long> GetCursorAsync(SqliteConnection conn, int uid)
    {
        return await ScalarLongAsync(conn, "SELECT COALESCE(MAX(seq),0) FROM sync_log WHERE user_id=$u;", ("$u", uid));
    }

    private static (JsonObject Result, List<string> Conflicts) Merge3(JsonObject? baseObj, JsonObject serverObj, JsonObject incomingObj)
    {
        var result = new JsonObject();
        var conflicts = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (baseObj is not null) foreach (var k in baseObj.Select(kv => kv.Key)) keys.Add(k);
        foreach (var k in serverObj.Select(kv => kv.Key)) keys.Add(k);
        foreach (var k in incomingObj.Select(kv => kv.Key)) keys.Add(k);

        foreach (var key in keys)
        {
            JsonNode? b = baseObj?[key];
            JsonNode? s = serverObj[key];
            JsonNode? i = incomingObj[key];
            bool bi = JsonNode.DeepEquals(b, i);
            bool si = JsonNode.DeepEquals(s, i);
            bool bs = JsonNode.DeepEquals(b, s);

            if (bi && si) result[key] = i?.DeepClone();
            else if (bi) result[key] = s?.DeepClone();
            else if (si) result[key] = i?.DeepClone();
            else if (bs) result[key] = i?.DeepClone();
            else { conflicts.Add(key); result[key] = s?.DeepClone(); }
        }
        return (result, conflicts);
    }

    private static JsonNode ToJsonNode(object val) => val switch
    {
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        long l => JsonValue.Create(l),
        int i => JsonValue.Create((long)i),
        short sh => JsonValue.Create((long)sh),
        byte by => JsonValue.Create((long)by),
        float f => JsonValue.Create((double)f),
        double d => JsonValue.Create(d),
        decimal m => JsonValue.Create((double)m),
        _ => JsonValue.Create(val.ToString()),
    };

    private static async Task<bool> TableExistsAsync(SqliteConnection conn, string table)
    {
        return await ScalarLongAsync(conn,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$t;", ("$t", table)) > 0;
    }

    private static async Task ExecAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(SqliteConnection conn, string sql, params (string, object)[] ps)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync() ?? 0L);
    }

    private static async Task<string?> ScalarStringAsync(SqliteConnection conn, string sql, params (string, object)[] ps)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var scalar = await cmd.ExecuteScalarAsync();
        return scalar is null || scalar is DBNull ? null : Convert.ToString(scalar);
    }
    private static async Task MaterializeAsync(SqliteConnection conn, int uid, string type, string id, JsonObject entity, string op, long version)
    {
        switch (type)
        {
            case "task":
            {
                var t = entity.Deserialize<TaskItem>(JsonOpts) ?? new TaskItem { Id = id };
                await using var c = conn.CreateCommand();
                c.CommandText = @"INSERT INTO task
(user_id,id,title,note,location,start_at,due_at,remind_at,repeat_rule,done,deleted,updated_at,rev,all_day,dirty)
VALUES ($u,$id,$title,$note,$loc,$start,$due,$remind,$repeat,$done,$del,$upd,$rev,$allday,0)
ON CONFLICT(user_id,id) DO UPDATE SET
title=excluded.title,note=excluded.note,location=excluded.location,start_at=excluded.start_at,
due_at=excluded.due_at,remind_at=excluded.remind_at,repeat_rule=excluded.repeat_rule,done=excluded.done,
deleted=excluded.deleted,updated_at=excluded.updated_at,rev=excluded.rev,all_day=excluded.all_day,dirty=0;";
                AddTaskParams(c, uid, t, version);
                await c.ExecuteNonQueryAsync();
                break;
            }
            case "note":
            {
                var n = entity.Deserialize<NoteItem>(JsonOpts) ?? new NoteItem { Id = id };
                await using var c = conn.CreateCommand();
                c.CommandText = @"INSERT INTO note_sync(user_id,id,title,body,pinned,deleted,updated_at,rev)
VALUES ($u,$id,$title,$body,$pinned,$del,$upd,$rev)
ON CONFLICT(user_id,id) DO UPDATE SET title=excluded.title,body=excluded.body,pinned=excluded.pinned,
deleted=excluded.deleted,updated_at=excluded.updated_at,rev=excluded.rev;";
                c.Parameters.AddWithValue("$u", uid); c.Parameters.AddWithValue("$id", n.Id);
                c.Parameters.AddWithValue("$title", n.Title ?? ""); c.Parameters.AddWithValue("$body", n.Body ?? "");
                c.Parameters.AddWithValue("$pinned", n.Pinned ? 1 : 0); c.Parameters.AddWithValue("$del", n.Deleted ? 1 : 0);
                c.Parameters.AddWithValue("$upd", n.UpdatedAt); c.Parameters.AddWithValue("$rev", version);
                await c.ExecuteNonQueryAsync();
                break;
            }
            case "alarm":
            {
                var a = entity.Deserialize<AlarmItem>(JsonOpts) ?? new AlarmItem { Id = id };
                await using var c = conn.CreateCommand();
                c.CommandText = @"INSERT INTO alarm_sync(user_id,id,label,hour,minute,repeat_rule,once_at,enabled,last_fired_at,deleted,updated_at,rev)
VALUES ($u,$id,$label,$hour,$minute,$repeat,$once,$enabled,$fired,$del,$upd,$rev)
ON CONFLICT(user_id,id) DO UPDATE SET label=excluded.label,hour=excluded.hour,minute=excluded.minute,
repeat_rule=excluded.repeat_rule,once_at=excluded.once_at,enabled=excluded.enabled,
last_fired_at=excluded.last_fired_at,deleted=excluded.deleted,updated_at=excluded.updated_at,rev=excluded.rev;";
                c.Parameters.AddWithValue("$u", uid); c.Parameters.AddWithValue("$id", a.Id);
                c.Parameters.AddWithValue("$label", a.Label ?? ""); c.Parameters.AddWithValue("$hour", a.Hour);
                c.Parameters.AddWithValue("$minute", a.Minute); c.Parameters.AddWithValue("$repeat", a.RepeatRule ?? "daily");
                c.Parameters.AddWithValue("$once", (object?)a.OnceAt ?? DBNull.Value);
                c.Parameters.AddWithValue("$enabled", a.Enabled ? 1 : 0);
                c.Parameters.AddWithValue("$fired", (object?)a.LastFiredAt ?? DBNull.Value);
                c.Parameters.AddWithValue("$del", a.Deleted ? 1 : 0); c.Parameters.AddWithValue("$upd", a.UpdatedAt);
                c.Parameters.AddWithValue("$rev", version);
                await c.ExecuteNonQueryAsync();
                break;
            }
            case "schedule_note":
            {
                var s = entity.Deserialize<ScheduleNoteItem>(JsonOpts) ?? new ScheduleNoteItem { Id = id };
                await using var c = conn.CreateCommand();
                c.CommandText = @"INSERT INTO schedule_note_sync(user_id,id,body,deleted,updated_at,rev)
VALUES ($u,$id,$body,$del,$upd,$rev)
ON CONFLICT(user_id,id) DO UPDATE SET body=excluded.body,deleted=excluded.deleted,
updated_at=excluded.updated_at,rev=excluded.rev;";
                c.Parameters.AddWithValue("$u", uid); c.Parameters.AddWithValue("$id", s.Id);
                c.Parameters.AddWithValue("$body", s.Body ?? ""); c.Parameters.AddWithValue("$del", s.Deleted ? 1 : 0);
                c.Parameters.AddWithValue("$upd", s.UpdatedAt); c.Parameters.AddWithValue("$rev", version);
                await c.ExecuteNonQueryAsync();
                break;
            }
        }
    }

    private static void AddTaskParams(SqliteCommand c, int uid, TaskItem t, long version)
    {
        c.Parameters.AddWithValue("$u", uid); c.Parameters.AddWithValue("$id", t.Id);
        c.Parameters.AddWithValue("$title", t.Title ?? ""); c.Parameters.AddWithValue("$note", (object?)t.Note ?? DBNull.Value);
        c.Parameters.AddWithValue("$loc", (object?)t.Location ?? DBNull.Value);
        c.Parameters.AddWithValue("$start", (object?)t.StartAt ?? DBNull.Value);
        c.Parameters.AddWithValue("$due", (object?)t.DueAt ?? DBNull.Value);
        c.Parameters.AddWithValue("$remind", (object?)t.RemindAt ?? DBNull.Value);
        c.Parameters.AddWithValue("$repeat", t.RepeatRule ?? "none");
        c.Parameters.AddWithValue("$done", t.Done ? 1 : 0); c.Parameters.AddWithValue("$del", t.Deleted ? 1 : 0);
        c.Parameters.AddWithValue("$upd", t.UpdatedAt); c.Parameters.AddWithValue("$rev", version);
        c.Parameters.AddWithValue("$allday", t.AllDay ? 1 : 0);
    }
}