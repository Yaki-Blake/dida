using DidaLite.Core.Models;
using Microsoft.Data.Sqlite;

namespace DidaLite.Data.Sync;

/// <summary>
/// 同步服务端的课表备注库。表名 <c>schedule_note_sync</c>，避开桌面端的本地表与 <c>note_sync</c>。
///
/// 与 <see cref="LocalNoteStore"/> 同构：逐条增量 + 墓碑 + 时间戳裁决，
/// 发号器与游标独立（meta 键 <c>snote_seq:{uid}</c>），备注的改动不会推高便签或任务的 rev。
/// 键的语义由客户端给定，服务端不解析。
/// </summary>
public sealed class LocalScheduleNoteStore : IScheduleNoteStore
{
    private const string Columns = "id, body, deleted, updated_at, rev";

    private readonly string _connectionString;
    private Task? _schema;

    public LocalScheduleNoteStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 30,
        }.ToString();
    }

    public Task InitializeAsync() => EnsureAsync();

    private async Task EnsureAsync()
    {
        if (_schema is null) _schema = CreateSchemaAsync();
        try { await _schema; }
        catch { _schema = null; throw; }
    }

    private async Task CreateSchemaAsync()
    {
        await using var conn = await OpenAsync(default);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS schedule_note_sync (
              id          TEXT    NOT NULL,
              user_id     INTEGER NOT NULL DEFAULT 0,
              body        TEXT    NOT NULL DEFAULT '',
              deleted     INTEGER NOT NULL DEFAULT 0,
              updated_at  INTEGER NOT NULL,
              rev         INTEGER NOT NULL DEFAULT 0,
              PRIMARY KEY (user_id, id)
            );
            CREATE INDEX IF NOT EXISTS idx_schedule_note_sync_user_rev ON schedule_note_sync(user_id, rev);
            -- 发号器存在 meta 里；单独跑这个库（测试 / 只开这一张表）时也得能建出来
            CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT NOT NULL);
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>读取该账号全部备注快照（含墓碑），不看 rev。全量同步用。</summary>
    public async Task<IReadOnlyList<ScheduleNoteItem>> GetAllAsync(int userId, CancellationToken ct = default)
    {
        await EnsureAsync();
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM schedule_note_sync WHERE user_id = @uid ORDER BY rev";
        cmd.Parameters.AddWithValue("@uid", userId);
        var rows = new List<ScheduleNoteItem>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        return rows;
    }

    public async Task<long> GetMaxRevAsync(int userId, CancellationToken ct = default)
    {
        await EnsureAsync();
        await using var conn = await OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(rev), 0) FROM schedule_note_sync WHERE user_id = @uid";
        cmd.Parameters.AddWithValue("@uid", userId);

        var max = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        return Math.Max(max, await ReadSeqAsync(conn, null, userId, ct));
    }

    /// <summary>
    /// 写入该用户的一批备注改动，整批一个事务。
    /// 裁决规则与任务 / 便签一致：updated_at 更晚者胜，时间相等接受（全量快照的幂等回写）。
    /// 被服务端版本压过的那条**故意换一个新 rev**，让它在同一轮响应里回传，
    /// 客户端立刻被纠正成本地不再 dirty，不会出现「每轮都推、每轮都输」的死循环。
    /// </summary>
    public async Task<ApplyResult> ApplyAsync(int userId, IEnumerable<ScheduleNoteItem> changes, CancellationToken ct = default)
    {
        await EnsureAsync();
        var pending = changes as IList<ScheduleNoteItem> ?? changes.ToList();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ApplyOnceAsync(userId, pending, ct);
            }
            catch (SqliteException ex) when (attempt == 0 && IsBusy(ex))
            {
                await Task.Delay(150, ct);
            }
        }
    }

    private async Task<ApplyResult> ApplyOnceAsync(int userId, IList<ScheduleNoteItem> changes, CancellationToken ct)
    {
        var result = new ApplyResult();

        await using var conn = await OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        var seq = await ReadSeqAsync(conn, tx, userId, ct);
        var existing = await LoadUserNotesAsync(conn, tx, userId, ct);

        foreach (var change in changes)
        {
            existing.TryGetValue(change.Id, out var server);

            if (server is not null && !Wins(change, server))
            {
                seq++;
                await TouchRevAsync(conn, tx, userId, change.Id, seq, ct);
                continue;
            }

            // 全量快照里没变的条目：不分配新 rev、不计入上传，仍回传现有 rev 供客户端清脏。
            if (server is not null && HasSameContent(change, server))
            {
                change.Rev = server.Rev;
                existing[change.Id] = change;
                result.Accepted.Add(new AcceptedChange(change.Id, server.Rev));
                continue;
            }

            seq++;
            change.Rev = seq;
            await UpsertAsync(conn, tx, userId, change, ct);
            existing[change.Id] = change;
            result.Accepted.Add(new AcceptedChange(change.Id, seq));
        }

        await WriteSeqAsync(conn, tx, userId, seq, ct);
        await tx.CommitAsync(ct);

        result.MaxRev = seq;
        return result;
    }

    /// <summary>与任务 / 便签一致的裁决：纯修改时间 newer-wins，删除也是普通修改。</summary>
    private static bool Wins(ScheduleNoteItem incoming, ScheduleNoteItem server) =>
        incoming.UpdatedAt >= server.UpdatedAt;

    private static bool HasSameContent(ScheduleNoteItem a, ScheduleNoteItem b) =>
        a.UpdatedAt == b.UpdatedAt &&
        a.Body == b.Body &&
        a.Deleted == b.Deleted;

    private static bool IsBusy(SqliteException ex) =>
        ex.SqliteErrorCode is 5 or 6 || ex.Message.Contains("locked", StringComparison.OrdinalIgnoreCase);

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 10000;";
        await pragma.ExecuteNonQueryAsync(ct);
        return conn;
    }

    private static async Task<Dictionary<string, ScheduleNoteItem>> LoadUserNotesAsync(
        SqliteConnection conn, SqliteTransaction tx, int userId, CancellationToken ct)
    {
        var map = new Dictionary<string, ScheduleNoteItem>(StringComparer.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {Columns} FROM schedule_note_sync WHERE user_id = @uid";
        cmd.Parameters.AddWithValue("@uid", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var item = Read(reader);
            map[item.Id] = item;
        }
        return map;
    }

    private static async Task UpsertAsync(
        SqliteConnection conn, SqliteTransaction tx, int userId, ScheduleNoteItem n, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO schedule_note_sync (id, user_id, body, deleted, updated_at, rev)
            VALUES (@id, @uid, @body, @deleted, @updatedAt, @rev)
            ON CONFLICT(user_id, id) DO UPDATE SET
                body = excluded.body, deleted = excluded.deleted,
                updated_at = excluded.updated_at, rev = excluded.rev
            """;
        cmd.Parameters.AddWithValue("@id", n.Id);
        cmd.Parameters.AddWithValue("@uid", userId);
        cmd.Parameters.AddWithValue("@body", n.Body);
        cmd.Parameters.AddWithValue("@deleted", n.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("@updatedAt", n.UpdatedAt);
        cmd.Parameters.AddWithValue("@rev", n.Rev);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task TouchRevAsync(
        SqliteConnection conn, SqliteTransaction tx, int userId, string id, long rev, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE schedule_note_sync SET rev = @rev WHERE user_id = @uid AND id = @id";
        cmd.Parameters.AddWithValue("@rev", rev);
        cmd.Parameters.AddWithValue("@uid", userId);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> ReadSeqAsync(
        SqliteConnection conn, SqliteTransaction? tx, int userId, CancellationToken ct)
    {
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT v FROM meta WHERE k = @k";
            cmd.Parameters.AddWithValue("@k", SeqKey(userId));

            var value = await cmd.ExecuteScalarAsync(ct);
            return value is null or DBNull ? 0 : Convert.ToInt64(value);
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    private static async Task WriteSeqAsync(
        SqliteConnection conn, SqliteTransaction tx, int userId, long seq, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO meta (k, v) VALUES (@k, @v)
            ON CONFLICT(k) DO UPDATE SET v = excluded.v
            """;
        cmd.Parameters.AddWithValue("@k", SeqKey(userId));
        cmd.Parameters.AddWithValue("@v", seq.ToString());

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string SeqKey(int userId) => $"snote_seq:{userId}";

    private static ScheduleNoteItem Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Body = r.IsDBNull(1) ? string.Empty : r.GetString(1),
        Deleted = r.GetInt64(2) != 0,
        UpdatedAt = r.GetInt64(3),
        Rev = r.GetInt64(4),
    };
}
