package com.catclaw.music.kt.data.remote

import java.net.Socket
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 通用文件夹型流协议代理测试：用假读取器打真 socket，验证 FTP/SFTP/NFS 共用的
 * Range/206、404/400/405 与连接复用语义。
 */
class RemoteStreamProxyTest {

    private val payload = ByteArray(300_000) { (it % 251).toByte() }
    private var opened = 0
    private var proxy: RemoteStreamProxy? = null

    private inner class FakeReader : StreamReader {
        override fun root(): String = "/music"

        override fun list(remotePath: String): List<RemoteFile> = emptyList()

        override fun fileSize(remotePath: String): Long =
            if (remotePath.endsWith("missing.mp3")) -1 else payload.size.toLong()

        override fun read(remotePath: String, offset: Long, buffer: ByteArray, count: Int): Int {
            if (offset >= payload.size) return 0
            val n = minOf(count.toLong(), payload.size - offset).toInt()
            payload.copyInto(buffer, 0, offset.toInt(), offset.toInt() + n)
            return n
        }

        override fun close() = Unit
    }

    private fun start(): RemoteStreamProxy {
        val p = RemoteStreamProxy(
            prefix = "ftp/",
            threadName = "test-ftp-proxy",
            parse = { url ->
                if (!url.startsWith("ftp://")) null
                else ProxyLocation(serviceKey = "nas|21|alice", remotePath = "/" + url.substringAfter("ftp://nas/", ""))
            },
            openReader = { opened++; FakeReader() },
        )
        assertTrue("19876..19975 全被占", p.start())
        proxy = p
        return p
    }

    @After
    fun tearDown() {
        proxy?.close()
        proxy = null
    }

    private data class Response(val status: Int, val headers: Map<String, String>, val body: ByteArray)

    private fun get(url: String, range: String? = null): Response {
        val u = url.removePrefix("http://")
        val hostPort = u.substringBefore('/')
        val path = "/" + u.substringAfter('/', "")
        Socket(hostPort.substringBefore(':'), hostPort.substringAfter(':').toInt()).use { s ->
            val req = buildString {
                append("GET ").append(path).append(" HTTP/1.1\r\n")
                append("Host: ").append(hostPort).append("\r\n")
                if (range != null) append("Range: ").append(range).append("\r\n")
                append("\r\n")
            }
            s.getOutputStream().write(req.toByteArray())
            s.getOutputStream().flush()
            val raw = s.getInputStream().readAllBytes()
            val split = indexOfDoubleCrLf(raw)
            val head = String(raw, 0, split, Charsets.US_ASCII).lines()
            val status = head.first().split(' ')[1].toInt()
            val headers = head.drop(1).filter { it.contains(':') }
                .associate { it.substringBefore(':').trim().lowercase() to it.substringAfter(':').trim() }
            return Response(status, headers, raw.copyOfRange(split + 4, raw.size))
        }
    }

    private fun indexOfDoubleCrLf(raw: ByteArray): Int {
        for (i in 0 until raw.size - 3) {
            if (raw[i] == 13.toByte() && raw[i + 1] == 10.toByte() && raw[i + 2] == 13.toByte() && raw[i + 3] == 10.toByte()) return i
        }
        error("no header terminator")
    }

    @Test
    fun `整文件 GET 返回 200 与完整字节`() {
        val p = start()
        val url = p.toHttpUrl("ftp://nas/a.mp3")!!
        val res = get(url)
        assertEquals(200, res.status)
        assertEquals("bytes", res.headers["accept-ranges"])
        assertArrayEquals(payload, res.body)
    }

    @Test
    fun `Range 请求返回 206 与正确切片`() {
        val p = start()
        val url = p.toHttpUrl("ftp://nas/a.mp3")!!
        val res = get(url, "bytes=100-199")
        assertEquals(206, res.status)
        assertEquals("bytes 100-199/${payload.size}", res.headers["content-range"])
        assertEquals("100", res.headers["content-length"])
        assertArrayEquals(payload.copyOfRange(100, 200), res.body)
    }

    @Test
    fun `后缀 Range 与开区间 Range`() {
        val p = start()
        val url = p.toHttpUrl("ftp://nas/a.mp3")!!
        val tail = get(url, "bytes=-50")
        assertEquals(206, tail.status)
        assertArrayEquals(payload.copyOfRange(payload.size - 50, payload.size), tail.body)

        val open = get(url, "bytes=299950-")
        assertEquals(206, open.status)
        assertArrayEquals(payload.copyOfRange(299_950, payload.size), open.body)
    }

    @Test
    fun `文件不存在返回 404`() {
        val p = start()
        assertEquals(404, get(p.toHttpUrl("ftp://nas/missing.mp3")!!).status)
    }

    @Test
    fun `解析不了的地址返回 400`() {
        val p = start()
        val url = "http://127.0.0.1:${p.boundPort}/ftp/${com.catclaw.music.kt.data.smb.percentEncode("http://nas/a.mp3")}"
        assertEquals(400, get(url).status)
    }

    @Test
    fun `httpPrefix 以协议前缀结尾并复用同一个读取器`() {
        val p = start()
        val prefix = p.httpPrefix()!!
        assertTrue(prefix.endsWith("/ftp/"))
        assertEquals(206, get(prefix + com.catclaw.music.kt.data.smb.percentEncode("ftp://nas/a.mp3"), "bytes=0-9").status)
        assertEquals(206, get(prefix + com.catclaw.music.kt.data.smb.percentEncode("ftp://nas/a.mp3"), "bytes=10-19").status)
        assertEquals("同一服务只应打开一次读取器", 1, opened)
    }

    @Test
    fun `未启动时 toHttpUrl 会自行启动`() {
        val p = RemoteStreamProxy("sftp/", "t", { null }, { FakeReader() })
        proxy = p
        assertNotNull(p.toHttpUrl("sftp://nas/a.mp3"))
        assertNull(p.httpPrefix()?.let { null })
    }
}