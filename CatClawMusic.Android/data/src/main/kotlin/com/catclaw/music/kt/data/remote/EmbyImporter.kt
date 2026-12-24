package com.catclaw.music.kt.data.remote

import android.os.SystemClock
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.db.CatClawDatabase
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 把 Emby / Jellyfin 服务器上的音频曲库导进本地 Songs 表。
 *
 * 与 Navidrome 的 [SubsonicImporter] 同一套记账：`Source=WebDAV(1)`，
 * 用 `Protocol=Emby(3)` / `Jellyfin(4)` 区分（取 `profile.protocol`，同一条导入逻辑服务两个协议），
 * `FilePath` 存带 `api_key` 的 stream URL，`RemoteId` 存服务端曲目 Id。
 */
@Singleton
class EmbyImporter @Inject constructor(
    private val db: CatClawDatabase,
) {

    suspend fun importAll(
        profile: ConnectionProfile,
        client: EmbyClient = EmbyClient(profile),
        onProgress: (SyncProgress) -> Unit = {},
    ): MediaServerImportResult = withContext(Dispatchers.IO) {
        val startedAt = SystemClock.elapsedRealtime()
        // 登录 → 翻页拉清单之前总数未知：先报「正在列出」（unknownTotal）
        onProgress(SyncProgress(0, 0))
        val session = client.authenticate()
        val tracks = client.allTracks(session)
        onProgress(SyncProgress(0, tracks.size))
        val (inserted, updated) = upsertMediaServerTracks(db, tracks, profile.protocol, onProgress)
        MediaServerImportResult(
            tracks = tracks.size,
            inserted = inserted,
            updated = updated,
            elapsedMs = SystemClock.elapsedRealtime() - startedAt,
        )
    }
}