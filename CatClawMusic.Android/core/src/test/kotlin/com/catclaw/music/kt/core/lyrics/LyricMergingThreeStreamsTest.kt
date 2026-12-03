package com.catclaw.music.kt.core.lyrics

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 本地/下载的合并 LRC：同一时间戳三行 = 原文 + 罗马音 + 译文。
 *
 * 这条是「本地歌曲三源歌词适配」的解析基础——歌词页的「译/音」按钮靠
 * `line.translation` / `line.roma` 是否有值来决定显示哪几个档位。
 */
class LyricMergingThreeStreamsTest {

    @Test
    fun `同时间戳三行按书写系统拆成罗马音与译文`() {
        val lrc = """
            [00:01.00]忘れた物を取りに帰るように
            [00:01.00]wa su re ta mo no wo to ri ni ka e ru yo u ni
            [00:01.00]就像去寻回遗忘的事物一般
            [00:05.00]君の名前を呼んだ
            [00:05.00]ki mi no na ma e wo yon da
            [00:05.00]呼唤着你的名字
        """.trimIndent()

        val lyrics = LrcParser.parse(lrc) ?: error("解析失败")
        assertEquals(2, lyrics.lines.size)

        val first = lyrics.lines[0]
        assertEquals("忘れた物を取りに帰るように", first.text)
        assertEquals("wa su re ta mo no wo to ri ni ka e ru yo u ni", first.roma)
        assertEquals("就像去寻回遗忘的事物一般", first.translation)

        val second = lyrics.lines[1]
        assertEquals("君の名前を呼んだ", second.text)
        assertEquals("ki mi no na ma e wo yon da", second.roma)
        assertEquals("呼唤着你的名字", second.translation)
    }

    @Test
    fun `两行同时间戳仍按原文加译文处理且不误判罗马音`() {
        val lrc = """
            [00:01.00]Hello, it's me
            [00:01.00]你好，是我
        """.trimIndent()

        val lyrics = LrcParser.parse(lrc) ?: error("解析失败")
        assertEquals(1, lyrics.lines.size)
        assertEquals("你好，是我", lyrics.lines[0].translation)
        assertNull(lyrics.lines[0].roma)
    }

    @Test
    fun `三行里没有罗马音时退回两行配对逻辑`() {
        val lrc = """
            [00:01.00]Hello, it's me
            [00:01.00]你好，是我
            [00:01.00]こんにちは、私です
        """.trimIndent()

        val lyrics = LrcParser.parse(lrc) ?: error("解析失败")
        assertEquals(1, lyrics.lines.size)
        val line = lyrics.lines[0]
        assertTrue("译文应被识别", !line.translation.isNullOrEmpty())
        assertNull("纯译文分组不应误判出罗马音", line.roma)
    }
}
