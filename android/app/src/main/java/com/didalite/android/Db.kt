package com.didalite.android

import android.content.ContentValues
import android.content.Context
import android.database.Cursor
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import org.json.JSONArray

/** 手机端本地库：结构对齐开发计划书 3.2，每端一份完整副本，断网也能看。 */
class Db(context: Context) : SQLiteOpenHelper(context.applicationContext, "dida.db", null, 5) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS task (
              id          TEXT PRIMARY KEY,
              title       TEXT NOT NULL,
              note        TEXT,
              location    TEXT,
              start_at    INTEGER,
              due_at      INTEGER,
              all_day     INTEGER NOT NULL DEFAULT 0,
              remind_at   INTEGER,
              repeat_rule TEXT NOT NULL DEFAULT 'none',
              done        INTEGER NOT NULL DEFAULT 0,
              deleted     INTEGER NOT NULL DEFAULT 0,
              updated_at  INTEGER NOT NULL,
              rev         INTEGER NOT NULL DEFAULT 0,
              dirty       INTEGER NOT NULL DEFAULT 0,
              reminded_at INTEGER
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS idx_task_rev ON task(rev)")
        db.execSQL("CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT NOT NULL)")
        createCalendarLink(db)
        createAlarm(db)
        createNote(db)
        createScheduleNote(db)
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        createCalendarLink(db)
        createAlarm(db)
        createNote(db)
        createScheduleNote(db)
        migrateLegacyScheduleNotes(db)
    }

    /**
     * 课表备注：手机与电脑共享，独立 rev 空间。
     * id 是「long:课程名」或「once:日期|节次段|课程名」，语义由两端约定，服务端不解析。
     */
    private fun createScheduleNote(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS schedule_note (
              id          TEXT PRIMARY KEY,
              body        TEXT NOT NULL DEFAULT '',
              deleted     INTEGER NOT NULL DEFAULT 0,
              updated_at  INTEGER NOT NULL,
              rev         INTEGER NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS idx_schedule_note_rev ON schedule_note(rev)")
    }

    /**
     * 老版本把课表备注塞在 meta 的两张 JSON 表里，升到这一版时搬进 schedule_note 表。
     *  - 长期备注旧键「天|节次|课程」→ 按课程名合并（同一门课多天各存一份时保留先写入的那份）；
     *  - 单次备注旧键「周次|星期|节次|课程」→ 用学期起始日换算出日期，完整保留。
     *
     * 只搬一次：搬完删掉旧键，避免下次升级重复搬、覆盖用户在新版里改过的内容。
     */
    private fun migrateLegacyScheduleNotes(db: SQLiteDatabase) {
        val now = System.currentTimeMillis()

        fun migrate(key: String, toId: (String) -> String) {
            val raw = db.rawQuery("SELECT v FROM meta WHERE k = ?", arrayOf(key)).use { c ->
                if (c.moveToFirst()) c.getString(0) else null
            }
            if (raw.isNullOrBlank()) return
            runCatching {
                val obj = org.json.JSONObject(raw)
                obj.keys().forEach { oldKey ->
                    val id = toId(oldKey)
                    val body = obj.optString(oldKey).trim()
                    if (id.isEmpty() || body.isEmpty()) return@forEach
                    db.execSQL(
                        "INSERT OR IGNORE INTO schedule_note (id, body, deleted, updated_at, rev) " +
                            "VALUES (?, ?, 0, ?, 0)",
                        arrayOf(id, body, now)
                    )
                }
            }
        }

        migrate("schedule_note_long") { key ->
            // 旧键是「天|节次|课程」，课程名在最后一段
            ScheduleNote.longId(key.substringAfterLast('|').trim())
        }
        migrate("schedule_note_once") { key -> ScheduleNote.onceIdFromLegacy(key) }

        db.execSQL("DELETE FROM meta WHERE k IN ('schedule_note_long', 'schedule_note_once')")
    }

    /** 便签：手机与电脑共享，独立 rev 空间，游标用 note_cursor。 */
    private fun createNote(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS note (
              id          TEXT PRIMARY KEY,
              title       TEXT NOT NULL DEFAULT '',
              body        TEXT NOT NULL DEFAULT '',
              pinned      INTEGER NOT NULL DEFAULT 0,
              deleted     INTEGER NOT NULL DEFAULT 0,
              updated_at  INTEGER NOT NULL,
              rev         INTEGER NOT NULL DEFAULT 0,
              dirty       INTEGER NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS idx_note_rev ON note(rev)")
    }

    /** 独立闹钟：只从电脑端「闹钟」页同步过来，手机端只读，不与任务混在一起。 */
    private fun createAlarm(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS alarm (
              id          TEXT PRIMARY KEY,
              label       TEXT,
              hour        INTEGER NOT NULL,
              minute      INTEGER NOT NULL,
              repeat_rule TEXT NOT NULL DEFAULT 'daily',
              once_at     INTEGER,
              enabled     INTEGER NOT NULL DEFAULT 1
            )
            """.trimIndent()
        )
    }

    /** 任务与系统日历事件的对应关系：只在「单向写日历」这一侧使用。 */
    private fun createCalendarLink(db: SQLiteDatabase) {
        db.execSQL(
            "CREATE TABLE IF NOT EXISTS calendar_link (" +
                "task_id TEXT PRIMARY KEY, event_id INTEGER NOT NULL)"
        )
    }

    /** 列表展示用：未删除的，按锚点时间升序。 */
    fun all(): List<Task> = readableDatabase.query(
        "task", null, "deleted = 0", null, null, null,
        "COALESCE(start_at, due_at, 9223372036854775807) ASC"
    ).use { c -> buildList<Task> { while (c.moveToNext()) add(c.toTask()) } }

    /** 待上传的本地改动（增量模式保留备用）。 */
    fun dirty(): List<Task> = readableDatabase.query(
        "task", null, "dirty = 1", null, null, null, "updated_at ASC"
    ).use { c -> buildList<Task> { while (c.moveToNext()) add(c.toTask()) } }

    /** 全量快照：本地整份日历，含墓碑。每次同步都整份上传，杜绝增量漏传。 */
    fun allIncludingDeleted(): List<Task> = readableDatabase.query(
        "task", null, null, null, null, null, "updated_at ASC"
    ).use { c -> buildList<Task> { while (c.moveToNext()) add(c.toTask()) } }

    fun find(id: String): Task? = readableDatabase
        .query("task", null, "id = ?", arrayOf(id), null, null, null)
        .use { c -> if (c.moveToFirst()) c.toTask() else null }

    /** 本地写入：日历导入、本地编辑都走这里，标记待上传。 */
    fun saveLocal(task: Task) = writableDatabase.insertWithOnConflict(
        "task", null, task.toValues(dirty = true), SQLiteDatabase.CONFLICT_REPLACE
    )

    /**
     * 落服务端版本，与电脑端 / 服务端同一套裁决：唯一规则是修改时间更新者胜（newer-wins）。
     * 删除只是带 deleted=1 的普通修改，同样按 updated_at 裁决；时间相等不动，保证幂等。
     * 用带 WHERE 的 UPSERT 一次落库，条件不满足时保持本地原样。
     */
    fun applyServer(task: Task) {
        val sql = """
            INSERT INTO task (id, title, note, location, start_at, due_at, remind_at, repeat_rule,
                              done, deleted, updated_at, rev, dirty, all_day)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, ?)
            ON CONFLICT(id) DO UPDATE SET
              title = excluded.title, note = excluded.note, location = excluded.location,
              start_at = excluded.start_at, due_at = excluded.due_at, remind_at = excluded.remind_at,
              repeat_rule = excluded.repeat_rule, done = excluded.done, deleted = excluded.deleted,
              updated_at = excluded.updated_at, rev = excluded.rev, dirty = 0, all_day = excluded.all_day
            WHERE excluded.updated_at > task.updated_at
        """.trimIndent()
        writableDatabase.execSQL(sql, arrayOf(
            task.id, task.title, task.note, task.location,
            task.startAt, task.dueAt, task.remindAt, task.repeatRule,
            if (task.done) 1 else 0, if (task.deleted) 1 else 0,
            task.updatedAt, task.rev, if (task.allDay) 1 else 0,
        ))
    }

    /**
     * 任务打墓碑：标删除 + 标待上传 + 刷新修改时间。
     * rev 留着不动，等服务端裁决后发新的号回来。返回有没有真的删掉。
     */
    fun tombstone(id: String, now: Long): Boolean {
        val task = find(id) ?: return false
        if (task.deleted) return false
        writableDatabase.execSQL(
            "UPDATE task SET deleted = 1, dirty = 1, updated_at = ? WHERE id = ?",
            arrayOf(now, id)
        )
        return true
    }

    /** accepted 之后清 dirty，但只有推送期间本地没再改过（updated_at 未变）才清。 */
    fun markSynced(id: String, rev: Long, sentUpdatedAt: Long?) {
        if (sentUpdatedAt == null) return
        writableDatabase.execSQL(
            "UPDATE task SET rev = ?, dirty = 0 WHERE id = ? AND updated_at = ?",
            arrayOf(rev, id, sentUpdatedAt)
        )
    }

    /** 闹钟列表：电脑端是唯一来源，按「时:分」排序。 */
    fun alarms(): List<Alarm> = readableDatabase
        .query("alarm", null, null, null, null, null, "hour, minute")
        .use { c ->
            buildList {
                while (c.moveToNext()) add(
                    Alarm(
                        id = c.getString(c.getColumnIndexOrThrow("id")),
                        label = c.getStringOrNull("label") ?: "",
                        hour = c.getInt(c.getColumnIndexOrThrow("hour")),
                        minute = c.getInt(c.getColumnIndexOrThrow("minute")),
                        repeatRule = c.getStringOrNull("repeat_rule") ?: "daily",
                        onceAt = c.getLongOrNull("once_at"),
                        enabled = c.getInt(c.getColumnIndexOrThrow("enabled")) != 0,
                    )
                )
            }
        }

    /** 整批替换：闹钟以电脑端为准，删掉电脑上已删除的，更新改过的。 */
    fun replaceAlarms(items: List<Alarm>) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.delete("alarm", null, null)
            items.forEach { alarm ->
                db.insertWithOnConflict(
                    "alarm", null,
                    ContentValues().apply {
                        put("id", alarm.id)
                        put("label", alarm.label)
                        put("hour", alarm.hour)
                        put("minute", alarm.minute)
                        put("repeat_rule", alarm.repeatRule)
                        put("once_at", alarm.onceAt)
                        put("enabled", if (alarm.enabled) 1 else 0)
                    },
                    SQLiteDatabase.CONFLICT_REPLACE
                )
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    /** 手机端停用 / 启用一条闹钟：先改本地，改动攒着等下次同步带给电脑端。 */
    fun setAlarmEnabled(id: String, enabled: Boolean) {
        writableDatabase.execSQL(
            "UPDATE alarm SET enabled = ? WHERE id = ?",
            arrayOf(if (enabled) 1 else 0, id)
        )
        addAlarmOp(AlarmOp(id, enabled = enabled))
    }

    /** 手机端删除：本机列表立刻消失，下次同步让电脑端也删掉。 */
    fun deleteAlarm(id: String) = deleteAlarms(listOf(id))

    /** 批量删除：逐条改本地表，改动攒着等下次同步。 */
    fun deleteAlarms(ids: List<String>) {
        if (ids.isEmpty()) return
        val db = writableDatabase
        db.beginTransaction()
        try {
            ids.forEach { id ->
                db.delete("alarm", "id = ?", arrayOf(id))
                addAlarmOp(AlarmOp(id, deleted = true))
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    /** 还没上报的闹钟改动。 */
    fun alarmOps(): List<AlarmOp> {
        val raw = getMeta("alarm_ops") ?: return emptyList()
        return runCatching {
            val array = JSONArray(raw)
            buildList { for (i in 0 until array.length()) add(AlarmOp.fromJson(array.getJSONObject(i))) }
        }.getOrDefault(emptyList())
    }

    fun clearAlarmOps() = setMeta("alarm_ops", null)

    /** 同一个 id 只留最后一次改动：先停用再删除，就只发删除。 */
    private fun addAlarmOp(op: AlarmOp) {
        val ops = alarmOps().filterNot { it.id == op.id }.toMutableList()
        ops.add(op)
        val array = JSONArray()
        ops.forEach { array.put(it.toJson()) }
        setMeta("alarm_ops", array.toString())
    }

    /** 已经写进系统日历的任务 → 事件 id。 */
    fun calendarLinks(): Map<String, Long> = readableDatabase
        .query("calendar_link", arrayOf("task_id", "event_id"), null, null, null, null, null)
        .use { c -> buildMap { while (c.moveToNext()) put(c.getString(0), c.getLong(1)) } }

    /** 反过来查：这条日历事件对应哪条任务。 */
    fun taskIdForEvent(eventId: Long): String? = readableDatabase
        .query(
            "calendar_link", arrayOf("task_id"), "event_id = ?",
            arrayOf(eventId.toString()), null, null, null
        )
        .use { c -> if (c.moveToFirst()) c.getString(0) else null }

    fun linkCalendar(taskId: String, eventId: Long) {
        writableDatabase.insertWithOnConflict(
            "calendar_link", null,
            ContentValues().apply { put("task_id", taskId); put("event_id", eventId) },
            SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    fun unlinkCalendar(taskId: String) {
        writableDatabase.delete("calendar_link", "task_id = ?", arrayOf(taskId))
    }

    fun getMeta(key: String): String? = readableDatabase
        .query("meta", arrayOf("v"), "k = ?", arrayOf(key), null, null, null)
        .use { c -> if (c.moveToFirst()) c.getString(0) else null }

    fun setMeta(key: String, value: String?) {
        if (value == null) {
            writableDatabase.delete("meta", "k = ?", arrayOf(key))
        } else {
            writableDatabase.insertWithOnConflict(
                "meta", null,
                ContentValues().apply { put("k", key); put("v", value) },
                SQLiteDatabase.CONFLICT_REPLACE
            )
        }
    }

    /** 同步游标：上一轮拿到的最大 rev。 */
    fun cursor(): Long = getMeta("cursor")?.toLongOrNull() ?: 0L

    fun setCursor(rev: Long) = setMeta("cursor", rev.toString())

    /**
     * 换账号时清掉「从云端同步来的那些数据」，好让新账号的数据干净地填进来。
     * 闹钟、课表链接、日程提醒是这台手机自己的，不跟着账号走，保留。
     * 不清的话，旧账号的任务会原样推给新账号，两个人的数据搅在一起。
     */
    fun clearSyncedData() {
        writableDatabase.delete("task", null, null)
        writableDatabase.delete("note", null, null)
        // 课表备注不在这里清：课表本身（schedule_text）就不跟账号走，换账号后课表还是这一份。
        // 备注是用户手写的内容，删了找不回来。
        setMeta("cursor", null)
        setMeta("note_cursor", null)
        setMeta("alarm_ops", null)
    }

    // ---------- 便签 ----------

    /** 未删除的便签：置顶在前，其余按最近修改。 */
    fun notes(): List<Note> = readableDatabase
        .query("note", null, "deleted = 0", null, null, null, "pinned DESC, updated_at DESC")
        .use { c -> buildList<Note> { while (c.moveToNext()) add(c.toNote()) } }

    fun dirtyNotes(): List<Note> = readableDatabase
        .query("note", null, "dirty = 1", null, null, null, null)
        .use { c -> buildList<Note> { while (c.moveToNext()) add(c.toNote()) } }

    /** 全量快照：本地全部便签，含墓碑。 */
    fun allNotesIncludingDeleted(): List<Note> = readableDatabase
        .query("note", null, null, null, null, null, null)
        .use { c -> buildList<Note> { while (c.moveToNext()) add(c.toNote()) } }

    fun note(id: String): Note? = readableDatabase
        .query("note", null, "id = ?", arrayOf(id), null, null, null)
        .use { c -> if (c.moveToFirst()) c.toNote() else null }

    fun saveNote(note: Note) {
        writableDatabase.insertWithOnConflict(
            "note", null, note.toValues(), SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    /** 服务端接受了这条：记下 rev 并清 dirty；推送途中又改过的（updated_at 变了）保持待上传。 */
    fun markNoteSynced(id: String, rev: Long, sentUpdatedAt: Long?) {
        if (sentUpdatedAt == null) return
        writableDatabase.execSQL(
            "UPDATE note SET rev = ?, dirty = 0 WHERE id = ? AND updated_at = ?",
            arrayOf(rev, id, sentUpdatedAt)
        )
    }

    /** 服务端版本比本地新才覆盖：便签两边都能改，不能让远端旧版本盖掉本地未推的改动。 */
    fun applyServerNote(note: Note) {
        val local = this.note(note.id)
        // 与任务一致：纯修改时间 newer-wins，删除也是普通修改；时间相等不动。
        if (local != null && local.updatedAt >= note.updatedAt) return
        saveNote(note.copy(dirty = false))
    }

    // ---------- 课表备注 ----------

    /** 全量快照：本地全部课表备注，含墓碑。同步时整份上传。 */
    fun allScheduleNotes(): List<ScheduleNote> = readableDatabase
        .query("schedule_note", null, null, null, null, null, null)
        .use { c ->
            buildList {
                while (c.moveToNext()) {
                    add(
                        ScheduleNote(
                            id = c.getString(c.getColumnIndexOrThrow("id")),
                            body = c.getStringOrNull("body") ?: "",
                            deleted = c.getInt(c.getColumnIndexOrThrow("deleted")) != 0,
                            updatedAt = c.getLong(c.getColumnIndexOrThrow("updated_at")),
                            rev = c.getLong(c.getColumnIndexOrThrow("rev")),
                        )
                    )
                }
            }
        }

    /** 有正文的那些，按 id 建索引，界面查一次就够。 */
    fun scheduleNoteMap(): Map<String, String> = readableDatabase
        .query("schedule_note", arrayOf("id", "body"), "deleted = 0", null, null, null, null)
        .use { c ->
            buildMap {
                while (c.moveToNext()) {
                    val body = c.getStringOrNull("body") ?: ""
                    if (body.isNotBlank()) put(c.getString(c.getColumnIndexOrThrow("id")), body)
                }
            }
        }

    /**
     * 写一条课表备注。空正文 = 打墓碑（保留时间戳与 rev，让电脑端也删掉）。
     * 返回是否真的改了内容（用于避免无意义的写盘与重绘）。
     */
    fun saveScheduleNote(id: String, body: String): Boolean {
        val text = body.trim()
        val existing = scheduleNote(id)
        if (text.isEmpty() && existing?.deleted == true) return false
        // 从来没有过、这次也是清空：不留墓碑，免得每点一次「清空」就多一条空壳
        if (text.isEmpty() && existing == null) return false

        val now = System.currentTimeMillis()
        writableDatabase.insertWithOnConflict(
            "schedule_note", null,
            ContentValues().apply {
                put("id", id)
                put("body", text)
                put("deleted", if (text.isEmpty()) 1 else 0)
                put("updated_at", now)
                put("rev", existing?.rev ?: 0L)
            },
            SQLiteDatabase.CONFLICT_REPLACE
        )
        return true
    }

    fun scheduleNote(id: String): ScheduleNote? = readableDatabase
        .query("schedule_note", null, "id = ?", arrayOf(id), null, null, null)
        .use { c ->
            if (!c.moveToFirst()) return null
            ScheduleNote(
                id = c.getString(c.getColumnIndexOrThrow("id")),
                body = c.getStringOrNull("body") ?: "",
                deleted = c.getInt(c.getColumnIndexOrThrow("deleted")) != 0,
                updatedAt = c.getLong(c.getColumnIndexOrThrow("updated_at")),
                rev = c.getLong(c.getColumnIndexOrThrow("rev")),
            )
        }

    /** 服务端版本更新才覆盖本地：备注两边都能改，不能让远端旧版本盖掉本地未推的改动。 */
    fun applyServerScheduleNote(note: ScheduleNote): Boolean {
        // 键按本端口径归一：电脑端或旧版本送来的键可能没归一，原样存下来会读不到
        val id = normalizeScheduleNoteId(note.id) ?: return false
        val local = scheduleNote(id)
        if (local != null && local.updatedAt >= note.updatedAt) {
            // 内容没变、只是版本号落后：对齐 rev 即可
            if (local.rev != note.rev) {
                writableDatabase.execSQL(
                    "UPDATE schedule_note SET rev = ? WHERE id = ?", arrayOf(note.rev, id)
                )
            }
            return false
        }
        if (note.deleted && note.body.isBlank() && local == null) return false

        writableDatabase.insertWithOnConflict(
            "schedule_note", null,
            ContentValues().apply {
                put("id", id)
                put("body", note.body)
                put("deleted", if (note.deleted) 1 else 0)
                put("updated_at", note.updatedAt)
                put("rev", note.rev)
            },
            SQLiteDatabase.CONFLICT_REPLACE
        )
        return true
    }

    /** 把服务端来的 id 归一成手机端算得出来的那种写法；认不出的返回 null。 */
    private fun normalizeScheduleNoteId(id: String): String? {
        val text = id.trim()
        return when {
            text.startsWith(ScheduleNote.LONG_PREFIX) ->
                ScheduleNote.longId(text.removePrefix(ScheduleNote.LONG_PREFIX))
            text.startsWith(ScheduleNote.ONCE_PREFIX) -> {
                val parts = text.removePrefix(ScheduleNote.ONCE_PREFIX).split('|')
                if (parts.size < 3) null
                else ScheduleNote.onceId(parts[0], parts[1].toIntOrNull() ?: 1,
                    parts.drop(2).joinToString("|"))
            }
            else -> null
        }
    }

    /** 便签游标与任务的 cursor 分开存，两边发号互不影响。 */
    fun noteCursor(): Long = getMeta("note_cursor")?.toLongOrNull() ?: 0L

    fun setNoteCursor(rev: Long) = setMeta("note_cursor", rev.toString())

    private fun Note.toValues() = ContentValues().apply {
        put("id", id)
        put("title", title)
        put("body", body)
        put("pinned", if (pinned) 1 else 0)
        put("deleted", if (deleted) 1 else 0)
        put("updated_at", updatedAt)
        put("rev", rev)
        put("dirty", if (dirty) 1 else 0)
    }

    private fun Cursor.toNote() = Note(
        id = getString(getColumnIndexOrThrow("id")),
        title = getStringOrNull("title") ?: "",
        body = getStringOrNull("body") ?: "",
        pinned = getInt(getColumnIndexOrThrow("pinned")) != 0,
        deleted = getInt(getColumnIndexOrThrow("deleted")) != 0,
        updatedAt = getLong(getColumnIndexOrThrow("updated_at")),
        rev = getLong(getColumnIndexOrThrow("rev")),
        dirty = getInt(getColumnIndexOrThrow("dirty")) != 0,
    )

    private fun Cursor.toTask() = Task(
        id = getString(getColumnIndexOrThrow("id")),
        title = getString(getColumnIndexOrThrow("title")),
        note = getStringOrNull("note"),
        location = getStringOrNull("location"),
        startAt = getLongOrNull("start_at"),
        dueAt = getLongOrNull("due_at"),
        allDay = getInt(getColumnIndexOrThrow("all_day")) != 0,
        remindAt = getLongOrNull("remind_at"),
        repeatRule = getStringOrNull("repeat_rule") ?: "none",
        done = getInt(getColumnIndexOrThrow("done")) != 0,
        deleted = getInt(getColumnIndexOrThrow("deleted")) != 0,
        updatedAt = getLong(getColumnIndexOrThrow("updated_at")),
        rev = getLong(getColumnIndexOrThrow("rev")),
        dirty = getInt(getColumnIndexOrThrow("dirty")) != 0,
    )

    private fun Cursor.getStringOrNull(column: String): String? {
        val i = getColumnIndexOrThrow(column)
        return if (isNull(i)) null else getString(i)
    }

    private fun Cursor.getLongOrNull(column: String): Long? {
        val i = getColumnIndexOrThrow(column)
        return if (isNull(i)) null else getLong(i)
    }

    private fun Task.toValues(dirty: Boolean) = ContentValues().apply {
        put("id", id)
        put("title", title)
        put("note", note)
        put("location", location)
        put("start_at", startAt)
        put("due_at", dueAt)
        put("all_day", if (allDay) 1 else 0)
        put("remind_at", remindAt)
        put("repeat_rule", repeatRule)
        put("done", if (done) 1 else 0)
        put("deleted", if (deleted) 1 else 0)
        put("updated_at", updatedAt)
        put("rev", rev)
        put("dirty", if (dirty) 1 else 0)
    }
}
