package com.catclaw.music.kt.data.media

import com.catclaw.music.kt.core.library.AudioTags
import com.catclaw.music.kt.data.lyrics.Id3v2Tag
import com.catclaw.music.kt.data.lyrics.OggTag
import com.catclaw.music.kt.data.lyrics.TagBytes
import com.catclaw.music.kt.data.lyrics.VorbisTag
import java.nio.charset.StandardCharsets
import java.util.regex.Pattern

/**
 * 从「远程文件头部字节」解出标签与时长 —— 远程补元数据的解析层。
 *
 * 为什么不是直接读整首歌：WebDAV/SMB 上一次目录只拿得到文件名与大小，
 * 艺术家、专辑、时长都在文件里。C# 侧靠 TagLib 读头部（256 KB，FLAC 这类再试 2 MB），
 * 安卓没有对位的纯 Java 库，所以按容器自己解 —— 与内嵌歌词那套（[AudioTagLyrics]）同一个思路，
 * 只是这里要的不止歌词。
 *
 * 覆盖范围按「NAS 上远程库的常见格式」定：MP3（ID3v2 + Xing/CBR）、FLAC（Vorbis 注释 + STREAMINFO）、
 * OGG（Vorbis 注释；时长要读最后一包的 granule，头部窗口里没有 ⇒ 留 0）、
 * M4A（`moov` 在头部的 faststart 走 [parse]，在文件尾的走 [parseTail] —— 后者要调用方多 Range 一次）。
 * ID3v1 的数字流派 `(17)` 不查那张 148 项表。解不出就是一切留空，
 * 那首歌会继续留在待补名单里，不会被写坏。
 *
 * 任何一段解坏都只让那个字段留空，不抛异常：这是一次批量回填，一首坏文件不该拖垮整轮。
 */
object AudioHeadTags {

    fun parse(head: ByteArray, fileSize: Long = 0L): AudioTags {
        if (head.size < 4) return AudioTags()
        return when {
            isRiffWave(head) -> fromWav(head)
            isAiff(head) -> fromAiff(head)
            TagBytes.startsWith(head, "ID3") -> fromId3(head, fileSize)
            TagBytes.startsWith(head, "fLaC") -> fromFlac(head)
            TagBytes.startsWith(head, "OggS") -> fromOgg(head)
            Mp4Window.looksLikeMp4(head) -> fromMp4(head)
            else -> fromBareMpeg(head, 0, fileSize)
        }
    }

    /**
     * M4A 的尾部窗口：非 faststart 文件的 `moov` 就在最后，头部窗口里什么标签都没有。
     * 与 [parse] 共用同一套字段映射，只是原子树的落点不同。
     */
    fun parseTail(tail: ByteArray): AudioTags {
        val mp4 = mp4Tags(Mp4Window.scanTail(tail))
        if (mp4 != AudioTags()) return mp4
        // WAV 的 ID3 块（`ID3 `）经常跟在 data 之后，离文件头很远；尾部窗口再捞一次。
        return riffId3AtTail(tail) ?: AudioTags()
    }

    private fun isRiffWave(head: ByteArray): Boolean {
        if (head.size < 12) return false
        val riff = asciiAt(head, 0, "RIFF") || asciiAt(head, 0, "RF64") || asciiAt(head, 0, "BW64")
        return riff && asciiAt(head, 8, "WAVE")
    }

    private fun isAiff(head: ByteArray): Boolean =
        head.size >= 12 && asciiAt(head, 0, "FORM") &&
            (asciiAt(head, 8, "AIFF") || asciiAt(head, 8, "AIFC"))

    private fun asciiAt(bytes: ByteArray, at: Int, text: String): Boolean {
        if (at < 0 || at + text.length > bytes.size) return false
        for (i in text.indices) if (bytes[at + i] != text[i].code.toByte()) return false
        return true
    }

    /**
     * WAV（RIFF/RF64/BW64）：时长只看 `fmt ` 的 byteRate 与 `data` 的声明长度，
     * 不能退到 MP3 帧同步扫描 —— 音频数据里随机的 `FF Ex` 会被当成 MP3 帧，
     * 之前正是这样把 4:26 的 WAV 算成了 43:44。
     *
     * 标签优先读文件头里能碰到的 ID3 块；RIFF LIST/INFO 作为兜底。
     * ID3 在文件尾（很多工具都这么写）由调用方用 [parseTail] 再查一次。
     */
    private fun fromWav(head: ByteArray): AudioTags {
        var byteRate = 0L
        var sampleRate = 0L
        var channels = 0
        var bits = 0
        var blockAlign = 0
        var dataSize = -1L
        var dataSize64: Long? = null
        var title = ""
        var artist: String? = null
        var album = ""
        var genre: String? = null
        var year = 0
        var track = 0
        var cursor = 12
        while (cursor + 8 <= head.size) {
            val id = String(head, cursor, 4, StandardCharsets.ISO_8859_1)
            val size = TagBytes.le32(head, cursor + 4).toLong() and 0xFFFFFFFFL
            val body = cursor + 8
            when {
                id == "ds64" && size >= 16 && body + 16 <= head.size ->
                    dataSize64 = le64(head, body + 8)
                id == "fmt " && size >= 16 && body + 16 <= head.size -> {
                    channels = le16(head, body + 2)
                    sampleRate = TagBytes.le32(head, body + 4).toLong() and 0xFFFFFFFFL
                    byteRate = TagBytes.le32(head, body + 8).toLong() and 0xFFFFFFFFL
                    blockAlign = le16(head, body + 12)
                    bits = le16(head, body + 14)
                }
                id == "data" -> {
                    dataSize = if (size == 0xFFFFFFFFL && dataSize64 != null) dataSize64!! else size
                }
                id == "LIST" && size >= 4 && body + 4 <= head.size && asciiAt(head, body, "INFO") -> {
                    val end = minOf(head.size.toLong(), body + size).toInt()
                    val info = parseInfoChunk(head, body + 4, end.toLong())
                    title = info.title.ifBlank { title }
                    artist = info.artist ?: artist
                    album = info.album.ifBlank { album }
                    genre = info.genre ?: genre
                    year = info.year.takeIf { it > 0 } ?: year
                    track = info.trackNumber.takeIf { it > 0 } ?: track
                }
                (id == "ID3 " || id == "id3 ") && size >= 10 && body + 10 <= head.size -> {
                    val end = minOf(head.size.toLong(), body + size).toInt()
                    val frames = Id3v2Tag.textFrames(head.copyOfRange(body, end))
                    title = frames["TIT2"].orEmpty().ifBlank { title }
                    artist = frames["TPE1"] ?: artist
                    album = frames["TALB"].orEmpty().ifBlank { album }
                    genre = frames["TCON"] ?: genre
                    year = fourDigits(frames["TDRC"] ?: frames["TYER"]).takeIf { it > 0 } ?: year
                    track = frames["TRCK"]?.substringBefore('/')?.trim()?.toIntOrNull()
                        ?.takeIf { it > 0 } ?: track
                }
            }
            // 超过当前窗口的块（尤其巨大的 data）到此为止，后面不再可能落在头部里
            if (size > Int.MAX_VALUE.toLong() || body + size + (size and 1L) > head.size.toLong()) break
            val next = (body + size + (size and 1L)).toInt()
            if (next <= cursor) break
            cursor = next
        }
        val durationMs = wavDurationMs(dataSize, byteRate, sampleRate, channels, bits, blockAlign)
        return AudioTags(
            title = title,
            artist = artist,
            album = album,
            genre = genre,
            durationMs = durationMs,
            bitrateKbps = if (byteRate > 0) (byteRate * 8L / 1000L).toInt() else 0,
            trackNumber = track,
            year = year,
        )
    }

    private fun wavDurationMs(
        dataSize: Long,
        byteRate: Long,
        sampleRate: Long,
        channels: Int,
        bits: Int,
        blockAlign: Int,
    ): Long {
        if (dataSize <= 0) return 0
        if (byteRate > 0) return dataSize * 1000L / byteRate
        if (sampleRate > 0 && blockAlign > 0) return (dataSize / blockAlign) * 1000L / sampleRate
        if (sampleRate > 0 && channels > 0 && bits > 0) {
            val frameBytes = channels * (bits / 8)
            if (frameBytes > 0) return (dataSize / frameBytes) * 1000L / sampleRate
        }
        return 0
    }

    private fun parseInfoChunk(head: ByteArray, from: Int, to: Long): AudioTags {
        var title = ""
        var artist: String? = null
        var album = ""
        var genre: String? = null
        var year = 0
        var track = 0
        var cursor = from
        while (cursor + 8 <= to) {
            val id = String(head, cursor, 4, StandardCharsets.ISO_8859_1)
            val size = TagBytes.le32(head, cursor + 4).toLong() and 0xFFFFFFFFL
            val body = cursor + 8
            if (size < 0 || body + size > to) break
            val raw = head.copyOfRange(body, (body + size).toInt())
            val text = riffText(raw)
            when (id.uppercase()) {
                "INAM" -> title = text
                "IART" -> artist = text.ifBlank { null }
                "IPRD" -> album = text
                "IGNR" -> genre = text.ifBlank { null }
                "ICRD" -> year = fourDigits(text)
                "ITRK" -> track = text.substringBefore('/').trim().toIntOrNull() ?: 0
            }
            val next = (body + size + (size and 1L)).toInt()
            if (next <= cursor) break
            cursor = next
        }
        return AudioTags(title = title, artist = artist, album = album, genre = genre, year = year, trackNumber = track)
    }

    private fun riffText(raw: ByteArray): String {
        val nul = raw.indexOf(0)
        val bytes = if (nul >= 0) raw.copyOfRange(0, nul) else raw
        val utf8 = String(bytes, StandardCharsets.UTF_8).trim()
        if ('\uFFFD' !in utf8) return utf8
        return String(bytes, StandardCharsets.ISO_8859_1).trim()
    }

    /** 尾部窗口里找 RIFF 的 `ID3 ` 块：块头 4 字节 + 小端长度，正文以 `ID3` 开头。 */
    private fun riffId3AtTail(tail: ByteArray): AudioTags? {
        var from = 0
        while (from + 18 <= tail.size) {
            var pos = -1
            var i = from
            while (i + 4 <= tail.size) {
                if (tail[i] == 'I'.code.toByte() && tail[i + 1] == 'D'.code.toByte() &&
                    tail[i + 2] == '3'.code.toByte() && tail[i + 3] == ' '.code.toByte()
                ) {
                    pos = i
                    break
                }
                i++
            }
            if (pos < 0) return null
            val body = pos + 8
            val size = TagBytes.le32(tail, pos + 4).toLong() and 0xFFFFFFFFL
            if (size >= 10 && body + 10 <= tail.size && asciiAt(tail, body, "ID3")) {
                val end = minOf(tail.size.toLong(), body + size).toInt()
                val frames = Id3v2Tag.textFrames(tail.copyOfRange(body, end))
                if (frames.isNotEmpty()) {
                    return AudioTags(
                        title = frames["TIT2"].orEmpty(),
                        artist = frames["TPE1"],
                        album = frames["TALB"].orEmpty(),
                        genre = frames["TCON"],
                        year = fourDigits(frames["TDRC"] ?: frames["TYER"]),
                        trackNumber = frames["TRCK"]?.substringBefore('/')?.trim()?.toIntOrNull() ?: 0,
                    )
                }
            }
            from = pos + 4
        }
        return null
    }

    /**
     * AIFF/AIFC：时长来自 `COMM` 的 numSampleFrames 与 80 位扩展精度采样率。
     * 没有 MPEG 帧可扫，同样不能落进 fromBareMpeg（会拿到假的随机时长）。
     */
    private fun fromAiff(head: ByteArray): AudioTags {
        var title = ""
        var artist: String? = null
        var durationMs = 0L
        var cursor = 12
        while (cursor + 8 <= head.size) {
            val id = String(head, cursor, 4, StandardCharsets.ISO_8859_1)
            val size = TagBytes.be32(head, cursor + 4).toLong() and 0xFFFFFFFFL
            val body = cursor + 8
            if (size < 0 || body + size > head.size) break
            when (id) {
                "COMM" -> if (size >= 18) {
                    val frames = TagBytes.be32(head, body + 2).toLong() and 0xFFFFFFFFL
                    val sampleRate = ieee80(head, body + 8)
                    if (sampleRate > 0) durationMs = (frames * 1000.0 / sampleRate).toLong()
                }
                "NAME" -> title = riffText(head.copyOfRange(body, (body + size).toInt()))
                "AUTH" -> artist = riffText(head.copyOfRange(body, (body + size).toInt())).ifBlank { null }
            }
            val next = (body + size + (size and 1L)).toInt()
            if (next <= cursor) break
            cursor = next
        }
        return AudioTags(title = title, artist = artist, durationMs = durationMs)
    }

    private fun ieee80(bytes: ByteArray, at: Int): Double {
        if (at + 10 > bytes.size) return 0.0
        val exponent = ((bytes[at].toInt() and 0x7F) shl 8) or (bytes[at + 1].toInt() and 0xFF)
        var mantissa = 0.0
        for (i in 0 until 8) mantissa = mantissa * 256.0 + (bytes[at + 2 + i].toInt() and 0xFF)
        if (exponent == 0 && mantissa == 0.0) return 0.0
        val sign = if (bytes[at].toInt() and 0x80 != 0) -1.0 else 1.0
        return sign * mantissa * Math.pow(2.0, (exponent - 16383 - 63).toDouble())
    }

    private fun le16(bytes: ByteArray, at: Int): Int =
        (bytes[at].toInt() and 0xFF) or ((bytes[at + 1].toInt() and 0xFF) shl 8)

    private fun le64(bytes: ByteArray, at: Int): Long {
        var v = 0L
        for (i in 0 until 8) v = v or ((bytes[at + i].toLong() and 0xFF) shl (8 * i))
        return v
    }

    /**
     * M4A：标签与时长都在 `moov` 里。faststart（moov 落在头部窗口）一次就够；
     * moov 在文件尾的要多 Range 一次尾部，走 [parseTail]。
     */
    private fun fromMp4(head: ByteArray): AudioTags = mp4Tags(Mp4Window.scanWindow(head))

    private fun mp4Tags(scan: Mp4Scan): AudioTags = AudioTags(
        title = scan.fields["title"].orEmpty(),
        artist = scan.fields["artist"],
        album = scan.fields["album"].orEmpty(),
        genre = scan.fields["genre"],
        durationMs = scan.durationMs,
        trackNumber = scan.fields["track"]?.substringBefore('/')?.trim()?.toIntOrNull() ?: 0,
        year = fourDigits(scan.fields["date"]),
    )

    /** ID3v2 打在 MP3 上最常见，所以解完文本帧还要接着找第一帧音频拿时长与码率 */
    private fun fromId3(head: ByteArray, fileSize: Long): AudioTags {
        val frames = Id3v2Tag.textFrames(head)
        val base = fromBareMpeg(head, Id3v2Tag.tagSize(head), fileSize)
        return base.copy(
            title = frames["TIT2"].orEmpty(),
            artist = frames["TPE1"],
            album = frames["TALB"].orEmpty(),
            genre = frames["TCON"],
            year = fourDigits(frames["TDRC"] ?: frames["TYER"]),
            trackNumber = frames["TRCK"]?.substringBefore('/')?.trim()?.toIntOrNull() ?: 0,
        )
    }

    private fun fromFlac(head: ByteArray): AudioTags {
        var durationMs = 0L
        var fields: Map<String, String> = emptyMap()
        var cursor = 4
        while (cursor + 4 <= head.size) {
            val last = head[cursor].toInt() and 0x80 != 0
            val type = head[cursor].toInt() and 0x7F
            val size = (head[cursor + 1].toInt() and 0xFF) shl 16 or
                ((head[cursor + 2].toInt() and 0xFF) shl 8) or (head[cursor + 3].toInt() and 0xFF)
            cursor += 4
            if (size < 0 || cursor + size > head.size) break
            when (type) {
                // STREAMINFO：采样率在 bit 80..99，总样本数在 bit 108..143（34 字节定长）
                0 -> if (size >= 34) durationMs = flacDurationMs(head, cursor)
                4 -> fields = VorbisTag.fields(head.copyOfRange(cursor, cursor + size))
            }
            if (last) break
            cursor += size
        }
        return AudioTags(
            title = fields["TITLE"].orEmpty(),
            artist = fields["ARTIST"],
            album = fields["ALBUM"].orEmpty(),
            genre = fields["GENRE"],
            durationMs = durationMs,
            trackNumber = fields["TRACKNUMBER"]?.substringBefore('/')?.trim()?.toIntOrNull() ?: 0,
            year = fourDigits(fields["DATE"]),
        )
    }

    private fun fromOgg(head: ByteArray): AudioTags {
        val packet = OggTag.commentPacket(head) ?: return AudioTags()
        val fields = VorbisTag.fields(packet)
        return AudioTags(
            title = fields["TITLE"].orEmpty(),
            artist = fields["ARTIST"],
            album = fields["ALBUM"].orEmpty(),
            genre = fields["GENRE"],
            // 时长要读最后一页的 granule position，头部窗口里没有 ⇒ 保持 0，这仍是要补的行
            durationMs = 0L,
            trackNumber = fields["TRACKNUMBER"]?.substringBefore('/')?.trim()?.toIntOrNull() ?: 0,
            year = fourDigits(fields["DATE"]),
        )
    }

    /** 裸 MP3（没有 ID3v2）或 ID3v2 之后：从第一帧音频拿时长与码率 */
    private fun fromBareMpeg(head: ByteArray, at: Int, fileSize: Long): AudioTags {
        val frame = MpegAudio.findFrame(head, at) ?: return AudioTags()
        return AudioTags(
            durationMs = MpegAudio.durationMs(head, frame, fileSize, at),
            bitrateKbps = frame.bitrateKbps,
        )
    }

    /** 年份在三种标签里写法都不同（`2005`、`2005-11-01`、`(2005)`），统一取第一段 4 位数字 */
    private val YEAR = Pattern.compile("(\\d{4})")

    private fun fourDigits(raw: String?): Int {
        if (raw.isNullOrBlank()) return 0
        val matcher = YEAR.matcher(raw.trim())
        return if (matcher.find()) matcher.group(1)?.toIntOrNull() ?: 0 else 0
    }

    private fun flacDurationMs(head: ByteArray, blockAt: Int): Long {
        val sampleRate = readBits(head, blockAt, 80, 20)
        val totalSamples = readBits(head, blockAt, 108, 36)
        if (sampleRate <= 0L || totalSamples <= 0L) return 0L
        return totalSamples * 1000L / sampleRate
    }

    /** 大端按位读：FLAC 的 STREAMINFO 把字段横跨字节边界存放 */
    private fun readBits(bytes: ByteArray, blockAt: Int, bitOffset: Int, bitCount: Int): Long {
        var value = 0L
        for (i in 0 until bitCount) {
            val bit = bitOffset + i
            val byteIndex = blockAt + (bit shr 3)
            if (byteIndex >= bytes.size) return 0L
            val bitValue = (bytes[byteIndex].toLong() shr (7 - (bit and 7))) and 1L
            value = (value shl 1) or bitValue
        }
        return value
    }

    /**
     * MPEG Layer-III 帧头与 Xing/CBR 时长。
     *
     * 表都是规范里的固定值（ISO 11172-3 / 13818-3），写错一位就是时长与码率一起偏，
     * 所以每条都有对应的字节级测试。
     */
    private object MpegAudio {

        data class Frame(
            val at: Int,
            val mpeg1: Boolean,
            val mono: Boolean,
            val bitrateKbps: Int,
            val sampleRate: Int,
        ) {
            val samplesPerFrame: Int get() = if (mpeg1) 1152 else 576
        }

        private val BITRATE_V1_L3 = intArrayOf(0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, -1)
        private val BITRATE_V2_L3 = intArrayOf(0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, -1)
        private val SAMPLE_RATE = arrayOf(intArrayOf(44100, 48000, 32000), intArrayOf(22050, 24000, 16000), intArrayOf(11025, 12000, 8000))

        /** 从 at 起最多扫 64 KB 找一个合法帧头；找不到回 null（不是 MP3 或头太短） */
        fun findFrame(head: ByteArray, at: Int): Frame? {
            val limit = minOf(head.size - 4, at + 64 * 1024)
            var i = maxOf(0, at)
            while (i < limit) {
                val frame = frameAt(head, i)
                if (frame != null) return frame
                i++
            }
            return null
        }

        private fun frameAt(head: ByteArray, i: Int): Frame? {
            if (i + 4 > head.size) return null
            val b0 = head[i].toInt() and 0xFF
            val b1 = head[i + 1].toInt() and 0xFF
            val b2 = head[i + 2].toInt() and 0xFF
            val b3 = head[i + 3].toInt() and 0xFF
            if (b0 != 0xFF || b1 and 0xE0 != 0xE0) return null
            // 11 位同步之后依次是：版本 2 位、层 2 位、CRC 1 位 —— 别按整字节切，
            // 这条写错过一次，表现是所有 MP3 都解不出时长
            val versionBits = (b1 shr 3) and 0x03
            if (versionBits == 0x01) return null // 保留值
            val mpeg1 = versionBits == 0x03
            if (((b1 shr 1) and 0x03) != 0x01) return null // 只要 Layer III
            val bitrateIndex = (b2 shr 4) and 0x0F
            val sampleIndex = (b2 shr 2) and 0x03
            if (bitrateIndex == 0x0F || bitrateIndex == 0 || sampleIndex == 0x03) return null
            val rateTable = if (mpeg1) BITRATE_V1_L3 else BITRATE_V2_L3
            val kbps = rateTable[bitrateIndex]
            if (kbps <= 0) return null
            val rates = SAMPLE_RATE[if (mpeg1) 0 else if (versionBits == 0x02) 1 else 2]
            return Frame(
                at = i,
                mpeg1 = mpeg1,
                mono = ((b3 shr 6) and 0x03) == 0x03,
                bitrateKbps = kbps,
                sampleRate = rates[sampleIndex],
            )
        }

        /**
         * 时长优先看 Xing/Info（VBR 的唯一正解），其次用文件字节数按码率推（CBR）。
         * 两者都不成立就回 0 —— 0 会让这首歌继续留在待补名单里，比写一个假时长好。
         *
         * Xing 的字段是**按 flags 依次排列**的：只置了 bytes 位时它就在第 8 字节。
         * 写死偏移会在「只有字节数」的文件上读到 0，这条被测试抓出来过。
         */
        fun durationMs(head: ByteArray, frame: Frame, fileSize: Long, audioBytesStart: Int): Long {
            val xing = xingAt(head, frame)
            if (xing >= 0) {
                val flags = TagBytes.be32(head, xing + 4)
                var cursor = xing + 8
                var frames = -1L
                var bytesField = -1L
                if (flags and 0x01 != 0 && cursor + 4 <= head.size) {
                    frames = TagBytes.be32(head, cursor).toLong()
                    cursor += 4
                }
                if (flags and 0x02 != 0 && cursor + 4 <= head.size) {
                    bytesField = TagBytes.be32(head, cursor).toLong()
                }
                if (frames > 0) return frames * frame.samplesPerFrame * 1000L / frame.sampleRate
                if (bytesField > 0) return millisFromBytes(bytesField, frame)
            }
            if (fileSize <= 0) return 0L
            val audioBytes = (fileSize - maxOf(frame.at, audioBytesStart)).coerceAtLeast(0L)
            if (audioBytes <= 0) return 0L
            return millisFromBytes(audioBytes, frame)
        }

        /** Xing/Info 的位置 = 帧头 4 字节 + side information（版本与声道数决定长度） */
        private fun xingAt(head: ByteArray, frame: Frame): Int {
            val sideInfo = if (frame.mpeg1) { if (frame.mono) 17 else 32 } else { if (frame.mono) 9 else 17 }
            val at = frame.at + 4 + sideInfo
            if (at + 8 > head.size) return -1
            val marker = String(head, at, 4, StandardCharsets.ISO_8859_1)
            return if (marker == "Xing" || marker == "Info") at else -1
        }

        private fun millisFromBytes(bytes: Long, frame: Frame): Long =
            bytes * 8L / frame.bitrateKbps // kbps 的 k 是 1000，与 bit/s 相除正好抵掉
    }
}
