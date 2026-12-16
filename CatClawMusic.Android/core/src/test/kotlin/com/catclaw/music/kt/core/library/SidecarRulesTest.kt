package com.catclaw.music.kt.core.library

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 侧车配对规则的边界。
 *
 * 这里钉的是**远程**那一套（`.lrc`/`.ttml`，与 C# 远程扫描一致），不是本地那套
 * （本地走 `LyricsFileLocator`，集合更宽）。两者混用不会报错，只会让某一类歌词静默不显示。
 */
class SidecarRulesTest {

    @Test
    fun `歌词侧车只认 lrc 与 ttml`() {
        assertTrue(SidecarRules.isLyricsSidecar("song.lrc"))
        assertTrue(SidecarRules.isLyricsSidecar("song.ttml"))
        assertTrue("扩展名大小写不敏感（NAS 上到处是 .LRC）", SidecarRules.isLyricsSidecar("Song.LRC"))
        assertFalse("本地那套才认 .krc，远程不认", SidecarRules.isLyricsSidecar("song.krc"))
        assertFalse(SidecarRules.isLyricsSidecar("song.xml"))
        assertFalse(SidecarRules.isLyricsSidecar("lrc"))
        assertFalse(SidecarRules.isLyricsSidecar("song"))
    }

    @Test
    fun `图片侧车认常见六种`() {
        listOf("cover.jpg", "cover.JPEG", "cover.png", "cover.webp", "cover.bmp", "cover.gif").forEach {
            assertTrue(it, SidecarRules.isImageSidecar(it))
        }
        assertFalse(SidecarRules.isImageSidecar("cover"))
    }

    @Test
    fun `配对键带父目录，避免跨专辑误配`() {
        assertEquals("/music/A/song", SidecarRules.sidecarKey("/music/A", "song.flac"))
        assertTrue(
            "两个目录下的同名文件必须给出不同的键",
            SidecarRules.sidecarKey("/music/A", "song.flac") != SidecarRules.sidecarKey("/music/B", "song.flac"),
        )
    }

    @Test
    fun `逐曲同名封面不能当整个目录的通用封面`() {
        // 复现 NAS 同一目录里只有几张「歌手 - 歌名.jpg」时，旧逻辑按父目录
        // associateBy 后只剩最后一张，所有没有同名封面的歌都指向它。
        val names = listOf(
            "/Music/田馥甄 - 爱着爱着就永远.jpg",
            "/Music/杨丞琳 - 年轮说.jpg",
            "/Music/HITA - 赤伶.jpg",
        )
        assertTrue(names.none { SidecarRules.isDirectoryCoverName(it.substringAfterLast('/')) })
        val map = SidecarRules.directoryCoverMap(
            files = names,
            parentDir = { it.substringBeforeLast('/') },
            fileName = { it.substringAfterLast('/') },
            path = { it },
        )
        assertTrue("逐曲同名图不应生成任何目录兜底封面", map.isEmpty())
    }

    @Test
    fun `目录通用封面只认常见名字，并按优先级取一张`() {
        listOf("cover.jpg", "Folder.PNG", "front.webp", "albumart.jpeg", "foldercover.gif").forEach {
            assertTrue(it, SidecarRules.isDirectoryCoverName(it))
        }
        listOf("歌手 - 歌名.jpg", "song.jpg", "cover.txt", "my-cover.jpg").forEach {
            assertFalse(it, SidecarRules.isDirectoryCoverName(it))
        }
        val files = listOf(
            "/Music/A/folder.jpg",
            "/Music/A/cover.png",
            "/Music/A/song.jpg",
            "/Music/B/歌手 - 歌名.jpg",
        )
        val map = SidecarRules.directoryCoverMap(
            files = files,
            parentDir = { it.substringBeforeLast('/') },
            fileName = { it.substringAfterLast('/') },
            path = { it },
        )
        // cover 比 folder 优先；B 只有逐曲同名图，不能生成目录封面。
        assertEquals(mapOf("/Music/A" to "/Music/A/cover.png"), map)
    }
}
