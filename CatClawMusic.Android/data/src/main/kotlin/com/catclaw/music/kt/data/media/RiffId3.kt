package com.catclaw.music.kt.data.media

import com.catclaw.music.kt.core.net.RemoteHttp
import java.io.RandomAccessFile
import java.nio.charset.StandardCharsets

/**
 * WAV / AIFF 的 ID3v2 块（RIFF/WAVE 的 `ID3 ` chunk，AIFF 的同名 chunk）。
 *
 * 为什么单独一层：Mp3tag、Foobar2000、MusicBrainz Picard 等都会把 ID3v2 作为额外
 * chunk 插进这些容器（与 MP3 的标签体系一致，能装 APIC / USLT / 同步时间戳）。
 * 但 Android 的 MediaMetadataRetriever 和本端原有的纯 Java 读取器只认「文件头直接是 ID3」
 * 或 FLAC/MP4，因此 WAV/AIFF 的内嵌封面、歌词必须自己顺着容器块找。
 *
 * 本地文件只 seek 读 chunk 表与 ID3 正文；远程文件先用头部窗口走块表，跨过 data/SSND
 * 时按块长直接跳到下一块，再只 Range 取 ID3 chunk —— 不为了一个标签下载整首音频。
 */
internal object RiffId3 {

    enum class Container { WAV, AIFF }

    private const val MAX_ID3_BYTES = 32 * 1024 * 1024L
    private const val MAX_CHUNKS = 96

    fun containerOf(head: ByteArray): Container? {
        if (head.size < 12) return null
        val sig = String(head, 0, 4, StandardCharsets.ISO_8859_1)
        val form = String(head, 8, 4, StandardCharsets.ISO_8859_1)
        return when {
            (sig == "RIFF" || sig == "RF64" || sig == "BW64") && form == "WAVE" -> Container.WAV
            sig == "FORM" && (form == "AIFF" || form == "AIFC") -> Container.AIFF
            else -> null
        }
    }

    /**
     * 在已经取回的字节窗口里找**完整**的 ID3 块正文。
     * 头部窗口里通常能看到较小的 ID3 块；data 块太大跨不过去时返回 null，
     * 由远程调用方按 Range 续走 chunk 表。
     */
    fun id3InWindow(bytes: ByteArray): ByteArray? {
        val container = containerOf(bytes) ?: return null
        var offset = 12
        var guard = 0
        while (offset + 8 <= bytes.size && guard++ < MAX_CHUNKS) {
            val id = String(bytes, offset, 4, StandardCharsets.ISO_8859_1)
            val size = readChunkSize(container, bytes, offset + 4)
            val dataAt = offset + 8
            if (isId3Chunk(id)) {
                if (size < 10 || size > MAX_ID3_BYTES) return null
                if (dataAt + size > bytes.size) return null
                return bytes.copyOfRange(dataAt, (dataAt + size).toInt())
            }
            if (size < 0 || size > Int.MAX_VALUE) return null
            val nextLong = dataAt + size + (size and 1L)
            if (nextLong <= offset || nextLong > Int.MAX_VALUE) return null
            offset = nextLong.toInt()
        }
        return null
    }

    /** 本地文件：按 RIFF/FORM 块表找 ID3，读正文；不读音频 data。 */
    fun readFromFile(raf: RandomAccessFile, fileLength: Long): ByteArray? {
        if (fileLength < 12) return null
        val head = readAt(raf, 0, 12) ?: return null
        val container = containerOf(head) ?: return null
        var offset = 12L
        var ds64DataSize: Long? = null
        var guard = 0
        while (offset + 8 <= fileLength && guard++ < MAX_CHUNKS) {
            val header = readAt(raf, offset, 8) ?: return null
            val id = String(header, 0, 4, StandardCharsets.ISO_8859_1)
            val rawSize = readChunkSize(container, header, 4)
            val dataAt = offset + 8
            if (container == Container.WAV && id == "ds64" && rawSize >= 16) {
                val body = readAt(raf, dataAt, 16)
                if (body != null) ds64DataSize = u64le(body, 8)
            }
            if (isId3Chunk(id)) {
                if (rawSize < 10 || rawSize > MAX_ID3_BYTES) return null
                return readAt(raf, dataAt, rawSize.toInt())
                    ?.takeIf { it.size.toLong() == rawSize && startsWithId3(it) }
            }
            var size = rawSize
            if (container == Container.WAV && id == "data" && rawSize == 0xFFFFFFFFL) {
                size = ds64DataSize ?: return null
            }
            if (size < 0 || size > fileLength) return null
            val next = dataAt + size + (size and 1L)
            if (next <= offset || next > fileLength) return null
            offset = next
        }
        return null
    }

    /**
     * 远程文件：头部窗口走块表；遇到不在窗口里的块头或 ID3 正文，用精确 Range 取。
     * 路径只在已经确认是 RIFF/AIFF 后调用。
     */
    fun fetchRemotePayload(url: String, head: ByteArray): ByteArray? {
        val container = containerOf(head) ?: return null
        var offset = 12L
        var ds64DataSize: Long? = null
        var guard = 0
        while (guard++ < MAX_CHUNKS) {
            val header = if (offset >= 0 && offset + 8 <= head.size) {
                head.copyOfRange(offset.toInt(), offset.toInt() + 8)
            } else {
                fetchRange(url, offset, offset + 7) ?: return null
            }
            if (header.size < 8) return null
            val id = String(header, 0, 4, StandardCharsets.ISO_8859_1)
            val rawSize = readChunkSize(container, header, 4)
            val dataAt = offset + 8
            if (container == Container.WAV && id == "ds64" && rawSize >= 16) {
                val body = if (dataAt + 16 <= head.size) {
                    head.copyOfRange(dataAt.toInt(), dataAt.toInt() + 16)
                } else {
                    fetchRange(url, dataAt, dataAt + 15)
                }
                if (body != null) ds64DataSize = u64le(body, 8)
            }
            if (isId3Chunk(id)) {
                if (rawSize < 10 || rawSize > MAX_ID3_BYTES) return null
                val payload = if (dataAt + rawSize <= head.size) {
                    head.copyOfRange(dataAt.toInt(), (dataAt + rawSize).toInt())
                } else {
                    fetchRange(url, dataAt, dataAt + rawSize - 1)
                }
                return payload?.takeIf { it.size.toLong() == rawSize && startsWithId3(it) }
            }
            var size = rawSize
            if (container == Container.WAV && id == "data" && rawSize == 0xFFFFFFFFL) {
                size = ds64DataSize ?: return null
            }
            if (size < 0 || size > Long.MAX_VALUE / 2) return null
            val next = dataAt + size + (size and 1L)
            if (next <= offset) return null
            offset = next
        }
        return null
    }

    private fun fetchRange(url: String, start: Long, endInclusive: Long): ByteArray? {
        if (start < 0 || endInclusive < start) return null
        val length = endInclusive - start + 1
        if (length <= 0 || length > MAX_ID3_BYTES) return null
        return try {
            val request = RemoteHttp.request(url).newBuilder()
                .header("Accept-Encoding", "identity")
                .header("Range", "bytes=$start-$endInclusive")
                .build()
            RemoteHttp.client.newCall(request).execute().use { response ->
                if (!response.isSuccessful) return null
                // 200 只有在从 0 开始且服务端不认 Range 时才能安全读前 N 字节；否则偏移不可信。
                if (response.code != 206 && !(response.code == 200 && start == 0L)) return null
                val source = response.body?.source() ?: return null
                val out = ByteArray(length.toInt())
                var read = 0
                while (read < out.size) {
                    val n = source.read(out, read, out.size - read)
                    if (n < 0) return null
                    read += n
                }
                out
            }
        } catch (_: Exception) {
            null
        }
    }

    private fun readAt(raf: RandomAccessFile, offset: Long, length: Int): ByteArray? {
        if (offset < 0 || length < 0) return null
        return try {
            raf.seek(offset)
            val out = ByteArray(length)
            raf.readFully(out)
            out
        } catch (_: Exception) {
            null
        }
    }

    private fun isId3Chunk(id: String): Boolean = id.trim().equals("ID3", ignoreCase = true)

    private fun startsWithId3(bytes: ByteArray): Boolean =
        bytes.size >= 3 && bytes[0] == 'I'.code.toByte() &&
            bytes[1] == 'D'.code.toByte() && bytes[2] == '3'.code.toByte()

    private fun readChunkSize(container: Container, bytes: ByteArray, at: Int): Long {
        if (at + 4 > bytes.size) return -1
        return if (container == Container.WAV) u32le(bytes, at) else u32be(bytes, at)
    }

    private fun u32le(bytes: ByteArray, at: Int): Long =
        (bytes[at].toLong() and 0xFF) or
            ((bytes[at + 1].toLong() and 0xFF) shl 8) or
            ((bytes[at + 2].toLong() and 0xFF) shl 16) or
            ((bytes[at + 3].toLong() and 0xFF) shl 24)

    private fun u32be(bytes: ByteArray, at: Int): Long =
        ((bytes[at].toLong() and 0xFF) shl 24) or
            ((bytes[at + 1].toLong() and 0xFF) shl 16) or
            ((bytes[at + 2].toLong() and 0xFF) shl 8) or
            (bytes[at + 3].toLong() and 0xFF)

    private fun u64le(bytes: ByteArray, at: Int): Long {
        var value = 0L
        for (i in 7 downTo 0) value = (value shl 8) or (bytes[at + i].toLong() and 0xFF)
        return value
    }
}
