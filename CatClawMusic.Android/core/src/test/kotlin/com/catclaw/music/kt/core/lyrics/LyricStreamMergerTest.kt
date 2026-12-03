package com.catclaw.music.kt.core.lyrics

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/**
 * 副流（译文/罗马音）合并策略：
 * - 时间戳对齐时逐行配对；
 * - 时间轴整体偏移但副流稠密时按行序兜底（对齐 Lyrico 插件的现实情况）；
 * - 稀疏副流不硬配，避免串行。
 */
class LyricStreamMergerTest {

    private fun line(startMs: Long, text: String) = LyricLine(startMs = startMs, text = text)

    @Test
    fun `时间戳一致时逐行配对到译文与罗马音`() {
        val main = mutableListOf(line(0, "a"), line(1000, "b"), line(2000, "c"))
        val trans = listOf(line(0, "甲"), line(1000, "乙"), line(2000, "丙"))
        val roma = listOf(line(0, "a-a"), line(1000, "b-b"), line(2000, "c-c"))

        LyricStreamMerger.merge(main, trans, isTranslation = true)
        LyricStreamMerger.merge(main, roma, isTranslation = false)

        assertEquals(listOf("甲", "乙", "丙"), main.map { it.translation })
        assertEquals(listOf("a-a", "b-b", "c-c"), main.map { it.roma })
    }

    @Test
    fun `副流整体偏移但稠密时按行序补齐`() {
        val main = mutableListOf(line(10_000, "a"), line(13_000, "b"), line(26000, "c"), line(41000, "d"))
        // 第三方插件常见：时间整体 +800ms 左右偏移
        val trans = listOf(
            line(10_800, "甲"),
            line(13_800, "乙"),
            line(26_800, "丙"),
            line(41_800, "丁"),
        )

        LyricStreamMerger.merge(main, trans, isTranslation = true)

        assertEquals(listOf("甲", "乙", "丙", "丁"), main.map { it.translation })
    }

    @Test
    fun `稀疏副流时间对不上时不硬配`() {
        val main = (0 until 10).map { line(it * 1000L, "line$it") }.toMutableList()
        val sparse = listOf(line(500, "译0"), line(9_500, "译1"))

        LyricStreamMerger.merge(main, sparse, isTranslation = true)

        assertEquals(0, main.count { it.translation != null })
        assertNull(main[0].translation)
    }

    @Test
    fun `元数据行不参与配对`() {
        val main = mutableListOf(
            line(0, "作词 : 某人"),
            line(1000, "作曲 : 某人"),
            line(5000, "第一句"),
        )
        val trans = listOf(line(0, "Lyrics by someone"), line(5000, "第一句译文"))

        LyricStreamMerger.merge(main, trans, isTranslation = true)

        assertNull(main[0].translation)
        assertNull(main[1].translation)
        assertEquals("第一句译文", main[2].translation)
    }
}
