package com.catclaw.music.kt.data.remote

import android.os.SystemClock
import androidx.room.withTransaction
import com.catclaw.music.kt.core.library.MediaScanRules
import com.catclaw.music.kt.core.library.SidecarRules
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.db.entity.SongEntity
import com.catclaw.music.kt.data.ftp.FtpProxyHost
import com.catclaw.music.kt.data.ftp.FtpReader
import com.catclaw.music.kt.data.ftp.ftpUrlOf
import com.catclaw.music.kt.data.ftp.parseFtpUrl
import com.catclaw.music.kt.data.nfs.NfsProxyHost
import com.catclaw.music.kt.data.nfs.NfsReader
import com.catclaw.music.kt.data.nfs.nfsUrlOf
import com.catclaw.music.kt.data.nfs.parseNfsUrl
import com.catclaw.music.kt.data.sftp.SftpProxyHost
import com.catclaw.music.kt.data.sftp.SftpReader
import com.catclaw.music.kt.data.sftp.parseSftpUrl
import com.catclaw.music.kt.data.sftp.sftpUrlOf
import com.catclaw.music.kt.data.smb.percentEncode
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 文件夹型流协议（FTP / SFTP / NFS）的曲库入库：递归列目录 → 挑音频 → 侧车配对 → 批量 upsert。
 *
 * 和 SMB 同一条记账：`FilePath` 存本地 HTTP 代理地址（ExoPlayer 只认 http），
 * `RemoteId` 存带协议的规范地址（ftp:// / sftp:// / nfs://，FTP/SFTP 含凭据 —— 代理只能从它取）；
 * `Source` 记 WebDAV(1)、`Protocol` 记具体协议。侧车封面/歌词也走代理地址。
 */
@Singleton
class StreamDirImporter @Inject constructor(
    private val db: CatClawDatabase,
    private val ftpProxy: FtpProxyHost,
    private val sftpProxy: SftpProxyHost,
    private val nfsProxy: NfsProxyHost,
) {

    data class Result(val listed: Int, val audio: Int, val inserted: Int, val updated: Int, val elapsedMs: Long)

    suspend fun importAll(
        profile: ConnectionProfile,
        onProgress: (SyncProgress) -> Unit = {},
    ): Result = withContext(Dispatchers.IO) {
        val startedAt = SystemClock.elapsedRealtime()
        onProgress(SyncProgress(0, 0))
        val reader = openReader(profile)
        val root = try {
            reader.root()
        } catch (e: Exception) {
            runCatching { reader.close() }
            throw IOException(e.message ?: e.javaClass.simpleName, e)
        }
        val files = try {
            walk(reader, root)
        } finally {
            runCatching { reader.close() }
        }
        val audio = files.filter { !it.isDirectory && MediaScanRules.isAudioFile(it.name) }
        onProgress(SyncProgress(0, audio.size))

        val httpBase = proxyPrefix(profile)
        val imageSidecars = files.filter { !it.isDirectory && SidecarRules.isImageSidecar(it.name) }
        val lyricSidecars = files.filter { !it.isDirectory && SidecarRules.isLyricsSidecar(it.name) }
            .sortedByDescending { it.name.endsWith(".ttml", ignoreCase = true) }
            .associateBy { SidecarRules.sidecarKey(parentOf(it), it.name) }
        val covers = imageSidecars.associateBy { SidecarRules.sidecarKey(parentOf(it), it.name) }
        val dirCovers = SidecarRules.directoryCoverMap(
            files = imageSidecars,
            parentDir = { parentOf(it) },
            fileName = { it.name },
            path = { it.path },
        )

        val library = db.libraryDao()
        val known = library.remoteSongsBySource(SongSource.WebDAV.ordinal).associateBy { it.remoteId }
        var inserted = 0
        var updated = 0
        var done = 0
        val now = System.currentTimeMillis()
        fun urlFor(path: String): String {
            val remote = canonicalUrl(profile, path)
            return httpBase?.let { it + percentEncode(remote) } ?: remote
        }

        db.withTransaction {
            val rows = ArrayList<SongEntity>(audio.size.coerceAtMost(STREAM_IMPORT_BATCH_SIZE))
            for (file in audio) {
                val remote = canonicalUrl(profile, file.path)
                val prev = known[remote]
                if (prev == null) inserted++ else updated++
                val parent = parentOf(file)
                val key = SidecarRules.sidecarKey(parent, file.name)
                val sidecarCoverPath = covers[key]?.path ?: dirCovers[parent]
                val sidecarLyrics = lyricSidecars[key]
                val freshCover = sidecarCoverPath?.let { urlFor(it) }
                val keptLocalCover = prev?.coverArtPath?.takeIf {
                    it.isNotBlank() && !it.startsWith("http://") && !it.startsWith("https://")
                }
                rows += SongEntity(
                    id = prev?.id ?: 0,
                    title = prev?.title?.takeIf { it.isNotBlank() } ?: MediaScanRules.titleFromFileName(file.name),
                    artistId = prev?.artistId ?: 0,
                    albumId = prev?.albumId ?: 0,
                    durationSeconds = prev?.durationSeconds ?: 0,
                    filePath = urlFor(file.path),
                    bitrate = prev?.bitrate ?: 0,
                    trackNumber = prev?.trackNumber ?: 0,
                    year = prev?.year ?: 0,
                    genre = prev?.genre,
                    coverArtPath = freshCover ?: keptLocalCover,
                    lyricsPath = sidecarLyrics?.let { urlFor(it.path) } ?: prev?.lyricsPath,
                    remoteCoverPath = sidecarCoverPath,
                    fileSize = file.size,
                    dateAdded = prev?.dateAdded ?: now,
                    dateModified = now,
                    source = SongSource.WebDAV.ordinal,
                    protocol = profile.protocol.ordinal,
                    remoteId = remote,
                )
                done++
                if (done % PROGRESS_STEP == 0 || done == audio.size) {
                    onProgress(SyncProgress(done, audio.size))
                }
                if (rows.size >= STREAM_IMPORT_BATCH_SIZE) {
                    library.upsertSongs(rows)
                    rows.clear()
                }
            }
            if (rows.isNotEmpty()) library.upsertSongs(rows)
        }
        Result(files.size, audio.size, inserted, updated, SystemClock.elapsedRealtime() - startedAt)
    }

    private fun openReader(profile: ConnectionProfile): StreamReader = when (profile.protocol) {
        ProtocolType.Ftp -> {
            val target = parseFtpUrl(ftpUrlOf(profile, profile.basePath.ifBlank { "/" }))
                ?: throw IOException("FTP 地址无效")
            FtpReader(target)
        }
        ProtocolType.Sftp -> {
            val target = parseSftpUrl(sftpUrlOf(profile, profile.basePath.ifBlank { "/" }))
                ?: throw IOException("SFTP 地址无效")
            SftpReader(target)
        }
        ProtocolType.Nfs -> {
            val target = parseNfsUrl(nfsUrlOf(profile, profile.basePath.ifBlank { "/" }))
                ?: throw IOException("NFS 地址无效")
            NfsReader(target)
        }
        else -> throw IOException("不支持的协议：${profile.protocol}")
    }

    private fun proxyPrefix(profile: ConnectionProfile): String? = when (profile.protocol) {
        ProtocolType.Ftp -> ftpProxy.httpPrefix()
        ProtocolType.Sftp -> sftpProxy.httpPrefix()
        ProtocolType.Nfs -> nfsProxy.httpPrefix()
        else -> null
    }

    private fun canonicalUrl(profile: ConnectionProfile, path: String): String = when (profile.protocol) {
        ProtocolType.Ftp -> ftpUrlOf(profile, path)
        ProtocolType.Sftp -> sftpUrlOf(profile, path)
        ProtocolType.Nfs -> nfsUrlOf(profile, path)
        else -> path
    }

    private fun walk(reader: StreamReader, dir: String, depth: Int = 0): List<RemoteFile> {
        if (depth > MAX_DEPTH) return emptyList()
        val entries = runCatching { reader.list(dir) }.getOrDefault(emptyList())
        return entries.flatMap { entry ->
            if (entry.isDirectory) walk(reader, entry.path, depth + 1) else listOf(entry)
        }
    }

    private fun parentOf(file: RemoteFile): String = MediaScanRules.parentDir(file.path)

    private companion object {
        const val MAX_DEPTH = 8
        const val STREAM_IMPORT_BATCH_SIZE = 500
    }
}