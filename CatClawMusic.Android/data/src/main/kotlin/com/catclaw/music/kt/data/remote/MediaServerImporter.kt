package com.catclaw.music.kt.data.remote

import androidx.room.withTransaction
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.db.entity.AlbumEntity
import com.catclaw.music.kt.data.db.entity.ArtistEntity
import com.catclaw.music.kt.data.db.entity.SongEntity

/** 一次媒体服务器导入（Emby / Jellyfin / Plex）的统计；字段含义与 [SubsonicImporter.Result] 对齐 */
data class MediaServerImportResult(
    val tracks: Int,
    val inserted: Int,
    val updated: Int,
    val elapsedMs: Long,
)

/**
 * 媒体服务器（Subsonic / Emby / Jellyfin / Plex）曲目清单 → 本地 Songs 表的公共落库段。
 *
 * 记账方式与 C# 一致：网络曲的 `Source` 记 WebDAV(1)、用 `Protocol` 区分具体协议，
 * `FilePath` 存带认证参数的 stream URL，`RemoteId` 存服务器曲目 id 作为去重主键。
 *
 * @return Pair(inserted, updated)
 */
internal suspend fun upsertMediaServerTracks(
    db: CatClawDatabase,
    tracks: List<RemoteTrack>,
    protocol: ProtocolType,
    onProgress: (SyncProgress) -> Unit,
): Pair<Int, Int> {
    if (tracks.isEmpty()) return 0 to 0
    val library = db.libraryDao()
    val known = library.remoteKeys().associateBy { it.remoteId }
    val artistIds = HashMap<String, Int>()
    val albumIds = HashMap<String, Int>()
    var inserted = 0
    var updated = 0
    var done = 0
    val now = System.currentTimeMillis()

    db.withTransaction {
        // 批量 upsert：逐首调 upsertSong 是每首一次独立 DB 操作，
        // 613 首实测要 31 秒，几乎全耗在反复开游标/编译 SQL 上。
        val rows = ArrayList<SongEntity>(tracks.size.coerceAtMost(MEDIA_IMPORT_BATCH_SIZE))
        for (track in tracks) {
            if (track.remoteId.isBlank()) continue
            val artistId = artistIds.getOrPut(track.artist) {
                track.artist.takeIf { it.isNotBlank() }?.let { name ->
                    library.artistIdByName(name) ?: library.insertArtist(ArtistEntity(name = name)).toInt()
                } ?: 0
            }
            val albumId = albumIds.getOrPut(track.album) {
                track.album.takeIf { it.isNotBlank() }?.let { title ->
                    library.albumIdByTitle(title, artistId)
                        ?: library.insertAlbum(
                            AlbumEntity(
                                title = title,
                                name = title,
                                artist = track.artist,
                                artistId = artistId,
                                coverArtPath = track.coverArtUrl,
                            ),
                        ).toInt()
                } ?: 0
            }
            val prev = known[track.remoteId]
            if (prev == null) inserted++ else updated++
            rows += SongEntity(
                id = prev?.id ?: 0,
                title = track.title,
                artistId = artistId,
                albumId = albumId,
                durationSeconds = track.durationSeconds,
                filePath = track.streamUrl,
                fileSize = track.sizeBytes,
                bitrate = track.bitrateKbps,
                dateAdded = prev?.dateAdded ?: now,
                dateModified = now,
                coverArtPath = track.coverArtUrl,
                source = SongSource.WebDAV.ordinal,
                protocol = protocol.ordinal,
                remoteId = track.remoteId,
            )
            done++
            if (done % MEDIA_IMPORT_PROGRESS_STEP == 0 || done == tracks.size) {
                onProgress(SyncProgress(done, tracks.size))
            }
            if (rows.size >= MEDIA_IMPORT_BATCH_SIZE) {
                library.upsertSongs(rows)
                rows.clear()
            }
        }
        if (rows.isNotEmpty()) library.upsertSongs(rows)
    }
    return inserted to updated
}

/**
 * 每次批量 upsert 的行数。
 *
 * 500 是折中：太小则 DB 调用次数还是多；太大则单条 SQL 的绑定变量会超过
 * SQLite 默认上限（999），Room 拆成多条反而更慢。
 *
 * 文件私有：同包里 WebDavImporter / SmbImporter 各有自己的 BATCH_SIZE 伴生常量，不能同名。
 */
private const val MEDIA_IMPORT_BATCH_SIZE = 500

/** 每导入多少首上报一次进度（同上，文件私有避免与同包其它导入器的 PROGRESS_STEP 撞名） */
private const val MEDIA_IMPORT_PROGRESS_STEP = 20