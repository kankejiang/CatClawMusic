package com.catclaw.music.kt.data.nfs

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class NfsUrlTest {

    @Test
    fun `导出目录多级路径按原样保留，默认端口省略`() {
        val profile = ConnectionProfile(
            name = "nfs",
            protocol = ProtocolType.Nfs,
            host = "nas.local",
            port = 2049,
        )
        val url = nfsUrlOf(profile, "/volume1/music/陈奕迅/淘汰.flac")
        assertEquals("nfs://nas.local/volume1/music/陈奕迅/淘汰.flac", url)
        val target = parseNfsUrl(url)!!
        assertEquals("nas.local", target.host)
        assertEquals(2049, target.port)
        assertEquals("/volume1/music/陈奕迅/淘汰.flac", target.remotePath)
    }

    @Test
    fun `自定义端口与根路径`() {
        val profile = ConnectionProfile(name = "nfs", protocol = ProtocolType.Nfs, host = "10.0.0.9", port = 2050)
        val url = nfsUrlOf(profile, "/")
        assertEquals("nfs://10.0.0.9:2050/", url)
        val target = parseNfsUrl(url)!!
        assertEquals(2050, target.port)
        assertEquals("/", target.remotePath)
    }

    @Test
    fun `路径规范化与拼接`() {
        assertEquals("/a/b", normalizeNfsPath("a/b/"))
        assertEquals("/", normalizeNfsPath(""))
        assertEquals("/music/a.flac", joinNfsPath("/music/", "a.flac"))
        assertEquals("/a.flac", joinNfsPath("/", "a.flac"))
    }

    @Test
    fun `非法地址返回 null`() {
        assertNull(parseNfsUrl("smb://nas.local/a"))
        assertNull(parseNfsUrl("nfs://nas.local:port/a"))
        assertNull(parseNfsUrl("nfs://"))
    }
}