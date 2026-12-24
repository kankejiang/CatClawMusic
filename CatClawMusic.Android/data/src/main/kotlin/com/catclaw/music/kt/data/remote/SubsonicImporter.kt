package com.catclaw.music.kt.data.remote

import android.os.SystemClock
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.db.CatClawDatabase
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext

/**
 * 把 Subsonic / Navidrome 服务器上的曲库导进本地 Songs 表。
 * 记账方式与 C# 一致：网络曲的 `Source` 记 WebDAV(1)、用 `Protocol=Navidrome(1)` 区分协议，
 * `FilePath` 存带认证参数的 stream URL，`RemoteId` 存服务器 songId 作为去重主键。
 */
@Singleton
class SubsonicImporter @Inject constructor(
    private val db: CatClawDatabase,
) {
    data class Result(
        val albums: Int,
        val tracks: Int,
        val inserted: Int,
        val updated: Int,
        val elapsedMs: Long,
    )

    suspend fun importAll(
        profile: ConnectionProfile,
        client: SubsonicClient = SubsonicClient(profile),
        onProgress: (SyncProgress) -> Unit = {},
    ): Result = withContext(Dispatchers.IO) {
        val startedAt = SystemClock.elapsedRealtime()
        // 拉到曲目清单之前总数未知；清单到手后按**曲目数**报进度（专辑数不是首数）
        onProgress(SyncProgress(0, 0))
        val refs = client.allAlbums()
        val tracks = fetchTracks(client, refs)
        onProgress(SyncProgress(0, tracks.size))
        val (inserted, updated) = upsertMediaServerTracks(db, tracks, ProtocolType.Navidrome, onProgress)
        Result(
            albums = refs.size,
            tracks = tracks.size,
            inserted = inserted,
            updated = updated,
            elapsedMs = SystemClock.elapsedRealtime() - startedAt,
        )
    }

    /** 逐张专辑取曲目：与 C# 一样限到 8 路并发，别把服务器打满 */
    private suspend fun fetchTracks(
        client: SubsonicClient,
        refs: List<SubsonicClient.AlbumRef>,
    ): List<RemoteTrack> = coroutineScope {
        val gate = Semaphore(PERMIT)
        refs.map { ref ->
            async {
                gate.withPermit { runCatching { client.albumSongs(ref.id) }.getOrDefault(emptyList()) }
            }
        }.awaitAll().flatten().distinctBy { it.remoteId }
    }

    private companion object {
        const val PERMIT = 8
    }
}