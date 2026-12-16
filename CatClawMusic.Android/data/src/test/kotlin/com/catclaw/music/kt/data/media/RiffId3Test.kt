package com.catclaw.music.kt.data.media

import com.catclaw.music.kt.data.lyrics.AudioTagLyrics
import com.catclaw.music.kt.data.lyrics.TagFixtures
import java.io.File
import java.io.InputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.util.Collections
import kotlin.concurrent.thread
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * WAV/AIFF 的 ID3v2 chunk（Mp3tag/Foobar2000/Picard 写入路径）：
 * 本地按块表跳过 data/SSND 找 USLT/APIC；远程按 Range 只取 ID3 块，不下载整首音频。
 */
class RiffId3Test {

    private val lyrics = "[00:01.00]年轮说\n[00:04.50]一段回忆"

    @Test
    fun `WAV 的 ID3 块在 data 之后且长度奇数时仍读得出内嵌歌词`() {
        val tag = audioTag()
        val wav = wav(
            chunk("fmt ", ByteArray(16)),
            chunk("data", ByteArray(101) { 0x7F }),
            chunk("ID3 ", tag),
            chunk("LIST", ByteArray(8)),
        )
        val file = tempFile("tail.wav", wav)
        assertEquals(lyrics, AudioTagLyrics.read(file.absolutePath))
        assertEquals(lyrics, RiffId3.readFromFile(file.randomAccessFile(), file.length())?.let {
            Id3Lyrics.parse(it)
        })
    }

    @Test
    fun `头部窗口里完整的 WAV ID3 块直接读得到歌词`() {
        val wav = wav(
            chunk("fmt ", ByteArray(16)),
            chunk("ID3 ", audioTag()),
            chunk("data", ByteArray(32)),
        )
        assertEquals(lyrics, AudioTagLyrics.readWindow(wav))
        val file = tempFile("head.wav", wav)
        assertEquals(lyrics, AudioTagLyrics.read(file.absolutePath))
    }

    @Test
    fun `AIFF FORM 的 ID3 块在 SSND 之后也读得出歌词`() {
        val aiff = aiff(
            chunkBe("COMM", ByteArray(18)),
            chunkBe("SSND", ByteArray(33) { 0x22 }),
            chunkBe("ID3 ", audioTag()),
        )
        val file = tempFile("tail.aiff", aiff)
        assertEquals(lyrics, AudioTagLyrics.read(file.absolutePath))
        assertEquals(lyrics, AudioTagLyrics.readWindow(aiff))
    }

    @Test
    fun `没有 ID3 块或损坏块返回 null 不抛异常`() {
        val noId3 = wav(chunk("fmt ", ByteArray(16)), chunk("data", ByteArray(16)))
        assertNull(AudioTagLyrics.read(tempFile("none.wav", noId3).absolutePath))

        val broken = "RIFF".toByteArray() + le32(100) + "WAVE".toByteArray() +
            "data".toByteArray() + le32(0x7FFFFFF0.toInt()) + ByteArray(12)
        assertNull(AudioTagLyrics.read(tempFile("broken.wav", broken).absolutePath))
        assertNull(RiffId3.id3InWindow("RIFF....WAVE".toByteArray()))
    }

    @Test
    fun `完整 ID3v2 正文里的 APIC 可以解出封面字节`() {
        val cover = ByteArray(128) { (it + 1).toByte() }
        val apic = byteArrayOf(0) + "image/png".toByteArray(Charsets.ISO_8859_1) +
            byteArrayOf(0, 3, 0) + cover
        val tag = TagFixtures.id3v2(3, listOf("APIC" to apic))
        val picture = TagPicture.extractFromId3Tag(tag)
        assertNotNull(picture)
        assertEquals("image/png", picture!!.mime)
        assertArrayEquals(cover, picture.bytes)
    }

    @Test
    fun `远程尾部 WAV 的 ID3 直线 Range 取回，不请求音频 data`() {
        val audio = ByteArray(8_192) { (it % 127).toByte() }
        val fmt = chunk("fmt ", ByteArray(16))
        val data = chunk("data", audio)
        val id3 = chunk("ID3 ", audioTag())
        val wav = wav(fmt, data, id3, chunk("LIST", ByteArray(8)))
        val id3HeaderOffset = 12 + fmt.size + data.size
        RangeServer(wav, honorRange = true).use { server ->
            val head = wav.copyOfRange(0, 64)
            val payload = RiffId3.fetchRemotePayload(server.url(), head)
            assertNotNull(payload)
            assertEquals(lyrics, Id3Lyrics.parse(payload!!))
            // 跳过了 8 KB 的 data，只取了 ID3 块头与正文（最多两段小 Range）。
            assertEquals(2, server.ranges.size)
            val starts = server.ranges.map { it.removePrefix("bytes=").substringBefore('-').toInt() }
            assertEquals(listOf(id3HeaderOffset, id3HeaderOffset + 8), starts)
            assertTrue(starts.all { it > 12 + fmt.size + 8 })
        }
    }

    @Test
    fun `远程服务忽略 Range 返回 200 时不把文件开头当尾部标签`() {
        val wav = wav(
            chunk("fmt ", ByteArray(16)),
            chunk("data", ByteArray(4096)),
            chunk("ID3 ", audioTag()),
        )
        RangeServer(wav, honorRange = false).use { server ->
            val head = wav.copyOfRange(0, 64)
            assertNull(RiffId3.fetchRemotePayload(server.url(), head))
        }
    }

    private fun audioTag(): ByteArray =
        TagFixtures.id3v2(3, listOf("USLT" to TagFixtures.usltValue(3, lyrics)))

    private fun tempFile(name: String, bytes: ByteArray): File =
        File(File(System.getProperty("java.io.tmpdir"), "catclaw-riff"), name).also {
            it.parentFile?.mkdirs()
            it.writeBytes(bytes)
        }

    private fun File.randomAccessFile() = java.io.RandomAccessFile(this, "r")

    private fun wav(vararg chunks: ByteArray): ByteArray {
        val body = "WAVE".toByteArray() + chunks.reduce { a, b -> a + b }
        return "RIFF".toByteArray() + le32(body.size) + body
    }

    private fun aiff(vararg chunks: ByteArray): ByteArray {
        val body = "AIFF".toByteArray() + chunks.reduce { a, b -> a + b }
        return "FORM".toByteArray() + be32(body.size) + body
    }

    private fun chunk(id: String, body: ByteArray): ByteArray {
        val header = id.toByteArray(Charsets.ISO_8859_1) + le32(body.size)
        val pad = if (body.size and 1 == 1) byteArrayOf(0) else ByteArray(0)
        return header + body + pad
    }

    private fun chunkBe(id: String, body: ByteArray): ByteArray {
        val header = id.toByteArray(Charsets.ISO_8859_1) + be32(body.size)
        val pad = if (body.size and 1 == 1) byteArrayOf(0) else ByteArray(0)
        return header + body + pad
    }

    private fun le32(value: Int): ByteArray = byteArrayOf(
        value.toByte(), (value ushr 8).toByte(), (value ushr 16).toByte(), (value ushr 24).toByte(),
    )

    private fun be32(value: Int): ByteArray = byteArrayOf(
        (value ushr 24).toByte(), (value ushr 16).toByte(), (value ushr 8).toByte(), value.toByte(),
    )

    /** 只用于断言，复用生产解析器不验证自身。 */
    private object Id3Lyrics {
        fun parse(tag: ByteArray): String? = com.catclaw.music.kt.data.lyrics.Id3v2Tag.lyrics(tag)
    }

    private class RangeServer(
        body: ByteArray,
        private val honorRange: Boolean,
    ) : AutoCloseable {
        private val socket = ServerSocket(0, 16, InetAddress.getByName("127.0.0.1"))
        private val content = body.copyOf()
        val ranges = Collections.synchronizedList(mutableListOf<String>())
        @Volatile
        private var stopped = false

        init {
            thread(isDaemon = true) {
                while (!stopped) {
                    val client = runCatching { socket.accept() }.getOrNull() ?: break
                    runCatching { handle(client) }
                }
            }
        }

        fun url(): String = "http://127.0.0.1:${socket.localPort}/test.wav"

        private fun handle(client: Socket) {
            client.use { s ->
                val input = s.getInputStream()
                var line = readLine(input)
                var range: String? = null
                while (line != null && line.isNotEmpty()) {
                    if (line.startsWith("Range:", ignoreCase = true)) {
                        range = line.substringAfter(':').trim()
                    }
                    line = readLine(input)
                }
                val out = s.getOutputStream()
                if (range != null) ranges += range
                if (honorRange && range != null) {
                    val spec = range.removePrefix("bytes=")
                    val from = spec.substringBefore('-').toInt()
                    val to = spec.substringAfter('-').toInt().coerceAtMost(content.size - 1)
                    val length = to - from + 1
                    out.write(
                        ("HTTP/1.1 206 Partial Content\r\nContent-Length: $length\r\n" +
                            "Content-Range: bytes $from-$to/${content.size}\r\nConnection: close\r\n\r\n")
                            .toByteArray(StandardCharsets.US_ASCII),
                    )
                    out.write(content, from, length)
                } else {
                    out.write(
                        ("HTTP/1.1 200 OK\r\nContent-Length: ${content.size}\r\nConnection: close\r\n\r\n")
                            .toByteArray(StandardCharsets.US_ASCII),
                    )
                    out.write(content)
                }
                out.flush()
            }
        }

        private fun readLine(input: InputStream): String? {
            val out = StringBuilder()
            while (true) {
                val b = input.read()
                if (b < 0) return if (out.isEmpty()) null else out.toString()
                if (b == '\n'.code) return out.toString().trimEnd('\r')
                out.append(b.toChar())
            }
        }

        override fun close() {
            stopped = true
            runCatching { socket.close() }
        }
    }
}
