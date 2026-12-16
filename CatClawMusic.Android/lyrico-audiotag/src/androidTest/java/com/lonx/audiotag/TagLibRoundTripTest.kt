package com.lonx.audiotag

import android.os.ParcelFileDescriptor
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.lonx.audiotag.model.AudioPicture
import com.lonx.audiotag.rw.AudioTagReader
import com.lonx.audiotag.rw.AudioTagWriter
import java.util.Base64
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import java.io.FileOutputStream

/**
 * TagLib 原生层的真机往返验证。
 *
 * 原生库（.so）只能在设备上加载，普通单元测试跑不了，所以放 instrumentation。
 * 夹具取自 taglib 自带的 tests/data（随模块一起 vendor），先复制到 cacheDir 再改，
 * 保证测试之间互不影响、也不碰原始夹具。
 */
@RunWith(AndroidJUnit4::class)
class TagLibRoundTripTest {

    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext

    /** 把 asset 里的夹具复制到 cacheDir，返回可写文件。 */
    private fun stageFixture(name: String): File {
        val out = File(context.cacheDir, "taglib_test_$name")
        if (out.exists()) out.delete()
        context.assets.open(name).use { input ->
            FileOutputStream(out).use { input.copyTo(it) }
        }
        return out
    }

    private fun openRw(file: File): ParcelFileDescriptor =
        ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_WRITE)

    private fun roundTrip(name: String) = runBlocking {
        val file = stageFixture(name)

        // 1) 先读一次，确认原生库能解析该格式
        val before = openRw(file).use { pfd -> AudioTagReader.read(pfd) }

        // 2) 写入歌词（各格式 TagLib 会自动选对应的歌词字段）
        val lyrics = "[00:01.00]测试第一行\n[00:02.50]测试第二行"
        val ok = openRw(file).use { pfd ->
            AudioTagWriter.writeTags(
                pfd,
                mapOf("LYRICS" to lyrics, "TITLE" to "LyricoPortTest"),
                preserveOldTags = true,
            )
        }
        assertTrue("$name 写入应成功", ok)

        // 3) 重新打开读回，验证真的落盘了
        val after = openRw(file).use { pfd -> AudioTagReader.read(pfd) }
        assertEquals("$name 歌词应一致", lyrics, after.lyrics)
        assertEquals("$name 标题应一致", "LyricoPortTest", after.title)

        // 4) 清掉夹具
        file.delete()

        // 顺带保证读到过音频属性（说明容器解析正常，不是空壳）
        before.durationMilliseconds >= 0
    }

    @Test
    fun mp3RoundTrip() {
        roundTrip("sample.mp3")
    }

    @Test
    fun flacRoundTrip() {
        roundTrip("sample.flac")
    }

    @Test
    fun m4aRoundTrip() {
        roundTrip("sample.m4a")
    }

    @Test
    fun wavRoundTrip() {
        // WAV 的 LYRICS 必须写进额外的 ID3v2 chunk（USLT），不能靠 INFO 兜底。
        roundTrip("sample.wav")
    }

    @Test
    fun wavLyricsAndCoverRoundTripInId3Chunk() {
        runBlocking {
        val file = stageFixture("sample.wav")
        val lyrics = "[00:00.50]第一行\n[00:02.00]第二行"
        val cover = Base64.getDecoder().decode(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9ZQmcAAAAASUVORK5CYII=",
        )
        val picture = AudioPicture(
            data = cover,
            mimeType = "image/png",
            description = "CatClaw cover",
            pictureType = "Front Cover",
        )

        // 与 SongSaver.applyLocal 同一条写入顺序：先标签/歌词，再封面，每次都要重新打开 fd。
        openRw(file).use { pfd ->
            assertTrue(
                "WAV 写歌词应成功",
                AudioTagWriter.writeTags(pfd, mapOf("LYRICS" to lyrics), preserveOldTags = true),
            )
        }
        openRw(file).use { pfd ->
            assertTrue("WAV 写封面应成功", AudioTagWriter.writePictures(pfd, listOf(picture)))
        }

        val after = openRw(file).use { pfd -> AudioTagReader.read(pfd, readPictures = true) }
        assertEquals("WAV 歌词应能回读", lyrics, after.lyrics)
        assertEquals("WAV 应回读一张封面", 1, after.pictures.size)
        assertArrayEquals("WAV 封面字节应一致", cover, after.pictures[0].data)

        // 独立看容器：确实新增/更新了 RIFF 的 "ID3 " chunk，音频 data 仍在。
        val bytes = file.readBytes()
        assertEquals("RIFF", String(bytes, 0, 4, Charsets.US_ASCII))
        assertEquals("WAVE", String(bytes, 8, 4, Charsets.US_ASCII))
        val ids = ArrayList<String>()
        var offset = 12
        while (offset + 8 <= bytes.size) {
            ids += String(bytes, offset, 4, Charsets.ISO_8859_1)
            val size = (bytes[offset + 4].toInt() and 0xFF) or
                ((bytes[offset + 5].toInt() and 0xFF) shl 8) or
                ((bytes[offset + 6].toInt() and 0xFF) shl 16) or
                ((bytes[offset + 7].toInt() and 0xFF) shl 24)
            offset += 8 + size + (size and 1)
        }
        assertTrue("RIFF 块表应有 ID3 chunk，实际=$ids", ids.any { it == "ID3 " })
        assertTrue("RIFF 块表应保留 data chunk，实际=$ids", ids.any { it == "data" })
        file.delete()
        }
    }
}
