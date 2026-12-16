package com.catclaw.music.kt.data.sync

import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.entity.SongEntity
import java.io.File
import java.io.FileInputStream
import java.io.IOException
import java.io.InputStream
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 「音乐库」同步来源：`Songs` 里 `Source = 0` 的全部本地歌曲（MediaStore 扫进来的 + 手选文件夹 +
 * 下载入库的都算）—— 用户不用再手选一堆本机文件夹。
 *
 * 相对路径取「手机主存储（/storage/emulated/0）下的相对路径」：
 * - 手选文件夹 / 下载入库的歌曲本来就是真实路径，直接截掉主存储前缀；
 * - MediaStore 歌曲是 `content://media/external/audio/media/<id>`，查询 `RELATIVE_PATH + DISPLAY_NAME`
 *   得到同样的 `Music/<歌手>/<歌>.flac` 形态（拿不到就退化成文件名）。
 *
 * 只支持「本机 → NAS」上传（[write] 会抛错，由 [NetworkSyncRunner] 在方向校验时更早拦住）；
 * [delete] 供「释放手机存储空间」在上传成功后删本机文件 + 把歌移出音乐库。
 */
class LibrarySyncTree(
    private val context: Context,
    private val libraryDao: LibraryDao,
    /**
     * 非空时表示「释放手机空间」保留云端索引：删掉手机音频后不删曲库行，
     * 由调用方把该行改成对应 NAS 文件的 WebDAV 云端条目并记录释放清单。
     */
    private val releaseToRemote: (suspend (songId: Int, relativePath: String, size: Long) -> Unit)? = null,
) : SyncTree {

    private data class Entry(
        val relativePath: String,
        /** 原始 `Songs.FilePath`（真实路径或 content URI），删库用 */
        val sourcePath: String,
        val contentUri: Uri?,
        val size: Long,
        val modifiedSeconds: Long,
        val songId: Int,
    )

    private data class MediaMeta(val relativePath: String, val size: Long, val modifiedSeconds: Long)

    private val storageRoot: String =
        Environment.getExternalStorageDirectory().absolutePath.trimEnd('/') + "/"

    @Volatile
    private var entries: Map<String, Entry> = emptyMap()

    override suspend fun list(): List<SyncFileInfo> = withContext(Dispatchers.IO) {
        val out = LinkedHashMap<String, Entry>()
        for (song in libraryDao.allLocalSongs()) {
            val entry = entryOf(song) ?: continue
            val unique = uniqueRelativePath(out, entry.relativePath)
            out[unique] = entry.copy(relativePath = unique)
        }
        entries = out
        out.values.map { SyncFileInfo(relativePath = it.relativePath, size = it.size, modifiedSeconds = it.modifiedSeconds) }
    }

    override suspend fun openRead(relativePath: String): InputStream = withContext(Dispatchers.IO) {
        val entry = entries[relativePath] ?: loadEntry(relativePath)
            ?: throw IOException("音乐库文件不存在: $relativePath")
        val uri = entry.contentUri
        if (uri != null) {
            context.contentResolver.openInputStream(uri) ?: throw IOException("无法读取音乐库文件: $relativePath")
        } else {
            FileInputStream(File(entry.sourcePath))
        }
    }

    /**
     * 「释放手机存储空间」：上传成功后删掉手机上的源文件，并把这首歌转为 NAS 云端条目
     * （没有 releaseToRemote 时仍按旧行为把这首歌移出音乐库）。
     * 系统媒体库里的歌走 `ContentResolver.delete`（可能被 ROM 拒绝，会抛错由引擎记警告）。
     */
    override suspend fun delete(relativePath: String) = withContext(Dispatchers.IO) {
        val entry = entries[relativePath] ?: loadEntry(relativePath)
            ?: throw IOException("音乐库文件不存在: $relativePath")
        val uri = entry.contentUri
        if (uri != null) {
            val rows = context.contentResolver.delete(uri, null, null)
            if (rows <= 0) throw IOException("无法删除系统媒体库文件: $relativePath")
        } else {
            val file = File(entry.sourcePath)
            if (file.exists() && !file.delete()) throw IOException("无法删除本机文件: $relativePath")
        }
        val release = releaseToRemote
        if (release != null) {
            // 不删 Songs 行：把它转成 NAS 云端条目，保留歌名/歌手/专辑和索引，
            // 之后从「全部歌曲」点播会走 WebDAV 流，而不是尝试读已被删掉的本地路径。
            release(entry.songId, relativePath, entry.size)
        } else {
            libraryDao.deleteSongsByPath(listOf(entry.sourcePath))
            runCatching { libraryDao.pruneSongArtists() }
        }
        entries = entries - relativePath
        Unit
    }

    /** 音乐库只作为上传来源；下载回写（NAS → 本机）不支持。 */
    override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo? {
        throw IOException("音乐库来源只支持「本机 → NAS」上传")
    }

    private suspend fun loadEntry(relativePath: String): Entry? {
        list()
        return entries[relativePath]
    }

    private fun entryOf(song: SongEntity): Entry? {
        val path = song.filePath.trim()
        if (path.isEmpty()) return null
        if (path.startsWith("content://")) {
            val uri = Uri.parse(path)
            val meta = mediaMeta(uri) ?: return null
            return Entry(
                relativePath = meta.relativePath,
                sourcePath = path,
                contentUri = uri,
                size = meta.size,
                modifiedSeconds = meta.modifiedSeconds,
                songId = song.id,
            )
        }
        val file = File(path)
        if (!file.isFile) return null
        val raw = if (path.startsWith(storageRoot)) path.substring(storageRoot.length) else file.name
        val relative = sanitize(raw).ifBlank { file.name }
        if (relative.isBlank()) return null
        return Entry(
            relativePath = relative,
            sourcePath = path,
            contentUri = null,
            size = file.length(),
            modifiedSeconds = file.lastModified() / 1000L,
            songId = song.id,
        )
    }

    private fun mediaMeta(uri: Uri): MediaMeta? = runCatching {
        val projection = arrayOf(
            MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.RELATIVE_PATH,
            MediaStore.MediaColumns.SIZE,
            MediaStore.MediaColumns.DATE_MODIFIED,
        )
        context.contentResolver.query(uri, projection, null, null, null)?.use { cursor ->
            if (!cursor.moveToFirst()) return@use null
            val name = cursor.getString(0)?.trim().orEmpty()
            if (name.isEmpty()) return@use null
            val rel = cursor.getString(1).orEmpty().trim().trim('/')
            val raw = if (rel.isEmpty()) name else "$rel/$name"
            val safe = sanitize(raw).ifBlank { name }
            MediaMeta(safe, cursor.getLong(2), cursor.getLong(3))
        }
    }.getOrNull()

    private fun sanitize(raw: String): String =
        raw.replace('\\', '/')
            .split('/')
            .filter { it.isNotBlank() && it != "." && it != ".." }
            .joinToString("/")

    /** 两个不同目录里同名同路径的歌曲不互相覆盖：第二个起在扩展名前加 ` (2)`、` (3)`… */
    private fun uniqueRelativePath(present: Map<String, Entry>, path: String): String {
        if (path !in present) return path
        val slash = path.lastIndexOf('/')
        val dot = path.lastIndexOf('.')
        val hasExt = dot > slash + 1
        val base = if (hasExt) path.substring(0, dot) else path
        val ext = if (hasExt) path.substring(dot) else ""
        var n = 2
        while (true) {
            val candidate = "$base ($n)$ext"
            if (candidate !in present) return candidate
            n++
        }
    }
}
