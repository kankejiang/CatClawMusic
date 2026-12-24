package com.catclaw.music.kt.data.remote

import android.os.SystemClock
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.db.CatClawDatabase
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 把 Plex 服务器上的音乐库导进本地 Songs 表。
 *
 * 与 Emby/Jellyfin/Navidrome 同一套记账：`Source=WebDAV(1)`、`Protocol=Plex(5)`，
 * `FilePath` 存带 `X-Plex-Token` 的 part 直链，`RemoteId` 存 Plex ratingKey。
 */
@Singleton
class PlexImporter @Inject constructor(
    private val db: CatClawDatabase,
) {

    suspend fun importAll(
        profile: ConnectionProfile,
        client: PlexClient = PlexClient(profile),
        onProgress: (SyncProgress) -> Unit = {},
    ): MediaServerImportResult = withContext(Dispatchers.IO) {
        val startedAt = SystemClock.elapsedRealtime()
        onProgress(SyncProgress(0, 0))
        val token = client.resolveToken()
        val music = client.musicSections(token)
        if (music.isEmpty()) {
            throw IOException("这台 Plex 服务器上没有音乐库（或该账号无权访问）")
        }
        val tracks = ArrayList<RemoteTrack>()
        for (section in music) {
            tracks += client.allTracks(section.key, token)
        }
        val distinct = tracks.distinctBy { it.remoteId }
        onProgress(SyncProgress(0, distinct.size))
        val (inserted, updated) = upsertMediaServerTracks(db, distinct, ProtocolType.Plex, onProgress)
        MediaServerImportResult(
            tracks = distinct.size,
            inserted = inserted,
            updated = updated,
            elapsedMs = SystemClock.elapsedRealtime() - startedAt,
        )
    }
}