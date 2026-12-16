package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.sync.NetworkSyncDao
import com.catclaw.music.kt.data.db.sync.SyncReleasedFileEntity
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.db.toModel
import com.catclaw.music.kt.data.remote.WebDavClient
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.withContext

/**
 * 网络同步的 Repository。
 *
 * UI/ViewModel 不直接碰 DAO；以后自动同步换调度器或增加其他协议，
 * 只改这里，不把数据库细节漏进 Compose。
 */
@Singleton
class NetworkSyncRepository @Inject constructor(
    private val syncDao: NetworkSyncDao,
    private val connectionDao: ConnectionDao,
    private val libraryDao: LibraryDao,
    private val runner: NetworkSyncRunner,
) {

    /** 当前可用的 WebDAV 连接；SMB 等协议后续在适配器层扩展。 */
    fun observeWebDavProfiles(): Flow<List<ConnectionProfile>> = connectionDao.observeAll().map { profiles ->
        profiles
            .filter { it.protocol == ProtocolType.WebDAV.ordinal && it.isEnabled }
            .map { it.toModel() }
    }

    fun observePairs(): Flow<List<SyncPairEntity>> = syncDao.observePairs()

    /** 音乐库（Source = 0）歌曲数，供「音乐库」来源展示。 */
    fun observeLocalSongCount(): Flow<Int> = libraryDao.observeLocalSongCount()

    /** 音乐库本地歌曲 Id 集合：UI 层监听「新增歌曲」用，不让 UI 直接依赖 DAO。 */
    fun observeLocalSongIds(): Flow<Set<Int>> =
        libraryDao.observeLocalSongs().map { songs -> songs.mapTo(HashSet(songs.size)) { it.id } }

    suspend fun save(pair: SyncPairEntity): SyncPairEntity {
        if (pair.mode == SyncPairEntity.MODE_TWOWAY) {
            throw IOException("双向同步暂未支持（后端合并引擎待接入）")
        }
        val mode = if (pair.mode == SyncPairEntity.MODE_DOWNLOAD) {
            SyncPairEntity.MODE_DOWNLOAD
        } else {
            SyncPairEntity.MODE_BACKUP
        }
        // 目的决定方向：备份=本机→NAS，下载=NAS→本机。下载不涉及音乐库/释放空间。
        // 释放手机空间保留云端索引只对「音乐库 → NAS」成立；文件夹来源仍保留原文件。
        val normalizedMode = pair.copy(
            mode = mode,
            authority = if (mode == SyncPairEntity.MODE_DOWNLOAD) {
                SyncPairEntity.AUTHORITY_REMOTE
            } else {
                SyncPairEntity.AUTHORITY_LOCAL
            },
            sourceMode = if (mode == SyncPairEntity.MODE_DOWNLOAD) {
                SyncPairEntity.SOURCE_FOLDERS
            } else {
                pair.sourceMode
            },
            freeLocalSpace = pair.freeLocalSpace &&
                mode == SyncPairEntity.MODE_BACKUP &&
                pair.sourceMode == SyncPairEntity.SOURCE_LIBRARY,
            intervalMinutes = if (pair.intervalMinutes in ALLOWED_INTERVALS) {
                pair.intervalMinutes
            } else {
                SyncPairEntity.INTERVAL_DAILY
            },
        )
        val normalized = normalizedMode.withRootPaths(normalizedMode.rootPaths())
        val previous = if (normalized.id > 0) syncDao.pair(normalized.id) else null
        val rootsChanged = previous != null && (
            previous.rootPaths() != normalized.rootPaths() ||
                previous.remoteRootPath != normalized.remoteRootPath ||
                previous.connectionId != normalized.connectionId ||
                previous.layoutMode != normalized.layoutMode ||
                previous.sourceMode != normalized.sourceMode ||
                previous.mode != normalized.mode
            )
        if (rootsChanged) {
            // 换目录/换目的后旧基线与云端条目全部失效；不清掉会让新目录里的文件被当成“远端删除”。
            syncDao.clearFiles(normalized.id)
            syncDao.clearReleased(normalized.id)
        }
        val toSave = if (rootsChanged) {
            normalized.copy(firstSyncDone = false, lastSyncAt = 0, lastResult = null)
        } else {
            normalized
        }
        val id = syncDao.upsertPair(toSave)
        return toSave.copy(id = if (toSave.id > 0) toSave.id else id)
    }

    suspend fun setAuto(pair: SyncPairEntity, enabled: Boolean): SyncPairEntity {
        val updated = pair.copy(autoEnabled = enabled)
        syncDao.upsertPair(updated)
        return updated
    }

    suspend fun delete(pair: SyncPairEntity) {
        syncDao.clearFiles(pair.id)
        syncDao.clearReleased(pair.id)
        syncDao.deletePair(pair.id)
    }

    suspend fun released(pairId: Long): List<SyncReleasedFileEntity> = syncDao.released(pairId)

    suspend fun sync(
        pairId: Long,
        direction: SyncDirection? = null,
        deletePolicy: SyncDeletePolicy = SyncDeletePolicy.KEEP,
        conflictResolver: ConflictResolver? = null,
        onProgress: (SyncProgress) -> Unit = {},
    ): SyncReport = runner.run(
        pairId = pairId,
        direction = direction,
        deletePolicy = deletePolicy,
        conflictResolver = conflictResolver,
        onProgress = onProgress,
    )

    /** NAS 文件夹选择器用：只列子目录，不把文件塞进选择列表。 */
    suspend fun remoteFolders(profile: ConnectionProfile, path: String): List<RemoteFolder> =
        withContext(Dispatchers.IO) {
            val client = WebDavClient(profile)
            val test = client.test()
            if (!test.ok) throw IOException("WebDAV 连接失败: ${test.message}")
            client.list(path)
                .filter { it.isDirectory }
                .sortedBy { it.name.lowercase() }
                .map { RemoteFolder(name = it.name, path = it.path) }
        }

    private companion object {
        val ALLOWED_INTERVALS = setOf(
            SyncPairEntity.INTERVAL_ON_NEW_SONG,
            SyncPairEntity.INTERVAL_DAILY,
            SyncPairEntity.INTERVAL_WEEKLY,
            SyncPairEntity.INTERVAL_MONTHLY,
        )
    }
}

data class RemoteFolder(val name: String, val path: String)
