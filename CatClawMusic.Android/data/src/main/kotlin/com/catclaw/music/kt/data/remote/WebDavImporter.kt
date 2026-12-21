package com.catclaw.music.kt.data.remote

import android.os.SystemClock
import com.catclaw.music.kt.core.library.MediaScanRules
import com.catclaw.music.kt.core.library.SidecarRules
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.db.entity.SongEntity
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import androidx.room.withTransaction
import kotlinx.coroutines.withContext

/**
 * WebDAV / OpenList 曲库入库，字段取法与 C# `NetworkMusicService.Scan.ProcessFileListAsync` 一致：
 * Title = 文件名去扩展名，Artist/Album 留空（远程骨架行，标签要等播放时再读），
 * Duration = 0，RemoteId = 远端路径，FilePath = 可播 URL，
 * 再按「同目录同名」配对侧车歌词（.lrc/.ttml）与侧车封面（同名图 > 目录通用封面）。
 */
@Singleton
class WebDavImporter @Inject constructor(
    private val db: CatClawDatabase,
) {
    data class Result(
        val listed: Int,
        val audio: Int,
        val inserted: Int,
        val updated: Int,
        val elapsedMs: Long,
    )

    suspend fun importAll(
        profile: ConnectionProfile,
        client: WebDavClient = WebDavClient(profile),
        onProgress: (SyncProgress) -> Unit = {},
    ): Result = withContext(Dispatchers.IO) {
        val startedAt = SystemClock.elapsedRealtime()
        // 列目录之前总数未知（页面据此走不定进度），这一步和 C# 一样先探测前缀（/dav、/webdav）与服务器类型，
        // 少了这步，挂在 /dav 下的 NAS 会直接 404
        onProgress(SyncProgress(0, 0))
        val probe = client.test()
        if (!probe.ok) throw IOException(probe.message)
        val all = client.listAll(profile.basePath)
        val audio = all.filter { !it.isDirectory && MediaScanRules.isAudioFile(it.name.ifEmpty { it.path }) }
        onProgress(SyncProgress(0, audio.size))
        // 同目录同时有 .lrc 与 .ttml 时以 .lrc 为准（应用写回的就是 .lrc）；
        // associateBy 后出现的覆盖先出现的，所以把 .ttml 排前面。
        val lyrics = all.filter { isLyricsSidecar(it.name) }
            .sortedByDescending { it.name.endsWith(".ttml", ignoreCase = true) }
            .associateBy { sidecarKey(it) }
        val covers = all.filter { isImageSidecar(it.name) }.associateBy { sidecarKey(it) }
        // 只把 cover.jpg / folder.jpg 这类通用名当目录封面；逐曲同名图片只属于那首歌，
        // 不能再按父目录合并成一张「全目录共用封面」（否则整个目录的歌都会指向同一张图）。
        val dirCovers = SidecarRules.directoryCoverMap(
            files = all.filter { !it.isDirectory },
            parentDir = { MediaScanRules.parentDir(it.path) },
            fileName = { it.name },
            path = { it.path },
        )

        val library = db.libraryDao()
        val known = library.remoteSongsBySource(SongSource.WebDAV.ordinal).associateBy { it.remoteId }
        var inserted = 0
        var updated = 0
        var done = 0
        val now = System.currentTimeMillis()

        db.withTransaction {
            // 批量 upsert：逐首调 upsertSong 是每首一次独立 DB 操作，
            // 几百上千首时几乎全部时间都耗在反复开游标/编译 SQL 上。
            val rows = ArrayList<SongEntity>(audio.size.coerceAtMost(BATCH_SIZE))
            for (file in audio) {
                val prev = known[file.path]
                if (prev == null) inserted++ else updated++
                val nameNoExt = MediaScanRules.titleFromFileName(file.name)
                val parent = MediaScanRules.parentDir(file.path)
                val sidecarCover = covers["$parent/$nameNoExt"]?.path ?: dirCovers[parent]
                // 应用内封面（补全封面 / 封面匹配的 remote_covers/<id>.*）以及补全过的元数据，
                // 不能因为重新导入被骨架行覆盖；新的同名/目录侧车图出现时仍以 NAS 上的为准。
                val keptLocalCover = prev?.coverArtPath?.takeIf {
                    it.isNotBlank() && !it.startsWith("http://") && !it.startsWith("https://")
                }
                rows += SongEntity(
                        id = prev?.id ?: 0,
                        title = prev?.title?.takeIf { it.isNotBlank() } ?: nameNoExt,
                        artistId = prev?.artistId ?: 0,
                        albumId = prev?.albumId ?: 0,
                        durationSeconds = prev?.durationSeconds ?: 0,
                        filePath = client.streamUrlFor(file.path),
                        fileSize = file.size,
                        bitrate = prev?.bitrate ?: 0,
                        trackNumber = prev?.trackNumber ?: 0,
                        year = prev?.year ?: 0,
                        genre = prev?.genre,
                        dateAdded = prev?.dateAdded ?: now,
                        dateModified = now,
                        // 封面列存的是 **URL**，不是远端路径 —— 与 Subsonic / 猫爪服务器两个导入器一致
                        // （`SubsonicImporter` 写 `track.coverArtUrl`、`CatClawServerImporter` 写 `assetUrl(...)`）。
                        // 这条以前写的是 `file.path`（音频自己的远端路径）：`CoverTile` 只认 http(s) 直链或本地文件，
                        // 于是 WebDAV 曲目的封面永远显示首字母。`remoteCoverPath` 那列仍存远端路径，两者分工不变
                        coverArtPath = sidecarCover?.let { client.streamUrlFor(it) } ?: keptLocalCover,
                        lyricsPath = lyrics["$parent/$nameNoExt"]?.let { client.streamUrlFor(it.path) } ?: prev?.lyricsPath,
                    source = SongSource.WebDAV.ordinal,
                    protocol = profile.protocol.ordinal,
                    remoteId = file.path,
                    remoteCoverPath = sidecarCover,
                )
                done++
                if (done % PROGRESS_STEP == 0 || done == audio.size) {
                    onProgress(SyncProgress(done, audio.size))
                }
                if (rows.size >= BATCH_SIZE) {
                    library.upsertSongs(rows)
                    rows.clear()
                }
            }
            if (rows.isNotEmpty()) library.upsertSongs(rows)
        }
        Result(
            listed = all.size,
            audio = audio.size,
            inserted = inserted,
            updated = updated,
            elapsedMs = SystemClock.elapsedRealtime() - startedAt,
        )
    }

    // 侧车判定搬去 `:core` 的 SidecarRules（同一份规则将来 SMB 也要用）——
    // 留在这里的话，`:core` 里那个只认 .lrc 的窄规则就会被下一个人接错
    private fun isLyricsSidecar(name: String): Boolean = SidecarRules.isLyricsSidecar(name)

    private fun isImageSidecar(name: String): Boolean = SidecarRules.isImageSidecar(name)

    private fun sidecarKey(file: RemoteFile): String =
        SidecarRules.sidecarKey(MediaScanRules.parentDir(file.path), file.name)

    private companion object {
        /**
         * 每次批量 upsert 的行数。
         *
         * 500 是折中：太小则 DB 调用次数还是多；太大则单条 SQL 的绑定变量会超过
         * SQLite 默认上限（999），Room 拆成多条反而更慢。
         */
        const val BATCH_SIZE = 500
    }
}
