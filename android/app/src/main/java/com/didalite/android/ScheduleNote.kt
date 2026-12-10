package com.didalite.android

import org.json.JSONObject
import java.time.LocalDate

/**
 * 课表备注：与电脑端同一套键、同一套冲突裁决。
 *
 * 键的语义**以电脑端为准**（见 PC 端 DidaLite.Core/Models/ScheduleNoteItem.cs）：
 *  - 长期备注 = 课程名，这门课每次上课看到同一份；
 *  - 单次备注 = 日期 + 节次段 + 课程名，只对某一天的某一次课生效。
 *
 * 节次段用课表里的连排段序号（1 = 第 1-2 节、2 = 第 3-4 节 …… 6 = 第 11-12 节），
 * 不是单节课的序号：连排两节在课表里本来就是一个块。
 *
 * 每条带 updatedAt 与 rev：前者是两端冲突的唯一裁决依据，后者是服务端发号的版本。
 * 删除留墓碑（deleted）而不是直接抹掉，否则另一端「没收到」会被当成「没改过」，
 * 删掉的备注会自己长回来。
 */
data class ScheduleNote(
    val id: String,
    val body: String = "",
    val deleted: Boolean = false,
    val updatedAt: Long = System.currentTimeMillis(),
    val rev: Long = 0,
) {
    /** 有条目的备注（墓碑不算）。 */
    val live: Boolean get() = !deleted && body.isNotBlank()

    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("body", body)
        put("deleted", deleted)
        put("updated_at", updatedAt)
        put("rev", rev)
    }

    companion object {
        const val LONG_PREFIX = "long:"
        const val ONCE_PREFIX = "once:"

        /** 学期第 1 周周一，与 PC 端 schedule.json 的 week1Monday 一致。换学期只改这里。 */
        val WEEK1_MONDAY: LocalDate = LocalDate.of(2026, 9, 7)

        private val WEEKDAYS = listOf("周一", "周二", "周三", "周四", "周五", "周六", "周日")

        /**
         * 旧版本单次备注键 → 新 id。旧键形如 `15|周五|5-6节|大学生心理健康教育`：
         * 周次 + 星期 + 节次 + 课程名，完全可以换算出真实日期，不该丢弃。
         */
        fun onceIdFromLegacy(key: String): String {
            val parts = key.split('|')
            if (parts.size < 4) return ""
            val week = parts[0].trim().toIntOrNull() ?: return ""
            val dayIndex = WEEKDAYS.indexOf(parts[1].trim())
            if (dayIndex < 0 || week < 1) return ""
            val date = WEEK1_MONDAY.plusWeeks((week - 1).toLong())
                .plusDays(dayIndex.toLong()).toString()
            return onceId(date, slotOfJie(parts[2]), parts.drop(3).joinToString("|"))
        }

        fun fromJson(o: JSONObject) = ScheduleNote(
            id = o.optString("id"),
            body = o.optString("body"),
            deleted = o.optBoolean("deleted"),
            updatedAt = o.optLong("updated_at"),
            rev = o.optLong("rev"),
        )

        /** 长期备注的 Id：`long:高等数学 I`。 */
        fun longId(course: String) = LONG_PREFIX + normalizeCourse(course)

        /** 单次备注的 Id：`once:2026-09-14|1|高等数学 I`。 */
        fun onceId(date: String, slot: Int, course: String) =
            ONCE_PREFIX + normalizeDate(date) + "|" + normalizeSlot(slot) + "|" + normalizeCourse(course)

        /**
         * 课程名归一：去首尾空白 + 连续空白折成一个半角空格。
         *
         * 课程名是从教务 HTML 的文本里切出来的，中间可能带双空格或全角空格；
         * 电脑端那份来自结构化导入。两边不归一，键就差一个空格，备注永远对不上同一条。
         * 规则必须与 PC 端 ScheduleNoteItem.NormalizeCourse 完全一致。
         */
        fun normalizeCourse(course: String): String {
            val sb = StringBuilder(course.length)
            var space = false
            for (ch in course.trim()) {
                if (ch.isWhitespace() || ch == '\u3000') {
                    space = true
                    continue
                }
                if (space && sb.isNotEmpty()) sb.append(' ')
                space = false
                sb.append(ch)
            }
            return sb.toString()
        }

        /** 日期归一：只留 yyyy-MM-dd。 */
        fun normalizeDate(date: String): String = date.trim().replace('/', '-')

        /** 节次段序号夹到 1..6，避免老数据里的越界值拼出两种键指向同一节课。 */
        fun normalizeSlot(slot: Int): Int = slot.coerceIn(1, 6)

        /** 把「1-2节」「5节」「第九十节」这类写法换成连排段序号。 */
        fun slotOfJie(jie: String): Int {
            val first = ScheduleText.jieRange(jie).first
            if (first <= 0) return 1
            return normalizeSlot((first - 1) / 2 + 1)
        }
    }
}
