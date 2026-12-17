package com.catclaw.music.kt.data.library

import android.content.Context
import android.os.Build
import android.provider.MediaStore
import com.catclaw.music.kt.core.diagnostic.AppLog
import androidx.room.withTransaction
import com.catclaw.music.kt.core.library.MediaScanRules
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.entity.AlbumEntity
import com.catclaw.music.kt.data.db.entity.ArtistEntity
import com.catclaw.music.kt.data.db.entity.SongArtistEntity
import com.catclaw.music.kt.data.db.entity.SongEntity
import com.catclaw.music.kt.data.settings.LocalScanSettings
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

data class ScanResult(
    val scanned: Int = 0,
    val inserted: Int = 0,
    val updated: Int = 0,
    val removed: Int = 0,
    val artists: Int = 0,
    val albums: Int = 0,
    val elapsedMs: Long = 0,
)

/**
 * 曲库扫描：两条来源（MediaStore / SAF 手挑文件夹，各按设置开关）→ Songs / Artists / Albums / SongArtists，
 * 按 UQ(FilePath) 去重，并清掉已消失的本地曲目（等价 C# 的 MusicScanner + RemoveStaleSongs）。
 *
 * 全程一次事务 + 批量写入：首扫 616 曲若逐条提交实测要 17 秒，
 * 这里把往返压到常数次。
 */
class LibraryScanner @Inject constructor(
    @ApplicationContext private val context: Context,
    private val db: CatClawDatabase,
    private val dao: LibraryDao,
    private val settings: LocalScanSettings,
    private val fileScanner: FileMusicScanner,
) {

    /**
     * 单文件入库（下载完成 →「加入音乐库」，免整库扫描）。
     * 写入逻辑与 [scanFull] 的写入段一致：拿/建歌手与专辑，再按路径 upsert 歌曲与关联。
     */
    suspend fun importFile(path: String): Int? = withContext(Dispatchers.IO) {
        val track = fileScanner.scanFile(path) ?: return@withContext null
        db.withTransaction {
            val artistName = MediaScanRules.normalizeArtist(track.artistRaw)
            val artistIds = dao.artistNames().associate { it.name to it.id }.toMutableMap()
            val artistId = artistIds[artistName] ?: run {
                val rowId = dao.insertArtist(ArtistEntity(name = artistName))
                val id = if (rowId > 0) rowId.toInt() else dao.artistNames().firstOrNull { it.name == artistName }?.id ?: 0
                artistIds[artistName] = id
                id
            }
            val albumTitle = track.album.ifBlank { MediaScanRules.UNKNOWN_ALBUM }
            val albumIds = dao.albumKeys().associate { (it.title to it.artistId) to it.id }.toMutableMap()
            val albumId = albumIds[albumTitle to artistId] ?: run {
                val id = dao.insertAlbums(
                    listOf(
                        AlbumEntity(
                            title = albumTitle,
                            name = albumTitle,
                            artist = artistName,
                            artistId = artistId,
                            year = track.year,
                            releaseYear = track.year,
                        ),
                    ),
                ).firstOrNull()?.toInt() ?: 0
                albumIds[albumTitle to artistId] = id
                id
            }
            val existing = dao.allLocalSongs().firstOrNull { it.filePath == track.path }
            val entity = SongEntity(
                id = existing?.id ?: 0,
                title = track.title.ifBlank { MediaScanRules.titleFromPath(track.path) },
                artistId = artistId,
                albumId = albumId,
                durationSeconds = MediaScanRules.durationSeconds(track.durationMs),
                filePath = track.path,
                fileSize = track.size,
                bitrate = track.bitrateKbps,
                trackNumber = track.trackNumber,
                year = track.year,
                genre = track.genre,
                dateAdded = existing?.dateAdded ?: (System.currentTimeMillis() / 1000L),
                dateModified = track.dateModified,
                coverArtPath = existing?.coverArtPath,
                lyricsPath = existing?.lyricsPath,
                source = SOURCE_LOCAL,
                protocol = PROTOCOL_NONE,
                mediaStoreId = track.mediaStoreId,
            )
            val songId = if (existing == null) {
                val rowId = dao.insertSongs(listOf(entity)).firstOrNull() ?: 0L
                if (rowId > 0) dao.upsertSongArtists(listOf(SongArtistEntity(songId = rowId.toInt(), artistId = artistId)))
                rowId.toInt()
            } else {
                dao.upsertSong(entity)
                dao.upsertSongArtists(listOf(SongArtistEntity(songId = entity.id, artistId = artistId)))
                entity.id
            }
            songId.takeIf { it > 0 }
        }.also { id ->
            com.catclaw.music.kt.core.diagnostic.AppLog.d("LibraryScan", "importFile ok path=$path id=$id")
        }
    }

    suspend fun scanFull(): ScanResult = withContext(Dispatchers.IO) {
        val startedAt = System.currentTimeMillis()
        com.catclaw.music.kt.core.diagnostic.AppLog.d(
            "LibraryScan", "start mediaStore=${settings.useMediaStore} saf=${settings.useSafScan}",
        )
        // 两条来源合起来才是"这次扫描看到的全部"。裁剪必须拿这个并集当 seen ——
        // 只按 MediaStore 的结果裁剪，会把 SAF 文件夹里那几首判成"文件已消失"而删掉
        val tracks = buildList {
            if (settings.useMediaStore) addAll(queryMediaStore())
            if (settings.useSafScan) addAll(fileScanner.scan(settings.folders()))
        }

        com.catclaw.music.kt.core.diagnostic.AppLog.d(
            "LibraryScan", "queried ${tracks.size} tracks in ${System.currentTimeMillis() - startedAt}ms",
        )
        val result = db.withTransaction {
            val existingSongs = dao.allLocalSongs().associateBy { it.filePath }
            val artistIds = dao.artistNames().associate { it.name to it.id }.toMutableMap()
            val albumIds = dao.albumKeys().associate { (it.title to it.artistId) to it.id }.toMutableMap()

            // ① 歌手：先把新歌手插完，后面算专辑 key 才拿得到真 artistId
            val newArtistNames = LinkedHashSet<String>()
            tracks.map { MediaScanRules.normalizeArtist(it.artistRaw) }.filterTo(newArtistNames) { it !in artistIds }
            val newArtistList = newArtistNames.map { ArtistEntity(name = it) }
            if (newArtistList.isNotEmpty()) {
                dao.insertArtists(newArtistList).forEachIndexed { i, rowId ->
                    artistIds[newArtistList[i].name] = rowId.toInt()
                }
            }

            // ② 专辑：key = (标题, artistId)
            val newAlbumKeys = LinkedHashMap<Pair<String, Int>, AlbumEntity>()
            for (track in tracks) {
                val artistName = MediaScanRules.normalizeArtist(track.artistRaw)
                val artistId = artistIds[artistName] ?: continue
                val key = track.album.ifBlank { MediaScanRules.UNKNOWN_ALBUM } to artistId
                if (key !in albumIds && key !in newAlbumKeys) {
                    newAlbumKeys[key] = AlbumEntity(
                        title = key.first,
                        name = key.first,
                        artist = artistName,
                        artistId = artistId,
                        year = track.year,
                        releaseYear = track.year,
                    )
                }
            }
            val newAlbumList = newAlbumKeys.values.toList()
            if (newAlbumList.isNotEmpty()) {
                dao.insertAlbums(newAlbumList).forEachIndexed { i, rowId ->
                    val e = newAlbumList[i]
                    albumIds[e.title to e.artistId] = rowId.toInt()
                }
            }

            // ③ 歌曲 + 关联表
            val newSongs = mutableListOf<SongEntity>()
            val changedSongs = mutableListOf<SongEntity>()
            val links = mutableListOf<SongArtistEntity>()

            for (track in tracks) {
                val path = track.path
                val artistName = MediaScanRules.normalizeArtist(track.artistRaw)
                val artistId = artistIds[artistName] ?: continue
                val albumTitle = track.album.ifBlank { MediaScanRules.UNKNOWN_ALBUM }
                val albumId = albumIds[albumTitle to artistId] ?: 0
                val existing = existingSongs[path]

                val entity = SongEntity(
                    id = existing?.id ?: 0,
                    title = track.title.ifBlank { MediaScanRules.titleFromPath(path) },
                    artistId = artistId,
                    albumId = albumId,
                    durationSeconds = MediaScanRules.durationSeconds(track.durationMs),
                    filePath = path,
                    fileSize = track.size,
                    bitrate = track.bitrateKbps,
                    trackNumber = track.trackNumber,
                    year = track.year,
                    genre = track.genre,
                    dateAdded = existing?.dateAdded ?: (System.currentTimeMillis() / 1000L),
                    dateModified = track.dateModified,
                    coverArtPath = existing?.coverArtPath,
                    lyricsPath = existing?.lyricsPath,
                    source = SOURCE_LOCAL,
                    protocol = PROTOCOL_NONE,
                    mediaStoreId = track.mediaStoreId,
                )
                if (existing == null) newSongs += entity else changedSongs += entity
                // 已有歌曲 id 已知；新歌曲要等插入后拿 rowId
                if (existing != null) links += SongArtistEntity(songId = entity.id, artistId = artistId)
            }

            val newIds = if (newSongs.isEmpty()) emptyList() else dao.insertSongs(newSongs)
            newSongs.zip(newIds).forEach { (song, rowId) ->
                links += SongArtistEntity(songId = rowId.toInt(), artistId = song.artistId)
            }
            if (links.isNotEmpty()) dao.upsertSongArtists(links)
            if (changedSongs.isNotEmpty()) dao.upsertSongs(changedSongs)

            val seen = tracks.mapTo(HashSet()) { it.path }
            // 扫描一条都没返回时绝不裁剪 —— 否则 seen 是空集，整库都会被判成"文件已消失"而删光。
            // 权限被撤 / MediaProvider 短暂不可用 / 查询异常被吞成空列表，都会走到这条路上。
            val stale = MediaScanRules.stalePaths(
                existingPaths = existingSongs.values.map { it.filePath },
                seenPaths = seen,
                scannedAny = tracks.isNotEmpty(),
            )
            if (stale.isNotEmpty()) {
                dao.deleteSongsByPath(stale)
                dao.pruneSongArtists()
            }

            ScanResult(
                scanned = tracks.size,
                inserted = newSongs.size,
                updated = changedSongs.size,
                removed = stale.size,
                artists = artistIds.size,
                albums = albumIds.size,
            )
        }

        val elapsed = System.currentTimeMillis() - startedAt
        AppLog.i(
            TAG,
            "scan done scanned=${result.scanned} inserted=${result.inserted} updated=${result.updated} " +
                "removed=${result.removed} artists=${result.artists} albums=${result.albums} " +
                "elapsed=${elapsed}ms totalSongs=${dao.songCount()}",
        )
        result.copy(elapsedMs = elapsed)
    }

    private fun queryMediaStore(): List<ScanTrack> {
        // BITRATE 与 GENRE 是 API 30 才加入的 MediaStore 列；Android 10 不能查询，
        // 否则 MediaProvider 会拒绝整个投影。缺的码率留 0（界面按未知处理），流派留空。
        // Android 11+ 的投影与之前完全相同。
        val supportsExtendedColumns = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R
        val projection = buildList {
            addAll(
                listOf(
                    MediaStore.Audio.Media._ID,
                    MediaStore.Audio.Media.TITLE,
                    MediaStore.Audio.Media.ARTIST,
                    MediaStore.Audio.Media.ALBUM,
                    MediaStore.Audio.Media.DURATION,
                    MediaStore.Audio.Media.SIZE,
                    MediaStore.Audio.Media.TRACK,
                    MediaStore.Audio.Media.YEAR,
                    MediaStore.Audio.Media.DATE_MODIFIED,
                ),
            )
            if (supportsExtendedColumns) {
                add(MediaStore.Audio.Media.BITRATE)
                add(MediaStore.Audio.Media.GENRE)
            }
        }.toTypedArray()
        return context.contentResolver.query(
            MediaStore.Audio.Media.EXTERNAL_CONTENT_URI,
            projection,
            "${MediaStore.Audio.Media.IS_MUSIC} != 0",
            null,
            "${MediaStore.Audio.Media.TITLE} ASC",
        )?.use { c ->
            val iId = c.getColumnIndexOrThrow(MediaStore.Audio.Media._ID)
            val iTitle = c.getColumnIndexOrThrow(MediaStore.Audio.Media.TITLE)
            val iArtist = c.getColumnIndexOrThrow(MediaStore.Audio.Media.ARTIST)
            val iAlbum = c.getColumnIndexOrThrow(MediaStore.Audio.Media.ALBUM)
            val iDuration = c.getColumnIndexOrThrow(MediaStore.Audio.Media.DURATION)
            val iSize = c.getColumnIndexOrThrow(MediaStore.Audio.Media.SIZE)
            val iBitrate = if (supportsExtendedColumns) {
                c.getColumnIndexOrThrow(MediaStore.Audio.Media.BITRATE)
            } else {
                -1
            }
            val iTrack = c.getColumnIndexOrThrow(MediaStore.Audio.Media.TRACK)
            val iYear = c.getColumnIndexOrThrow(MediaStore.Audio.Media.YEAR)
            val iGenre = if (supportsExtendedColumns) {
                c.getColumnIndexOrThrow(MediaStore.Audio.Media.GENRE)
            } else {
                -1
            }
            val iModified = c.getColumnIndexOrThrow(MediaStore.Audio.Media.DATE_MODIFIED)

            buildList(c.count) {
                while (c.moveToNext()) {
                    if (c.isNull(iDuration)) continue
                    // 标签缺失（artist 为 null/未知）时，从「歌手 - 歌名」文件名里拆一手
                    val rawTitle = c.getString(iTitle).orEmpty()
                    val rawArtist = if (c.isNull(iArtist)) null else c.getString(iArtist)
                    val split = if (MediaScanRules.normalizeArtist(rawArtist) == MediaScanRules.UNKNOWN_ARTIST) {
                        MediaScanRules.splitArtistAndTitle(rawTitle)
                    } else {
                        null
                    }
                    add(
                        ScanTrack(
                            path = MediaScanRules.contentUri(c.getLong(iId)),
                            mediaStoreId = c.getLong(iId),
                            title = split?.second ?: rawTitle,
                            artistRaw = split?.first ?: rawArtist,
                            album = c.getString(iAlbum).orEmpty(),
                            durationMs = c.getLong(iDuration),
                            size = c.getLong(iSize),
                            bitrateKbps = if (iBitrate >= 0) MediaScanRules.bitrateKbps(c.getInt(iBitrate)) else 0,
                            trackNumber = c.getInt(iTrack),
                            year = c.getInt(iYear),
                            genre = if (iGenre < 0 || c.isNull(iGenre)) null else c.getString(iGenre),
                            dateModified = c.getLong(iModified),
                        ),
                    )
                }
            }
        } ?: emptyList()
    }

    private companion object {
        const val TAG = "CatClawLibrary"
        const val SOURCE_LOCAL = 0
        const val PROTOCOL_NONE = 0
    }
}
