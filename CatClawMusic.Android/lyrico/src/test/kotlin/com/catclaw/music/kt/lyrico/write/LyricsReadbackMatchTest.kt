package com.catclaw.music.kt.lyrico.write

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** 歌词读回校验只忽略标签读取层本来就会 trim 掉的首尾空白，不放过正文丢字。 */
class LyricsReadbackMatchTest {

    @Test
    fun `结尾换行被标签读取 trim 掉仍算写入成功`() {
        val expected = "[00:01.00]第一行\n[00:02.50]第二行\n"
        assertTrue(lyricsMatchesReadback(expected, expected.trim()))
        assertTrue(lyricsMatchesReadback("$expected\n", expected.trimEnd()))
        assertTrue(lyricsMatchesReadback("\r\n[00:01.00]第一行\r\n[00:02.50]第二行\r\n", "[00:01.00]第一行\n[00:02.50]第二行"))
    }

    @Test
    fun `正文缺失或为空仍判失败`() {
        val expected = "[00:01.00]第一行\n[00:02.50]第二行"
        assertFalse(lyricsMatchesReadback(expected, expected.dropLast(1)))
        assertFalse(lyricsMatchesReadback(expected, "[00:01.00]第一行"))
        assertFalse(lyricsMatchesReadback(expected, null))
        assertFalse(lyricsMatchesReadback(expected, ""))
        // 内部空行/空格是正文的一部分，不做折叠
        assertFalse(lyricsMatchesReadback("第一行 第二行", "第一行第二行"))
    }
}
