package com.catclaw.music.kt.ui.player

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class CoverArtCacheNameTest {

    @Test
    fun `远程封面磁盘缓存名稳定、按歌曲隔离且不泄露 URL 凭据`() {
        val url = "http://server:secret@10.0.0.101:5005/Music/%E5%A6%82%E6%84%BF.jpg"
        val a = remoteCoverCacheName(5578, url)
        assertEquals(a, remoteCoverCacheName(5578, url))
        assertTrue(a.startsWith("5578_"))
        assertTrue(a.endsWith(".img"))
        assertTrue("文件名里不能出现账号或密码", !a.contains("secret") && !a.contains("server"))
        assertNotEquals(a, remoteCoverCacheName(5579, url))
        assertNotEquals(a, remoteCoverCacheName(5578, "embedded|$url"))
        assertNotEquals(a, remoteCoverCacheName(5578, "$url?changed=1"))
    }
}
