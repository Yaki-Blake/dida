package com.didalite.android

import android.database.DatabaseUtils

import android.content.ContentValues
import android.database.sqlite.SQLiteDatabase
import org.json.JSONArray
import org.json.JSONObject

/**
 * v2 同步协议的本地落地方法（Db 的扩展）。与 v1 的 applyServer 系列并存，互不干扰：
 *  - task / note / schedule_note 表已有 rev + dirty 列，直接按 version 落地；
 *  - alarm 表是 v1 精简结构（无 rev/dirty/deleted/updated_at），不改动它，
 *    完整实体与 rev 缓存在 meta 的 v2_alarm_cache 里，界面读的 alarm 表只留可见字段。
 *
 * 语义对齐 PC 端 LocalStore.V2.cs：服务端是唯一真相源，无条件用 version 写 rev；
 * 唯一保护是本地仍 dirty 的行不被 pull 覆盖（下一轮 push 成功后自然干净）。
 */

private const val V2_CURSOR = "v2.cursor"
private const val V2_BOOTSTRAPPED = "v2.bootstrapped"
private const val V2_ALARM_CACHE = "v2_alarm_cache"

fun Db.v2Cursor(): Long = getMeta(V2_CURSOR)?.toLongOrNull() ?: 0L
fun Db.setV2Cursor(cursor: Long) = setMeta(V2_CURSOR, cursor.toString())
val Db.v2Bootstrapped: Boolean get() = getMeta(V2_BOOTSTRAPPED) == "1"
fun Db.markV2Bootstrapped() = setMeta(V2_BOOTSTRAPPED, "1")

/** 首次接入 v2：以服务端权威库为准清本地同步数据。课表备注不随账号走，保留。 */
fun Db.resetForV2Bootstrap() {
    val db = writableDatabase
    db.beginTransaction()
    try {
        db.delete("task", null, null)
        db.delete("note", null, null)
        db.delete("alarm", null, null)
        db.execSQL(
            "DELETE FROM meta WHERE k IN ('cursor','note_cursor','v2.cursor','alarm_ops','v2_alarm_cache') " +
                "OR k LIKE 'rev_seq:%' OR k LIKE 'note_seq:%'"
        )
        db.setTransactionSuccessful()
    } finally {
        db.endTransaction()
    }
}

/** execSQL 后读 SQLite 的 changes()，判断条件 UPSERT 是否真的动了行。 */
private fun android.database.sqlite.SQLiteDatabase.lastChanges(): Long =
    DatabaseUtils.longForQuery(this, "SELECT changes()", null)

// ---------- push 回执落地：只有本地还停在发出时的版本才覆盖并清 dirty ----------

fun Db.applyPushResultTask(t: Task, sentUpdatedAt: Long): Boolean {
    val sql = """
        INSERT INTO task (id, title, note, location, start_at, due_at, remind_at, repeat_rule,
                          done, deleted, updated_at, rev, dirty, all_day)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, ?)
        ON CONFLICT(id) DO UPDATE SET
          title=excluded.title, note=excluded.note, location=excluded.location,
          start_at=excluded.start_at, due_at=excluded.due_at, remind_at=excluded.remind_at,
          repeat_rule=excluded.repeat_rule, done=excluded.done, deleted=excluded.deleted,
          updated_at=excluded.updated_at, rev=excluded.rev, dirty=0, all_day=excluded.all_day
        WHERE task.updated_at = ?
    """.trimIndent()
    writableDatabase.execSQL(sql, arrayOf(
        t.id, t.title, t.note, t.location, t.startAt, t.dueAt, t.remindAt, t.repeatRule,
        if (t.done) 1 else 0, if (t.deleted) 1 else 0, t.updatedAt, t.rev,
        if (t.allDay) 1 else 0, sentUpdatedAt,
    ))
    return writableDatabase.lastChanges() > 0
}

fun Db.applyPushResultNote(n: Note, sentUpdatedAt: Long): Boolean {
    val sql = """
        INSERT INTO note (id, title, body, pinned, deleted, updated_at, rev, dirty)
        VALUES (?, ?, ?, ?, ?, ?, ?, 0)
        ON CONFLICT(id) DO UPDATE SET
          title=excluded.title, body=excluded.body, pinned=excluded.pinned,
          deleted=excluded.deleted, updated_at=excluded.updated_at, rev=excluded.rev, dirty=0
        WHERE note.updated_at = ?
    """.trimIndent()
    writableDatabase.execSQL(sql, arrayOf(
        n.id, n.title, n.body, if (n.pinned) 1 else 0,
        if (n.deleted) 1 else 0, n.updatedAt, n.rev, sentUpdatedAt,
    ))
    return writableDatabase.lastChanges() > 0
}

// ---------- pull 落地：服务端 version 直接写 rev，本地 dirty 行不被覆盖 ----------

fun Db.applyPulledTask(t: Task): Boolean {
    val sql = """
        INSERT INTO task (id, title, note, location, start_at, due_at, remind_at, repeat_rule,
                          done, deleted, updated_at, rev, dirty, all_day)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, ?)
        ON CONFLICT(id) DO UPDATE SET
          title=excluded.title, note=excluded.note, location=excluded.location,
          start_at=excluded.start_at, due_at=excluded.due_at, remind_at=excluded.remind_at,
          repeat_rule=excluded.repeat_rule, done=excluded.done, deleted=excluded.deleted,
          updated_at=excluded.updated_at, rev=excluded.rev, dirty=0, all_day=excluded.all_day
        WHERE task.dirty = 0 AND excluded.rev >= task.rev
    """.trimIndent()
    writableDatabase.execSQL(sql, arrayOf(
        t.id, t.title, t.note, t.location, t.startAt, t.dueAt, t.remindAt, t.repeatRule,
        if (t.done) 1 else 0, if (t.deleted) 1 else 0, t.updatedAt, t.rev,
        if (t.allDay) 1 else 0,
    ))
    return writableDatabase.lastChanges() > 0
}

fun Db.applyPulledNote(n: Note): Boolean {
    val sql = """
        INSERT INTO note (id, title, body, pinned, deleted, updated_at, rev, dirty)
        VALUES (?, ?, ?, ?, ?, ?, ?, 0)
        ON CONFLICT(id) DO UPDATE SET
          title=excluded.title, body=excluded.body, pinned=excluded.pinned,
          deleted=excluded.deleted, updated_at=excluded.updated_at, rev=excluded.rev, dirty=0
        WHERE note.dirty = 0 AND excluded.rev >= note.rev
    """.trimIndent()
    writableDatabase.execSQL(sql, arrayOf(
        n.id, n.title, n.body, if (n.pinned) 1 else 0,
        if (n.deleted) 1 else 0, n.updatedAt, n.rev,
    ))
    return writableDatabase.lastChanges() > 0
}

fun Db.applyPulledScheduleNote(n: ScheduleNote): Boolean {
    val id = normalizeScheduleNoteIdV2(n.id) ?: return false
    val local = scheduleNote(id)
    // 服务端 v2 是唯一真相源：version 单调，低版本忽略（幂等）；备注表无 dirty 概念，用户改动即时落库
    if (local != null && n.rev < local.rev) return false
    if (n.deleted && n.body.isBlank() && local == null) return false
    writableDatabase.insertWithOnConflict(
        "schedule_note", null,
        ContentValues().apply {
            put("id", id)
            put("body", n.body)
            put("deleted", if (n.deleted) 1 else 0)
            put("updated_at", n.updatedAt)
            put("rev", n.rev)
        },
        SQLiteDatabase.CONFLICT_REPLACE
    )
    return true
}

private fun normalizeScheduleNoteIdV2(id: String): String? {
    val text = id.trim()
    return when {
        text.startsWith(ScheduleNote.LONG_PREFIX) ->
            ScheduleNote.longId(text.removePrefix(ScheduleNote.LONG_PREFIX))
        text.startsWith(ScheduleNote.ONCE_PREFIX) -> {
            val parts = text.removePrefix(ScheduleNote.ONCE_PREFIX).split('|')
            if (parts.size < 3) null
            else ScheduleNote.onceId(parts[0], parts[1].toIntOrNull() ?: 1, parts.drop(2).joinToString("|"))
        }
        else -> null
    }
}

// ---------- alarm 缓存：完整实体 + rev 存 meta，界面读的 alarm 表只更新可见字段 ----------

/** 缓存结构：{ id: { "rev":N, "entity":{...} } }。entity 是服务端 snake_case 全字段。 */
private fun alarmCache(db: Db): MutableMap<String, JSONObject> {
    val out = linkedMapOf<String, JSONObject>()
    val raw = db.getMeta(V2_ALARM_CACHE) ?: return out
    runCatching {
        val o = JSONObject(raw)
        o.keys().forEach { key -> out[key] = o.getJSONObject(key) }
    }
    return out
}

private fun saveAlarmCache(db: Db, cache: Map<String, JSONObject>) {
    val o = JSONObject()
    cache.forEach { (k, v) -> o.put(k, v) }
    db.setMeta(V2_ALARM_CACHE, o.toString())
}

/** 服务端 pull 来一条 alarm：更新缓存（含 rev），并把可见字段写进 alarm 表。 */
fun Db.applyPulledAlarm(entity: JSONObject, version: Long) {
    val wrapper = JSONObject().put("rev", version).put("entity", entity)
    val cache = alarmCache(this)
    cache[entity.optString("id")] = wrapper
    saveAlarmCache(this, cache)

    val id = entity.optString("id")
    val deleted = entity.optBoolean("deleted", false)
    if (deleted) {
        writableDatabase.delete("alarm", "id = ?", arrayOf(id))
    } else {
        writableDatabase.insertWithOnConflict(
            "alarm", null,
            ContentValues().apply {
                put("id", id)
                put("label", entity.optString("label"))
                put("hour", entity.optInt("hour", 7))
                put("minute", entity.optInt("minute", 0))
                put("repeat_rule", entity.optString("repeat_rule", "daily"))
                put("once_at", if (entity.has("once_at") && !entity.isNull("once_at")) entity.getLong("once_at") else null)
                put("enabled", if (entity.optBoolean("enabled", true)) 1 else 0)
            },
            SQLiteDatabase.CONFLICT_REPLACE
        )
    }
}

/** 某条 alarm 的基线版本（缓存里的 rev），push 时作 base_version。没有则 0。 */
fun Db.alarmBaseVersion(id: String): Long =
    alarmCache(this)[id]?.optLong("rev") ?: 0L

/** 取缓存里的完整实体（push 时在其上应用本地 enable/delete 改动）。 */
fun Db.alarmCachedEntity(id: String): JSONObject? = alarmCache(this)[id]?.optJSONObject("entity")

/** push 回执：只对齐缓存里的 rev（PC 是闹钟出处，本地内容不覆盖）。 */
fun Db.applyPushResultAlarm(id: String, version: Long) {
    val cache = alarmCache(this)
    val wrapper = cache[id]?.apply { put("rev", version) }
        ?: JSONObject().put("entity", JSONObject().put("id", id))
    wrapper.put("rev", version)
    cache[id] = wrapper
    saveAlarmCache(this, cache)
}