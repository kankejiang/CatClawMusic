package com.catclaw.music.kt.data.ftp

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class FtpUrlTest {

    private fun profile(
        user: String = "alice",
        pass: String = "p@ss:word/中文",
        port: Int = 21,
        https: Boolean = false,
    ) = ConnectionProfile(
        name = "ftp",
        protocol = ProtocolType.Ftp,
        host = "nas.local",
        port = port,
        userName = user,
        password = pass,
        useHttps = https,
    )

    @Test
    fun `默认端口不进 URL，中文与特殊字符凭据按百分号编码`() {
        val url = ftpUrlOf(profile(), "/Music/周杰伦/七里香.flac")
        assertEquals("ftp://alice:p%40ss%3Aword%2F%E4%B8%AD%E6%96%87@nas.local/Music/周杰伦/七里香.flac", url)

        val target = parseFtpUrl(url)!!
        assertEquals("nas.local", target.host)
        assertEquals(21, target.port)
        assertEquals("alice", target.user)
        assertEquals("p@ss:word/中文", target.password)
        assertFalse(target.useTls)
        assertEquals("/Music/周杰伦/七里香.flac", target.remotePath)
    }

    @Test
    fun `自定义端口与 ftps 协议`() {
        val url = ftpUrlOf(profile(port = 2121, https = true), "a.mp3")
        assertEquals("ftps://alice:p%40ss%3Aword%2F%E4%B8%AD%E6%96%87@nas.local:2121/a.mp3", url)
        val target = parseFtpUrl(url)!!
        assertEquals(2121, target.port)
        assertTrue(target.useTls)
        assertEquals("/a.mp3", target.remotePath)
    }

    @Test
    fun `匿名 FTP 没有 userinfo`() {
        val url = ftpUrlOf(profile(user = "", pass = ""), "/")
        assertEquals("ftp://nas.local/", url)
        val target = parseFtpUrl(url)!!
        assertEquals("", target.user)
        assertEquals("/", target.remotePath)
    }

    @Test
    fun `非法地址返回 null`() {
        assertNull(parseFtpUrl("http://nas.local/a.mp3"))
        assertNull(parseFtpUrl("ftp:///a.mp3"))
        assertNull(parseFtpUrl("ftp://nas.local:abc/a.mp3"))
    }

    @Test
    fun `serviceKey 不含密码，同账号共用一个连接`() {
        val a = parseFtpUrl("ftp://alice:one@nas.local/a.mp3")!!
        val b = parseFtpUrl("ftp://alice:two@nas.local:21/b.mp3")!!
        assertEquals(a.serviceKey, b.serviceKey)
        assertFalse(a.serviceKey.contains("one"))
    }
}