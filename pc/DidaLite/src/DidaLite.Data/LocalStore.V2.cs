using System.Globalization;
using DidaLite.Core.Models;
using Microsoft.Data.Sqlite;

namespace DidaLite.Data;

/// <summary>
/// v2 协议（服务端单调 version 权威）专用的本地落地方法。
/// 与 v1 的 ApplyServer（按 updated_at newer-wins）不同：v2 里服务端是唯一真相源，
/// 每条变更带单调递增的 version，客户端无条件接受服务端值并用它写 rev。
/// 唯一保护：本地仍 dirty 的行不被 pull 覆盖——它下一轮 push 会推上去，push 成功后自然变干净。
/// </summary>
public sealed partial class LocalStore
{
    private const string V2CursorKey = "v2.cursor";
    private const string V2BootstrappedKey = "v2.bootstrapped";

    public long GetV2Cursor() =>
        long.TryParse(GetMeta(V2CursorKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public void SetV2Cursor(long cursor) => SetMeta(V2CursorKey, cursor.ToString(CultureInfo.InvariantCulture));

    public bool V2Bootstrapped => GetMeta(V2BootstrappedKey) == "1";
    public void MarkV2Bootstrapped() => SetMeta(V2BootstrappedKey, "1");

    /// <summary>首次接入 v2：以服务端权威库为准，清空本地同步数据并把游标归零，随后全量拉取对齐。</summary>
    public void ResetForV2Bootstrap()
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM task; DELETE FROM note; DELETE FROM alarm;";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM meta WHERE k IN ('cursor','note_cursor','v2.cursor') OR k LIKE 'rev_seq:%' OR k LIKE 'note_seq:%'";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ---------------- push 回执落地：仅当本地仍是发出时的版本才覆盖并清 dirty ----------------

    public bool ApplyPushResultTask(TaskItem t, long sentUpdatedAt)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO task ({Columns}) VALUES ($id,$title,$note,$location,$start,$due,$remind,$rule,$done,$deleted,$updated,$rev,$dirty,$reminded,$allday)
            ON CONFLICT(id) DO UPDATE SET
              title=excluded.title, note=excluded.note, location=excluded.location,
              start_at=excluded.start_at, due_at=excluded.due_at, remind_at=excluded.remind_at,
              repeat_rule=excluded.repeat_rule, done=excluded.done, deleted=excluded.deleted,
              updated_at=excluded.updated_at, rev=excluded.rev, dirty=0,
              reminded_at=excluded.reminded_at, all_day=excluded.all_day
            WHERE task.updated_at = $sent;
            """;
        Bind(cmd, t, false);
        cmd.Parameters.AddWithValue("$sent", sentUpdatedAt);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool ApplyPushResultNote(NoteItem n, long sentUpdatedAt)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO note (id,title,body,pinned,deleted,updated_at,rev,dirty)
            VALUES ($id,$title,$body,$pinned,$deleted,$updated,$rev,0)
            ON CONFLICT(id) DO UPDATE SET
              title=excluded.title, body=excluded.body, pinned=excluded.pinned,
              deleted=excluded.deleted, updated_at=excluded.updated_at, rev=excluded.rev, dirty=0
            WHERE note.updated_at = $sent;
            """;
        BindNote(cmd, n);
        cmd.Parameters.AddWithValue("$sent", sentUpdatedAt);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>闹钟推送回执：PC 是闹钟出处，只对齐 rev 并清 dirty，不覆盖本地内容。</summary>
    public bool ApplyPushResultAlarm(string id, long rev, long sentUpdatedAt)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE alarm SET rev=$rev, dirty=0 WHERE id=$id AND updated_at=$sent;";
        cmd.Parameters.AddWithValue("$rev", rev);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$sent", sentUpdatedAt);
        return cmd.ExecuteNonQuery() > 0;
    }

    // ---------------- pull 落地：只覆盖非脏行，服务端 version 写 rev ----------------

    public bool ApplyPulledTask(TaskItem t)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO task ({Columns}) VALUES ($id,$title,$note,$location,$start,$due,$remind,$rule,$done,$deleted,$updated,$rev,$dirty,$reminded,$allday)
            ON CONFLICT(id) DO UPDATE SET
              title=excluded.title, note=excluded.note, location=excluded.location,
              start_at=excluded.start_at, due_at=excluded.due_at, remind_at=excluded.remind_at,
              repeat_rule=excluded.repeat_rule, done=excluded.done, deleted=excluded.deleted,
              updated_at=excluded.updated_at, rev=excluded.rev, dirty=0,
              reminded_at=excluded.reminded_at, all_day=excluded.all_day
            WHERE task.dirty = 0 AND excluded.rev >= task.rev;
            """;
        Bind(cmd, t, false);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool ApplyPulledNote(NoteItem n)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO note (id,title,body,pinned,deleted,updated_at,rev,dirty)
            VALUES ($id,$title,$body,$pinned,$deleted,$updated,$rev,0)
            ON CONFLICT(id) DO UPDATE SET
              title=excluded.title, body=excluded.body, pinned=excluded.pinned,
              deleted=excluded.deleted, updated_at=excluded.updated_at, rev=excluded.rev, dirty=0
            WHERE note.dirty = 0 AND excluded.rev >= note.rev;
            """;
        BindNote(cmd, n);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool ApplyPulledAlarm(AlarmItem a)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO alarm (id,label,hour,minute,repeat_rule,once_at,enabled,last_fired_at,deleted,updated_at,rev,dirty)
            VALUES ($id,$label,$hour,$minute,$rule,$once,$enabled,$fired,$deleted,$updated,$rev,0)
            ON CONFLICT(id) DO UPDATE SET
              label=excluded.label, hour=excluded.hour, minute=excluded.minute,
              repeat_rule=excluded.repeat_rule, once_at=excluded.once_at, enabled=excluded.enabled,
              last_fired_at=excluded.last_fired_at, deleted=excluded.deleted,
              updated_at=excluded.updated_at, rev=excluded.rev, dirty=0
            WHERE alarm.dirty = 0 AND excluded.rev >= alarm.rev;
            """;
        BindAlarm(cmd, a);
        return cmd.ExecuteNonQuery() > 0;
    }

    private static void BindNote(SqliteCommand cmd, NoteItem n)
    {
        cmd.Parameters.AddWithValue("$id", n.Id);
        cmd.Parameters.AddWithValue("$title", n.Title);
        cmd.Parameters.AddWithValue("$body", n.Body);
        cmd.Parameters.AddWithValue("$pinned", n.Pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$deleted", n.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$updated", n.UpdatedAt);
        cmd.Parameters.AddWithValue("$rev", n.Rev);
    }

    private static void BindAlarm(SqliteCommand cmd, AlarmItem a)
    {
        cmd.Parameters.AddWithValue("$id", a.Id);
        cmd.Parameters.AddWithValue("$label", a.Label);
        cmd.Parameters.AddWithValue("$hour", a.Hour);
        cmd.Parameters.AddWithValue("$minute", a.Minute);
        cmd.Parameters.AddWithValue("$rule", a.RepeatRule);
        cmd.Parameters.AddWithValue("$once", (object?)a.OnceAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$enabled", a.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$fired", (object?)a.LastFiredAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$deleted", a.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$updated", a.UpdatedAt);
        cmd.Parameters.AddWithValue("$rev", a.Rev);
    }
}