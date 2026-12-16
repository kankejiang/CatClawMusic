package com.catclaw.music.kt.lyrico.write

import android.content.Context
import android.net.Uri
import android.os.ParcelFileDescriptor
import com.catclaw.music.kt.core.lyrics.Lyrics
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.data.lyrics.LyricsReader
import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsEncoder
import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsFormat
import com.lonx.audiotag.rw.AudioTagReader
import com.lonx.audiotag.rw.AudioTagWriter
import java.io.File
import java.io.IOException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 写回结果。 */
sealed interface LyricsWriteOutcome {
    /** 成功：[text] 是实际写入的歌词文本，[format] 是编码格式 */
    data class Success(
        val text: String,
        val format: LyricoLyricsFormat,
        /** 远程曲没有改 NAS 文件，而是写入了应用内歌词缓存 */
        val remoteApplied: Boolean = false,
        /** 远程曲已成功下载→改标签→上传回 NAS */
        val wroteToRemote: Boolean = false,
        /** 远程写回失败时的原因，便于界面展示 */
        val detail: String? = null,
    ) : LyricsWriteOutcome

    /** 该歌曲不允许写（不支持的路径形态 / 只读文档） */
    data class Unsupported(val reason: String) : LyricsWriteOutcome

    /** 写失败（IO / 标签库报错） */
    data class Failed(val message: String) : LyricsWriteOutcome
}

/**
 * 把歌词写进音频文件内嵌标签。
 *
 * ## 为什么写完还要更新 DB 缓存
 *
 * `LyricsReader.loadFor()` 在「自动」档会**先查 `Lyrics.Content` 缓存**，命中就直接返回。
 * 如果只改文件不更新缓存，播放页拿到的还是旧歌词 —— 表现为「写完了但界面没变」。
 * 所以成功后立刻 `saveText(songId, text)`，让文件与缓存一致。
 *
 * ## 支持范围
 *
 * - 本地文件路径：直接以读写方式打开
 * - `content://` 文档：走 ContentResolver 拿可写 fd（SAF 场景）
 * - WebDAV 远程曲目（http/https）：下载到临时文件 → 改内嵌歌词 → PUT 回原路径；
 *   成功后仍写一层高优先级应用内缓存（[LyricsReader.saveSelected]），避免侧车旧歌词
 *   或网络抖动覆盖刚写回的结果。
 * - SMB 远程曲目：暂不支持回写，退化为仅保存应用内歌词缓存。
 */
class LyricsWriter(
    private val context: Context,
    private val lyricsReader: LyricsReader,
    /** 写入成功后广播，让正在播放的那首歌立刻重载歌词 */
    private val refreshBus: com.catclaw.music.kt.data.lyrics.LyricsRefreshBus,
    private val remoteRewriter: RemoteAudioRewriter,
) {

    suspend fun write(
        song: Song,
        lyrics: Lyrics,
        format: LyricoLyricsFormat = LyricoLyricsFormat.PLAIN,
    ): LyricsWriteOutcome = withContext(Dispatchers.IO) {
        if (lyrics.lines.isEmpty()) {
            return@withContext LyricsWriteOutcome.Failed("没有可写入的歌词")
        }
        val path = song.filePath
        if (path.isBlank()) return@withContext LyricsWriteOutcome.Unsupported("歌曲没有文件路径")

        val text = LyricoLyricsEncoder.encode(lyrics, format)
        if (text.isBlank()) return@withContext LyricsWriteOutcome.Failed("编码后的歌词为空")

        if (isRemoteAudioPath(path)) {
            if (song.id <= 0) return@withContext LyricsWriteOutcome.Failed("歌曲没有曲库 id")
            val rewritten = remoteRewriter.rewrite(path, song.id, "lyrics") { temp ->
                val local = write(song.copy(filePath = temp.absolutePath), lyrics, format)
                if (local !is LyricsWriteOutcome.Success) {
                    val reason = (local as? LyricsWriteOutcome.Failed)?.message
                        ?: (local as? LyricsWriteOutcome.Unsupported)?.reason
                        ?: "本地临时文件写入失败"
                    throw IOException(reason)
                }
            }
            val saved = runCatching { lyricsReader.saveSelected(song.id, text) }.isSuccess
            if (!saved) return@withContext LyricsWriteOutcome.Failed("保存歌词失败")
            refreshBus.notifyChanged(song.id)
            return@withContext when (rewritten) {
                RewriteOutcome.Success -> LyricsWriteOutcome.Success(
                    text,
                    format,
                    remoteApplied = true,
                    wroteToRemote = true,
                )
                is RewriteOutcome.Unsupported, is RewriteOutcome.Failed -> LyricsWriteOutcome.Success(
                    text,
                    format,
                    remoteApplied = true,
                    wroteToRemote = false,
                    detail = (rewritten as? RewriteOutcome.Unsupported)?.reason
                        ?: (rewritten as? RewriteOutcome.Failed)?.message,
                )
            }
        }

        val tagWriteStart = System.currentTimeMillis()
        // 安全写入：写临时副本再原子替换。
        // 这首歌可能正在播放，ExoPlayer 持有同一文件的句柄 —— 原地改会让
        // 播放器读到写了一半的数据，表现为播放卡死（真机反馈需要切歌才能恢复）。
        val wrote = SafeTagWriter.writeSafely(context, path) { pfd ->
            runCatching {
                AudioTagWriter.writeTags(pfd, mapOf(KEY_LYRICS to text), preserveOldTags = true)
            }.getOrElse { false }
        }
        com.catclaw.music.kt.core.diagnostic.AppLog.d(
            "LyricoWrite",
            "writeTags 完成=${wrote} 耗时=${System.currentTimeMillis() - tagWriteStart}ms",
        )

        if (!wrote) return@withContext LyricsWriteOutcome.Failed("标签写入失败（文件可能只读或格式不支持）")

        // 校验：读回内嵌歌词，确认真的落盘了（避免"报成功但其实没写"）
        val readBackStart = System.currentTimeMillis()
        val readBack = SafeTagWriter.readSafely(context, path) { pfd ->
            runCatching { AudioTagReader.read(pfd, readPictures = false).lyrics }.getOrNull()
        }
        com.catclaw.music.kt.core.diagnostic.AppLog.d(
            "LyricoWrite",
            "读回校验 长度=${readBack?.length ?: -1} 耗时=${System.currentTimeMillis() - readBackStart}ms",
        )
        if (readBack.isNullOrBlank() || !readBack.contains(text.lineSequence().first().take(16).trim())) {
            return@withContext LyricsWriteOutcome.Failed("写入后读回校验失败")
        }

        // 同步 DB 缓存，保证播放页立即用新歌词
        runCatching { lyricsReader.saveText(song.id, text) }
        // 再广播一次：播放侧 ViewModel 只在切歌时重载，同 id 需要外部推它一把
        refreshBus.notifyChanged(song.id)

        LyricsWriteOutcome.Success(text, format)
    }


    private companion object {
        /** taglib 侧对「歌词」的统一键名；各格式会映射到 USLT / LYRICS / ©lyr */
        const val KEY_LYRICS = "LYRICS"
    }
}
