package com.catclaw.music.kt.data.sync

import android.content.Context
import com.catclaw.music.kt.core.library.MediaScanRules
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.data.library.LibraryScanner
import com.catclaw.music.kt.data.db.sync.NetworkSyncDao
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.db.toModel
import com.catclaw.music.kt.data.settings.LocalScanSettings
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/**
 * 把「同步对配置」变成一次实际的 WebDAV 文件夹同步。
 *
 * 抽成独立单例而不是塞进 ViewModel：以后自动同步的 WorkManager
 * 和前台手动同步必须走同一条路径，避免两套行为。
 */
@Singleton
class NetworkSyncRunner @Inject constructor(
    @ApplicationContext private val context: Context,
    private val syncDao: NetworkSyncDao,
    private val connectionDao: ConnectionDao,
    private val libraryScanner: LibraryScanner,
    private val localScanSettings: LocalScanSettings,
) {

    private val mutex = Mutex()

    suspend fun run(
        pairId: Long,
        direction: SyncDirection? = null,
        deletePolicy: SyncDeletePolicy = SyncDeletePolicy.MIRROR,
    ): SyncReport = mutex.withLock {
        val pair = syncDao.pair(pairId) ?: throw IOException("同步文件夹不存在")
        val profile = connectionDao.byId(pair.connectionId)?.toModel()
            ?: throw IOException("网络连接不存在")
        if (profile.protocol != ProtocolType.WebDAV) {
            throw IOException("当前只支持 WebDAV 同步")
        }
        if (!profile.isEnabled) throw IOException("网络连接已停用")

        val actualDirection = direction ?: when (pair.authority) {
            com.catclaw.music.kt.data.db.sync.SyncPairEntity.AUTHORITY_LOCAL ->
                SyncDirection.LOCAL_TO_REMOTE
            else -> SyncDirection.REMOTE_TO_LOCAL
        }
        val firstSync = !pair.firstSyncDone
        val known = syncDao.files(pair.id).associateBy { it.relativePath }
        val local = if (pair.localRootUri.startsWith("/")) {
            PathSyncTree(pair.localRootUri)
        } else {
            // 旧版本把 SAF 树 URI 存在这一列；保留兼容，升级后重新选一次文件夹即可走真实路径。
            SafSyncTree(context, pair.localRootUri)
        }
        val remote = WebDavSyncTree(profile, pair.remoteRootPath)

        val outcome = SyncEngine.sync(
            pairId = pair.id,
            direction = actualDirection,
            deletePolicy = deletePolicy,
            firstSync = firstSync,
            local = local,
            remote = remote,
            known = known,
        )
        val report = importDownloadedSongs(pair, outcome.report)

        syncDao.clearFiles(pair.id)
        if (outcome.files.isNotEmpty()) syncDao.upsertFiles(outcome.files)
        syncDao.upsertPair(
            pair.copy(
                // 有失败就不算完成首次基线：下次仍按并集跑，避免把没同步成功的文件误判成删除。
                firstSyncDone = pair.firstSyncDone || outcome.report.failed == 0,
                lastSyncAt = System.currentTimeMillis(),
                lastResult = report.summary,
            ),
        )
        report
    }

    /**
     * 下载完成后把音频文件直接加入本地曲库。
     *
     * 与“本地音乐扫描”共用 [LibraryScanner.importFile]，不另写一套入库逻辑；
     * 同时把同步文件夹加入本地扫描目录，避免用户下次手动扫描时把刚同步的歌当“已消失”裁掉。
     */
    private suspend fun importDownloadedSongs(pair: SyncPairEntity, report: SyncReport): SyncReport {
        val audio = report.downloadedPaths.filter { MediaScanRules.isAudioFile(it) }
        if (audio.isEmpty()) return report

        val root = if (pair.localRootUri.startsWith("/")) {
            pair.localRootUri
        } else {
            SafPathResolver.resolve(context, pair.localRootUri) ?: return report
        }
        localScanSettings.useSafScan = true
        localScanSettings.addFolder(root)

        var ingested = 0
        for (relative in audio) {
            val path = File(root, relative).path
            if (libraryScanner.importFile(path) != null) ingested++
        }
        return report.copy(ingested = ingested)
    }
}
