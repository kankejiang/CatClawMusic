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
 * 抽成独立单例而不是塞进 ViewModel：自动同步的 WorkManager 和前台手动同步
 * 必须走同一条路径，避免两套行为。多个本机文件夹在这里归一成挂载点：
 * - 合并模式：一个挂载点，本机侧是 [MergedSyncTree]；
 * - 分子目录模式：每个本机文件夹一个远端子目录，基线用子目录名隔离。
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
        conflictResolver: ConflictResolver? = null,
        onProgress: (SyncProgress) -> Unit = {},
    ): SyncReport = mutex.withLock {
        val pair = syncDao.pair(pairId) ?: throw IOException("同步文件夹不存在")
        val profile = connectionDao.byId(pair.connectionId)?.toModel()
            ?: throw IOException("网络连接不存在")
        if (profile.protocol != ProtocolType.WebDAV) {
            throw IOException("当前只支持 WebDAV 同步")
        }
        if (!profile.isEnabled) throw IOException("网络连接已停用")

        val roots = pair.rootPaths()
        if (roots.isEmpty()) throw IOException("还没有选择本机文件夹")

        val actualDirection = direction ?: when (pair.authority) {
            SyncPairEntity.AUTHORITY_LOCAL -> SyncDirection.LOCAL_TO_REMOTE
            else -> SyncDirection.REMOTE_TO_LOCAL
        }
        val firstSync = !pair.firstSyncDone
        val known = syncDao.files(pair.id).associateBy { it.relativePath }
        val mounts = buildMounts(pair, profile, roots)

        var lastProgress = SyncProgress(phase = SyncPhase.PREPARING)
        onProgress(SyncProgress(phase = SyncPhase.PREPARING, currentPath = pair.remoteRootPath))
        // 分子目录模式第一次同步时 NAS 上还没有这些子目录，先 MKCOL 再列目录。
        mounts.forEach { (it.remote as? WebDavSyncTree)?.ensureDirectory() }
        val outcome = SyncEngine.sync(
            pairId = pair.id,
            mounts = mounts,
            direction = actualDirection,
            deletePolicy = deletePolicy,
            firstSync = firstSync,
            known = known,
            conflictResolver = conflictResolver,
            onProgress = { progress ->
                lastProgress = progress
                onProgress(progress)
            },
        )
        val report = importDownloadedSongs(outcome.report)
        onProgress(lastProgress.copy(phase = SyncPhase.DONE, currentPath = null))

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
     * 本机目录 → 挂载点。合并模式只建一个挂载点；分子目录模式每个目录一个远端子目录。
     */
    private fun buildMounts(
        pair: SyncPairEntity,
        profile: com.catclaw.music.kt.core.model.ConnectionProfile,
        roots: List<String>,
    ): List<SyncMount> {
        val trees = roots.map { rootPath ->
            if (rootPath.startsWith("/")) PathSyncTree(rootPath) else SafSyncTree(context, rootPath)
        }
        return if (roots.size <= 1 || pair.layoutMode != SyncLayout.SUBFOLDERS) {
            val merged = if (trees.size == 1) {
                trees.first()
            } else {
                MergedSyncTree(
                    roots = roots.mapIndexed { index, root ->
                        MergedSyncTree.Root(
                            label = rootDisplayName(root).ifBlank { "Folder ${index + 1}" },
                            tree = trees[index],
                        )
                    },
                )
            }
            listOf(
                SyncMount(
                    // 合并模式新建文件写入第一个目录，和“第一个目录优先”的策略一致。
                    localRoot = roots.first(),
                    remoteRoot = pair.remoteRootPath,
                    local = merged,
                    remote = WebDavSyncTree(profile, pair.remoteRootPath),
                    label = if (roots.size == 1) rootDisplayName(roots.first()) else "",
                    warnings = {
                        (merged as? MergedSyncTree)?.duplicatePaths().orEmpty().map { path ->
                            "本机多个文件夹存在同名文件，已使用第一个目录里的版本：$path"
                        }
                    },
                ),
            )
        } else {
            val names = uniqueSubfolderNames(roots)
            roots.mapIndexed { index, root ->
                val name = names[index]
                val remoteRoot = joinRemotePath(pair.remoteRootPath, name)
                SyncMount(
                    localRoot = root,
                    remoteRoot = remoteRoot,
                    local = trees[index],
                    remote = WebDavSyncTree(profile, remoteRoot),
                    baselinePrefix = "$name/",
                    label = name,
                )
            }
        }
    }

    /**
     * 下载完成后把音频文件直接加入本地曲库。
     *
     * 与“本地音乐扫描”共用 [LibraryScanner.importFile]，不另写一套入库逻辑；
     * 同时把每个同步文件夹加入本地扫描目录，避免用户下次手动扫描时把刚同步的
     * 歌当“已消失”裁掉。多文件夹时按文件所属目录分别解析。
     */
    private suspend fun importDownloadedSongs(report: SyncReport): SyncReport {
        val audio = report.downloadedFiles.filter { MediaScanRules.isAudioFile(it.relativePath) }
        if (audio.isEmpty()) return report

        val rootCache = HashMap<String, String?>()
        var ingested = 0
        for (file in audio) {
            val root = rootCache.getOrPut(file.root) { resolveRoot(file.root) } ?: continue
            localScanSettings.useSafScan = true
            localScanSettings.addFolder(root)
            val rootDir = File(root).canonicalFile
            val target = File(rootDir, file.relativePath).canonicalFile
            if (!target.path.startsWith(rootDir.path + File.separator)) continue
            if (libraryScanner.importFile(target.path) != null) ingested++
        }
        return report.copy(ingested = ingested)
    }

    private fun resolveRoot(root: String): String? {
        if (root.startsWith("/")) return root.takeIf { File(it).isDirectory }
        return SafPathResolver.resolve(context, root)
    }
}
