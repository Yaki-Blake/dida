package com.didalite.android

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import org.json.JSONObject

/**
 * v2 协议同步引擎（服务端单调 version 权威）。与 v1 的 SyncEngine 双栈共存：
 * 只有当 meta 里 sync_protocol=v2 时才走这里，其余一律走旧的 /sync。
 *
 * 流程对齐 PC 端 SyncClientV2.cs：
 *  首次接入 → 以服务端权威库为准全量对齐（resetLocalFirst）；
 *  之后每轮 → 先推本地脏数据，再按游标拉增量；push 里任一条被判 reset 则重新全量对齐。
 */
object SyncEngineV2 {

    /** v2 开关：meta 显式写 v2 才启用，默认 v1，老用户零感知。 */
    fun enabled(db: Db): Boolean = !("v1".equals(db.getMeta("sync_protocol"), ignoreCase = true))

    fun run(context: Context, db: Db): String {
        val base = Api.normalize(db.getMeta("server_url") ?: Api.DefaultServerUrl)
        if (base.isNullOrEmpty()) throw IllegalStateException("先到「设置」里填服务器地址")
        val token = db.getMeta("token") ?: throw IllegalStateException(
            if (!db.getMeta("user").isNullOrEmpty()) "登录已失效，去「设置」补个密码"
            else "先到「设置」里登入"
        )

        // 系统日历里新写的日程先变成本地任务（标脏），这一轮才带得上去
        val imported = importCalendarQuietly(context, db)
        val cal = CalendarSync.scan(context, db)

        if (!db.v2Bootstrapped) {
            val pulled = pullV2(base, token, db, cursor = 0, resetLocalFirst = true)
            db.markV2Bootstrapped()
            finishRound(context, db)
            val sb = StringBuilder("已接入新版同步，云端对齐 $pulled 条")
            if (imported > 0) sb.append("，日历导入 $imported 条")
            if (cal.removed > 0) sb.append("，日历删除 ${cal.removed} 条")
            appendPermissionHint(sb, context)
            db.setMeta("last_sync_at", System.currentTimeMillis().toString())
            return sb.toString()
        }

        val (uploaded, conflicts, needReset) = pushV2(base, token, db)
        val pulled = if (needReset) pullV2(base, token, db, cursor = 0, resetLocalFirst = true)
                     else pullV2(base, token, db, cursor = db.v2Cursor())
        finishRound(context, db)

        val sb = StringBuilder()
        val moved = uploaded > 0 || pulled > 0 || conflicts > 0 || needReset
        sb.append(
            when {
                needReset -> "服务器已重置，已重新对齐 $pulled 条"
                !moved -> "已是最新，两端一致"
                else -> "上传 $uploaded 条，下载 $pulled 条" +
                    (if (conflicts > 0) "，冲突 $conflicts 条（已保留服务器版本）" else "")
            }
        )
        if (imported > 0) sb.append("，日历导入 $imported 条")
        if (cal.removed > 0) sb.append("，日历删除 ${cal.removed} 条")
        appendPermissionHint(sb, context)
        db.setMeta("last_sync_at", System.currentTimeMillis().toString())
        return sb.toString()
    }

    /** 401 与 v1 一致：不自动重登（手机端不存密码），提示用户去设置补密码。 */
    private inline fun guard(token: String, call: () -> Unit) {
        try {
            call()
        } catch (e: ApiException) {
            if (e.code == 401) throw IllegalStateException("登录已失效，去「设置」补个密码", e)
            throw e
        }
    }

    /** 收集本地脏实体，逐条生成带基线与幂等键的 mutation，推送并落地回执。 */
    private fun pushV2(base: String, token: String, db: Db): Triple<Int, Int, Boolean> {
        var result = Triple(0, 0, false)
        guard(token) {
            val mutations = mutableListOf<V2Mutation>()
            // mutationId -> (类型, id, 发出时的 updated_at)，回执落地时判重、保护途中改动
            val sent = mutableMapOf<String, Triple<String, String, Long>>()

            fun add(type: String, id: String, baseVersion: Long, updatedAt: Long, deleted: Boolean, entity: JSONObject) {
                val mid = Ulid.new()
                mutations.add(V2Mutation(mid, type, id, baseVersion, if (deleted) "delete" else "upsert", entity))
                sent[mid] = Triple(type, id, updatedAt)
            }

            db.dirty().forEach { t -> add("task", t.id, t.rev, t.updatedAt, t.deleted, t.toJson()) }
            db.dirtyNotes().forEach { n -> add("note", n.id, n.rev, n.updatedAt, n.deleted, n.toJson()) }
            // 闹钟：手机端只改开关/删除，entity 从缓存的完整实体上应用本地改动
            db.alarmOps().forEach { op ->
                val entity = db.alarmCachedEntity(op.id) ?: JSONObject().put("id", op.id)
                op.enabled?.let { entity.put("enabled", it) }
                val deleted = op.deleted == true
                if (deleted) entity.put("deleted", true)
                val now = System.currentTimeMillis()
                entity.put("updated_at", now)
                add("alarm", op.id, db.alarmBaseVersion(op.id), now, deleted, entity)
            }
            // 课表备注：全量推（量小、服务端按 entity 合并幂等），键稳定
            db.allScheduleNotes().forEach { s -> add("schedule_note", s.id, s.rev, s.updatedAt, s.deleted, s.toJson()) }

            if (mutations.isEmpty()) return@guard

            val payload = ApiV2Client.push(base, token, mutations)
            var uploaded = 0
            var conflicts = 0
            var needReset = false
            payload.results.forEach { r ->
                if (r.status == "reset") { needReset = true; return@forEach }
                if (r.status == "conflict" || r.status == "rejected") conflicts++
                val meta = sent[r.mutationId] ?: return@forEach
                val entity = r.entity ?: return@forEach
                when (meta.first) {
                    "task" -> {
                        val t = Task.fromJson(entity).copy(rev = r.version)
                        if (db.applyPushResultTask(t, meta.third)) uploaded++
                    }
                    "note" -> {
                        val n = Note.fromJson(entity).copy(rev = r.version)
                        if (db.applyPushResultNote(n, meta.third)) uploaded++
                    }
                    "alarm" -> db.applyPushResultAlarm(meta.second, r.version)
                    "schedule_note" -> db.applyPulledScheduleNote(scheduleNoteFromEntity(entity, r.version))
                }
            }
            if (!needReset && payload.cursor > 0) db.setV2Cursor(payload.cursor)
            // 闹钟改动已上报，清掉 ops（裁决如何都清，下一轮以服务端为准）
            if (db.alarmOps().isNotEmpty()) db.clearAlarmOps()
            result = Triple(uploaded, conflicts, needReset)
        }
        return result
    }

    /** 按游标翻页拉增量；resetLocalFirst 只在第一次成功拿到 200 响应后才清本地。 */
    private fun pullV2(base: String, token: String, db: Db, cursor: Long, resetLocalFirst: Boolean = false): Int {
        var applied = 0
        guard(token) {
            var c = cursor
            var firstPage = true
            while (true) {
                val payload = ApiV2Client.pull(base, token, c, 500)
                if (firstPage && resetLocalFirst) db.resetForV2Bootstrap()
                firstPage = false
                payload.changes.forEach { ch ->
                    val hit = when (ch.entityType) {
                        "task" -> db.applyPulledTask(Task.fromJson(ch.entity).copy(rev = ch.version))
                        "note" -> db.applyPulledNote(Note.fromJson(ch.entity).copy(rev = ch.version))
                        "alarm" -> { db.applyPulledAlarm(ch.entity, ch.version); true }
                        "schedule_note" -> db.applyPulledScheduleNote(scheduleNoteFromEntity(ch.entity, ch.version))
                        else -> false
                    }
                    if (hit) applied++
                }
                if (payload.cursor > 0) db.setV2Cursor(payload.cursor)
                c = payload.cursor
                if (!payload.hasMore) break
            }
        }
        return applied
    }

    /** entity → 数据类，rev 用服务端 version（entity 里的 rev 是提交时的旧值）。 */
    private fun scheduleNoteFromEntity(entity: JSONObject, version: Long) = ScheduleNote(
        id = entity.optString("id"),
        body = entity.optString("body"),
        deleted = entity.optBoolean("deleted", false),
        updatedAt = entity.optLong("updated_at"),
        rev = version,
    )

    private fun finishRound(context: Context, db: Db) {
        ReminderScheduler.rescheduleAll(context)
        writeCalendarQuietly(context, db)
    }

    private fun appendPermissionHint(sb: StringBuilder, context: Context) {
        if (!hasCalendarPermission(context)) {
            sb.append("\n没有「日历」权限，读不到手机日历里的日程。去「设置 → 系统日历」授权后再同步。")
        }
    }

    private fun hasCalendarPermission(context: Context): Boolean =
        context.checkSelfPermission(Manifest.permission.READ_CALENDAR) == PackageManager.PERMISSION_GRANTED

    private fun importCalendarQuietly(context: Context, db: Db): Int {
        if (!hasCalendarPermission(context)) return 0
        return try { SystemCalendar.importInto(db, SystemCalendar.read(context)) } catch (e: Exception) { 0 }
    }

    private fun writeCalendarQuietly(context: Context, db: Db) {
        if (!CalendarWriter.hasPermission(context)) return
        runCatching { CalendarWriter.sync(context, db) }
    }
}