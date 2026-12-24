package com.catclaw.music.kt.data.sftp

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class SftpUrlTest {

    private fun profile(port: Int = 22) = ConnectionProfile(
        name = "sftp",
        protocol = ProtocolType.Sftp,
        host = "nas.local",
        port = port,
        userName = "music",
        password = "p@ss word",
    )

    @Test
    fun `默认 22 端口省略，路径与凭据正确往返`() {
        val url = sftpUrlOf(profile(), "/home/music/夜曲.flac")
        assertEquals("sftp://music:p%40ss%20word@nas.local/home/music/夜曲.flac", url)
        val target = parseSftpUrl(url)!!
        assertEquals("nas.local", target.host)
        assertEquals(22, target.port)
        assertEquals("music", target.user)
        assertEquals("p@ss word", target.password)
        assertEquals("/home/music/夜曲.flac", target.remotePath)
    }

    @Test
    fun `自定义端口`() {
        val target = parseSftpUrl(sftpUrlOf(profile(port = 2222), "/a.mp3"))!!
        assertEquals(2222, target.port)
        assertEquals("/a.mp3", target.remotePath)
    }

    @Test
    fun `根路径或空路径表示从 home 开始`() {
        assertEquals("/", parseSftpUrl(sftpUrlOf(profile(), "/"))!!.remotePath)
        assertEquals("/", parseSftpUrl("sftp://nas.local")!!.remotePath)
    }

    @Test
    fun `非法地址返回 null`() {
        assertNull(parseSftpUrl("ftp://nas.local/a.mp3"))
        assertNull(parseSftpUrl("sftp:///a.mp3"))
        assertNull(parseSftpUrl("sftp://nas.local:0x22/a.mp3"))
    }
}