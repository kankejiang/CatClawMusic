package com.catclaw.music.kt.data.library

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** 「写入文件名」的命名/清洗规则（不碰文件系统） */
class MediaFileNameTest {

    @Test
    fun `歌手加歌名加扩展名`() {
        assertEquals("周杰伦 - 发如雪.mp3", MediaFileName.build("发如雪", "周杰伦", "mp3"))
        assertEquals("Adele - Hello.flac", MediaFileName.build("Hello", "Adele", "flac"))
    }

    @Test
    fun `空歌手只用歌名`() {
        assertEquals("Hello.mp3", MediaFileName.build("Hello", "", "mp3"))
        assertEquals("Hello.mp3", MediaFileName.build("Hello", "   ", "mp3"))
    }

    @Test
    fun `非法字符被替换且不出现连续空格`() {
        val name = MediaFileName.build("A/B:C*D?", "E|F<>G", "mp3")!!
        assertEquals("E F G - A B C D.mp3", name)
        assertFalse(name.contains('/'))
        assertFalse(name.contains(':'))
    }

    @Test
    fun `空标题返回 null`() {
        assertNull(MediaFileName.build("", "Adele", "mp3"))
        assertNull(MediaFileName.build("   ", "Adele", "mp3"))
    }

    @Test
    fun `超长名称会被截断`() {
        val longTitle = "长".repeat(300)
        val name = MediaFileName.build(longTitle, "歌手", "mp3")!!
        assertTrue(name.length <= 120 + ".mp3".length)
        assertTrue(name.endsWith(".mp3"))
    }

    @Test
    fun `没有扩展名时只输出基础名`() {
        assertEquals("Adele - Hello", MediaFileName.build("Hello", "Adele", ""))
    }
}
