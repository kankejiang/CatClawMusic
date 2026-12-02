package com.catclaw.music.kt.online

import androidx.room.withTransaction
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.core.netease.MatchCandidate
import com.catclaw.music.kt.core.netease.SongMatcher
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.db.PlaylistDao
import com.catclaw.music.kt.data.db.entity.AlbumEntity
import com.catclaw.music.kt.data.db.entity.ArtistEntity
import com.catclaw.music.kt.data.db.entity.PlaylistEntity
import com.catclaw.music.kt.data.db.entity.SongEntity
import com.catclaw.music.kt.lxmusic.LxPlaylistItem
import com.catclaw.music.kt.lxmusic.LxSong
import com.catclaw.music.kt.lxmusic.store.LxPlaylistLinkStore
import com.catclaw.music.kt.lxmusic.store.LxSongMetaStore
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext

/**
 * 把 LX 的榜单/歌单导入成本地歌单。
 *
 * 与网易云导入同一套策略（见 `NeteasePlaylistImporter`）：
 * - 能按标题+艺术家+时长匹配本地曲目的，直接引用本地 `SongId`；
 * - 否则按 `RemoteId = lx:<source>:<songmid>` 去重复用已入库的在线曲；
 * - 新在线曲的 `FilePath` 写 `lx://<source>/<songmid>`，起播时由 PlayerController 解析直链；
 * - 原始 MusicInfo 存进 `lx_song_meta`，重启后仍可取链；
 * - 来源信息写 `lx_playlist_link`，歌单页据此显示 LX 角标。
 *
 * 整个写入在一个事务里，避免「歌单建了但只进了一半歌」。
 */
@Singleton
class LxPlaylistImporter @Inject constructor(
    private val db: CatClawDatabase,
    private val metaStore: LxSongMetaStore,
    private val linkStore: LxPlaylistLinkStore,
) {

    data class Result(
        val playlistId: Int,
        val playlistName: String,
        val imported: Int,
        val localMatched: Int,
        val onlineAdded: Int,
    )

    suspend fun import(
        source: String,
        item: LxPlaylistItem,
        songs: List<LxSong>,
    ): Result = withContext(Dispatchers.IO) {
        require(songs.isNotEmpty()) { "歌单为空，无法导入" }

        val library = db.libraryDao()
        val playlists = db.playlistDao()

        val matcher = SongMatcher(
            library.localSongRows().map {
                MatchCandidate(it.id, it.title, it.artist, it.durationSeconds)
            },
        )
        val knownRemote = library.remoteKeys().associateBy { it.remoteId }

        var localMatched = 0
        var onlineAdded = 0
        val songIds = ArrayList<Int>(songs.size)
        val artistIds = HashMap<String, Int>()
        val albumIds = HashMap<String, Int>()
        val now = System.currentTimeMillis()

        val playlistId = db.withTransaction {
            for (song in songs) {
                val outcome = resolveSongId(song, library, matcher, knownRemote, artistIds, albumIds, now)
                if (outcome.second) localMatched++
                if (outcome.third) onlineAdded++
                songIds += outcome.first
            }

            val name = uniqueName(playlists, item.name.ifBlank { "LX歌单" })
            val created = playlists.upsert(
                PlaylistEntity(
                    name = name,
                    createdAt = now,
                    updatedAt = now,
                    songCount = songIds.distinct().size,
                ),
            ).toInt()
            playlists.appendAll(created, songIds.distinct())

            linkStore.put(
                localPlaylistId = created,
                source = source,
                externalId = item.id,
                title = name,
                coverUrl = item.coverUrl,
            )
            created
        }

        Result(
            playlistId = playlistId,
            playlistName = db.playlistDao().byId(playlistId)?.name ?: item.name,
            imported = songIds.distinct().size,
            localMatched = localMatched,
            onlineAdded = onlineAdded,
        )
    }

    /**
     * 「加入歌单」弹窗用的可选歌单：过滤掉收藏/最近播放这类系统歌单。
     * 放在这里而不是 ViewModel，是因为架构闸门禁止 UI/VM 直接依赖 DAO。
     */
    suspend fun playlistsForPicker(): List<Pair<Int, String>> = withContext(Dispatchers.IO) {
        db.playlistDao().observePlaylists().first()
            .filterNot { it.isSystem }
            .map { it.id to it.name }
    }

    /**
     * 单曲/多选「加入歌单」：先把 LX 歌曲落进本地曲库（本地匹配优先、remoteId 复用），
     * 再追加到指定歌单。返回实际加入的数量。
     */
    suspend fun addToPlaylist(playlistId: Int, songs: List<LxSong>): Int = withContext(Dispatchers.IO) {
        if (songs.isEmpty()) return@withContext 0
        val library = db.libraryDao()
        val playlists = db.playlistDao()
        val matcher = SongMatcher(
            library.localSongRows().map {
                MatchCandidate(it.id, it.title, it.artist, it.durationSeconds)
            },
        )
        val knownRemote = library.remoteKeys().associateBy { it.remoteId }
        val artistIds = HashMap<String, Int>()
        val albumIds = HashMap<String, Int>()
        val now = System.currentTimeMillis()
        db.withTransaction {
            val ids = ArrayList<Int>(songs.size)
            for (song in songs) {
                ids += resolveSongId(song, library, matcher, knownRemote, artistIds, albumIds, now).first
            }
            playlists.appendAll(playlistId, ids.distinct())
            ids.distinct().size
        }
    }

    /**
     * 让一首 LX 歌曲在本地曲库有一条 Song 记录：本地匹配 → 已入库 remoteId → 新建。
     * @return (songId, 是否命中本地曲目, 是否新建)
     */
    private suspend fun resolveSongId(
        song: LxSong,
        library: com.catclaw.music.kt.data.db.LibraryDao,
        matcher: SongMatcher,
        knownRemote: Map<String, com.catclaw.music.kt.data.db.RemoteSongKey>,
        artistIds: MutableMap<String, Int>,
        albumIds: MutableMap<String, Int>,
        now: Long,
    ): Triple<Int, Boolean, Boolean> {
        metaStore.put(song.remoteId, song.rawJson)

        val local = matcher.match(song.name, song.singer, song.durationSeconds)
        if (local != null) return Triple(local.id, true, false)

        val previous = knownRemote[song.remoteId]
        if (previous != null) return Triple(previous.id, false, false)

        val artistId = artistIds.getOrPut(song.singer) {
            song.singer.takeIf { it.isNotBlank() }?.let { name ->
                library.artistIdByName(name) ?: library.insertArtist(ArtistEntity(name = name)).toInt()
            } ?: 0
        }
        val albumKey = "${song.albumName}|$artistId"
        val albumId = albumIds.getOrPut(albumKey) {
            song.albumName.takeIf { it.isNotBlank() }?.let { title ->
                library.albumIdByTitle(title, artistId)
                    ?: library.insertAlbum(
                        AlbumEntity(
                            title = title,
                            name = title,
                            artist = song.singer,
                            artistId = artistId,
                            coverArtPath = song.img,
                        ),
                    ).toInt()
            } ?: 0
        }
        val newId = library.upsertSong(
            SongEntity(
                title = song.name,
                artistId = artistId,
                albumId = albumId,
                durationSeconds = song.durationSeconds,
                filePath = "lx://${song.source}/${song.songId}",
                dateAdded = now,
                dateModified = now,
                coverArtPath = song.img,
                source = SongSource.WebDAV.ordinal,
                protocol = ProtocolType.WebDAV.ordinal,
                remoteId = song.remoteId,
            ),
        ).toInt()
        return Triple(newId, false, true)
    }

    /** 同名歌单追加序号，不覆盖也不合并（与网易云导入一致）。 */
    private suspend fun uniqueName(dao: PlaylistDao, base: String): String {
        val name = base.trim().ifEmpty { "LX歌单" }
        if (dao.byName(name) == null) return name
        for (index in 2..99) {
            val candidate = "$name（$index）"
            if (dao.byName(candidate) == null) return candidate
        }
        return "$name（${System.currentTimeMillis() % 1000}）"
    }
}
