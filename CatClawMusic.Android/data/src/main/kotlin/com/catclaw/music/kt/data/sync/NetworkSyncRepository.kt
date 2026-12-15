package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.sync.NetworkSyncDao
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
        // 音乐库来源固定为「本机 → NAS」且不涉及本机文件夹；释放空间只在权威源=本机时才有意义。
        val coerced = when {
            pair.isLibrarySource -> pair.copy(authority = SyncPairEntity.AUTHORITY_LOCAL)
            pair.authority != SyncPairEntity.AUTHORITY_LOCAL -> pair.copy(freeLocalSpace = false)
            else -> pair
        }
        val normalized = coerced.withRootPaths(coerced.rootPaths())
        val previous = if (normalized.id > 0) syncDao.pair(normalized.id) else null
        val rootsChanged = previous != null && (
            previous.rootPaths() != normalized.rootPaths() ||
                previous.remoteRootPath != normalized.remoteRootPath ||
                previous.connectionId != normalized.connectionId ||
                previous.layoutMode != normalized.layoutMode ||
                previous.sourceMode != normalized.sourceMode
            )
        if (rootsChanged) {
            // 换目录后旧基线全部失效；不清掉会让新目录里的文件被当成“远端删除”。
            syncDao.clearFiles(normalized.id)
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
        syncDao.deletePair(pair.id)
    }

    suspend fun sync(
        pairId: Long,
        direction: SyncDirection? = null,
        deletePolicy: SyncDeletePolicy = SyncDeletePolicy.MIRROR,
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
}

data class RemoteFolder(val name: String, val path: String)
