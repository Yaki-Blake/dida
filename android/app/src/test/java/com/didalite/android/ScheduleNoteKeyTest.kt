package com.didalite.android

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 课表备注的键与冲突规则。这一组盯的是「两端备注对不上同一条」那个 bug：
 * 键必须和电脑端算出来一字不差，否则各写各的，永远同步不到一起。
 */
class ScheduleNoteKeyTest {

    @Test
    fun `长期备注的 id 就是课程名`() {
        assertEquals("long:高等数学 I", ScheduleNote.longId("高等数学 I"))
        assertEquals("long:高等数学 I", ScheduleNote.longId("  高等数学 I  "))
    }

    @Test
    fun `单次备注的 id 与电脑端同构`() {
        assertEquals(
            "once:2026-09-14|1|高等数学 I",
            ScheduleNote.onceId("2026-09-14", 1, "高等数学 I"),
        )
    }

    @Test
    fun `节次段按连排两节折算`() {
        // 1-2 节是同一块，3-4 节是下一块
        assertEquals(1, ScheduleNote.slotOfJie("1-2节"))
        assertEquals(2, ScheduleNote.slotOfJie("3-4节"))
        assertEquals(3, ScheduleNote.slotOfJie("5-6节"))
        assertEquals(4, ScheduleNote.slotOfJie("7-8节"))
        assertEquals(5, ScheduleNote.slotOfJie("9-10节"))
        assertEquals(6, ScheduleNote.slotOfJie("11-12节"))

        // 单节写法也要落到同一块
        assertEquals(1, ScheduleNote.slotOfJie("1节"))
        assertEquals(1, ScheduleNote.slotOfJie("2节"))
    }

    @Test
    fun `越界节次夹到 1 到 6`() {
        assertEquals(6, ScheduleNote.normalizeSlot(12))
        assertEquals(1, ScheduleNote.normalizeSlot(0))
        assertEquals(1, ScheduleNote.normalizeSlot(-3))
    }

    @Test
    fun `同一节课不会因为节次写法不同分裂成两条`() {
        val block = ScheduleNote.onceId("2026-09-14", ScheduleNote.slotOfJie("1-2节"), "高等数学 I")
        val single = ScheduleNote.onceId("2026-09-14", ScheduleNote.slotOfJie("2节"), "高等数学 I")
        assertEquals(block, single)
    }

    @Test
    fun `不同日期或不同课程不会串味`() {
        val base = ScheduleNote.onceId("2026-09-14", 1, "高等数学 I")
        assertNotEquals(base, ScheduleNote.onceId("2026-09-21", 1, "高等数学 I"))
        assertNotEquals(base, ScheduleNote.onceId("2026-09-14", 2, "高等数学 I"))
        assertNotEquals(base, ScheduleNote.onceId("2026-09-14", 1, "大学英语 II"))
    }

    @Test
    fun `墓碑不算有效备注`() {
        assertTrue(ScheduleNote("long:羽毛球", body = "带球拍").live)
        assertFalse(ScheduleNote("long:羽毛球", body = "带球拍", deleted = true).live)
        assertFalse(ScheduleNote("long:羽毛球", body = "   ").live)
    }

    @Test
    fun `课程名归一后两端算出同一个键`() {
        // 手机端的课程名从教务 HTML 文本里切出来，可能带双空格或全角空格；
        // 不归一化的话同一个课程会算出两个键，备注永远对不上。
        assertEquals("高等数学 I", ScheduleNote.normalizeCourse("  高等数学 I  "))
        assertEquals("高等数学 I", ScheduleNote.normalizeCourse("高等数学  I"))
        assertEquals("大学 英语 II", ScheduleNote.normalizeCourse("大学\u3000英语\u3000II"))

        assertEquals(
            ScheduleNote.onceId("2026-09-14", 1, "高等数学 I"),
            ScheduleNote.onceId("2026-09-14", 1, "  高等数学  I "),
        )
    }

    @Test
    fun `日期归一去掉空白与斜杠`() {
        assertEquals("2026-09-14", ScheduleNote.normalizeDate(" 2026-09-14 "))
        assertEquals("2026-09-14", ScheduleNote.normalizeDate("2026/09/14"))
    }
}
