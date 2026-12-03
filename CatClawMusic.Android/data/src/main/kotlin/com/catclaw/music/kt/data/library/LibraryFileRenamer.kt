package com.catclaw.music.kt.data.library

import android.content.Context
import android.media.MediaScannerConnection
import com.catclaw.music.kt.data.db.LibraryDao
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 「把标签写进文件名」：按 `歌手 - 标题.扩展名` 重命名本地音频文件。
 *
 * 只处理真实文件路径；远程 URL / SAF `content://` 明确拒绝（无法安全改名）。
 * 改名成功后同步 Songs.FilePath；同名侧车 `.lrc` 一起改名并同步 LyricsPath，
 * 最后通知 MediaStore 重新扫描，避免相册/文件管理器里还是旧名字。
 */
@Singleton
class LibraryFileRenamer @Inject constructor(
    @ApplicationContext private val context: Context,
    private val dao: LibraryDao,
) {

    sealed interface Result {
        data class Success(
            val newPath: String,
            val newName: String,
            /** false = 文件名本来就符合格式，没有实际改动 */
            val changed: Boolean,
        ) : Result

        data class Failure(val reason: String) : Result
    }

    suspend fun renameToTags(
        songId: Int,
        filePath: String,
        title: String,
        artist: String,
    ): Result {
        if (title.isBlank()) return Result.Failure("标题为空")
        if (filePath.startsWith("http", ignoreCase = true) || filePath.startsWith("content://")) {
            return Result.Failure("该文件不支持重命名")
        }
        val file = File(filePath)
        if (!file.isFile) return Result.Failure("文件不存在")
        val targetName = MediaFileName.build(title, artist, file.extension)
            ?: return Result.Failure("标题无法生成文件名")
        val parent = file.parentFile ?: return Result.Failure("无法定位所在目录")
        val target = File(parent, targetName)
        if (target.absolutePath == file.absolutePath) {
            return Result.Success(filePath, file.name, changed = false)
        }
        if (target.exists()) return Result.Failure("同名文件已存在")

        if (!file.renameTo(target)) return Result.Failure("重命名失败")
        // 侧车歌词跟随改名，否则歌词会“丢”
        val oldLrc = File(parent, file.nameWithoutExtension + ".lrc")
        var newLyricsPath: String? = null
        if (oldLrc.isFile) {
            val newLrc = File(parent, target.nameWithoutExtension + ".lrc")
            if (!newLrc.exists() && oldLrc.renameTo(newLrc)) newLyricsPath = newLrc.absolutePath
        }
        dao.setFilePath(songId, target.absolutePath)
        newLyricsPath?.let { runCatching { dao.setLyricsPath(songId, it) } }
        runCatching {
            MediaScannerConnection.scanFile(context, arrayOf(target.absolutePath), null, null)
        }
        return Result.Success(target.absolutePath, target.name, changed = true)
    }
}

/** 纯函数：标签 → 合法文件名（可单测，不碰文件系统） */
object MediaFileName {

    private val ILLEGAL = Regex("""[\\/:*?"<>|\u0000-\u001F]""")
    private val SPACES = Regex("""\s+""")
    private const val MAX_BASE_LENGTH = 120

    fun sanitize(raw: String): String =
        raw.replace(ILLEGAL, " ")
            .replace(SPACES, " ")
            .trim()
            .trimEnd('.', ' ')

    fun build(title: String, artist: String, extension: String): String? {
        val cleanTitle = sanitize(title)
        if (cleanTitle.isEmpty()) return null
        val cleanArtist = sanitize(artist)
        var base = if (cleanArtist.isEmpty()) cleanTitle else "$cleanArtist - $cleanTitle"
        if (base.length > MAX_BASE_LENGTH) {
            base = base.substring(0, MAX_BASE_LENGTH).trimEnd()
        }
        if (base.isEmpty()) return null
        val ext = extension.trim().trimStart('.')
        return if (ext.isEmpty()) base else "$base.$ext"
    }
}
