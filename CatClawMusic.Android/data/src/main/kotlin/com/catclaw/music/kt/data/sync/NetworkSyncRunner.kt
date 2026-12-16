package com.catclaw.music.kt.data.sync

import android.content.Context
import android.net.Uri
import android.os.Environment
import com.catclaw.music.kt.core.library.MediaScanRules
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.library.LibraryScanner
import com.catclaw.music.kt.data.db.sync.NetworkSyncDao
import com.catclaw.music.kt.data.db.sync.SyncReleasedFileEntity
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.db.toModel
import com.catclaw.music.kt.data.remote.WebDavClient
import com.catclaw.music.kt.data.settings.LocalScanSettings
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import java.io.IOException
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout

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
    private val libraryDao: LibraryDao,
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
    ): SyncReport {
        if (!mutex.tryLock()) {
            throw IOException("已有同步任务正在运行，请稍后再试")
        }
        try {
        val pair = syncDao.pair(pairId) ?: throw IOException("同步文件夹不存在")
        val baseProfile = connectionDao.byId(pair.connectionId)?.toModel()
            ?: throw IOException("网络连接不存在")
        val profile = withContext(Dispatchers.IO) { resolveLanProfile(baseProfile) }
        if (profile.protocol != ProtocolType.WebDAV) {
            throw IOException("当前只支持 WebDAV 同步")
        }
        if (!profile.isEnabled) throw IOException("网络连接已停用")

        val librarySource = pair.isLibrarySource
        val roots = if (librarySource) emptyList() else pair.rootPaths()
        if (!librarySource && roots.isEmpty()) throw IOException("还没有选择本机文件夹")

        val actualDirection = direction ?: when (pair.authority) {
            SyncPairEntity.AUTHORITY_LOCAL -> SyncDirection.LOCAL_TO_REMOTE
            else -> SyncDirection.REMOTE_TO_LOCAL
        }
        if (pair.mode == SyncPairEntity.MODE_TWOWAY) {
            throw IOException("双向同步暂未支持（后端合并引擎待接入）")
        }
        if (librarySource && actualDirection != SyncDirection.LOCAL_TO_REMOTE) {
            throw IOException("音乐库来源只支持「本机 → NAS」方向")
        }
        val firstSync = !pair.firstSyncDone
        val known = syncDao.files(pair.id).associateBy { it.relativePath }
        val mounts = if (librarySource) {
            listOf(buildLibraryMount(pair, profile))
        } else {
            buildMounts(pair, profile, roots)
        }
        // 音乐库只做增量上传：不下载 NAS 上已有的文件，也不按镜像删 NAS 上的文件（避免误删）。
        val effectiveFirstSync = firstSync && !librarySource
        // 安全默认退出自动流程：普通同步（自动/立即同步）只新增、更新和下载，
        // 绝不按手机端缺失删除 NAS；首次同步只合并不删除。删除只留给未来显式清理入口。
        val effectiveDeletePolicy = SyncDeletePolicy.KEEP
        // 云端索引释放只对音乐库来源开放；文件夹来源若遗留了旧开关也一律不自动删原文件。
        val reclaimLocalSpace = pair.freeLocalSpace &&
            actualDirection == SyncDirection.LOCAL_TO_REMOTE &&
            librarySource

        var lastProgress = SyncProgress(phase = SyncPhase.PREPARING)
        onProgress(SyncProgress(phase = SyncPhase.PREPARING, currentPath = pair.remoteRootPath))
        // 分子目录模式第一次同步时 NAS 上还没有这些子目录，先 MKCOL 再列目录。
        // 连接测试必须有上限：DNS/端口不通时不能永远停在“正在准备”。
        try {
            withTimeout(20_000) {
                mounts.forEach { (it.remote as? WebDavSyncTree)?.ensureDirectory() }
            }
        } catch (e: TimeoutCancellationException) {
            throw IOException("连接 NAS 超时（20 秒），请检查网络和 WebDAV 地址")
        }
        val outcome = SyncEngine.sync(
            pairId = pair.id,
            mounts = mounts,
            direction = actualDirection,
            deletePolicy = effectiveDeletePolicy,
            firstSync = effectiveFirstSync,
            freeLocalSpace = reclaimLocalSpace,
            known = known,
            conflictResolver = conflictResolver,
            onProgress = { progress ->
                lastProgress = progress
                onProgress(progress)
            },
        )
        val report = importDownloadedSongs(outcome.report)
        // 如果用户之后手动把某首云端条目下载回手机，释放清单里对应条目不再属于「仅 NAS」。
        report.downloadedFiles.forEach { syncDao.deleteReleased(pair.id, it.relativePath) }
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
        return report
        } finally {
            mutex.unlock()
        }
    }

    /**
     * 本机目录 → 挂载点。合并模式只建一个挂载点；分子目录模式每个目录一个远端子目录。
     */
    private fun buildMounts(
        pair: SyncPairEntity,
        profile: com.catclaw.music.kt.core.model.ConnectionProfile,
        roots: List<String>,
    ): List<SyncMount> {
        val trees = roots.map { rootPath -> filterTree(localTree(rootPath), pair) }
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
                    remote = filterTree(WebDavSyncTree(profile, pair.remoteRootPath), pair),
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
                    remote = filterTree(WebDavSyncTree(profile, remoteRoot), pair),
                    baselinePrefix = "$name/",
                    label = name,
                )
            }
        }
    }

    /**
     * 音乐库来源 → 单个挂载点：本机侧是曲库引擎 [LibrarySyncTree]（列全库本地歌曲），
     * NAS 侧直接是 [pair.remoteRootPath]（不再有“本机文件夹”这一层）。
     */
    private fun buildLibraryMount(
        pair: SyncPairEntity,
        profile: com.catclaw.music.kt.core.model.ConnectionProfile,
    ): SyncMount {
        val client = WebDavClient(profile)
        val libraryTree = LibrarySyncTree(context, libraryDao) { songId, relativePath, size ->
            val song = libraryDao.songById(songId) ?: throw IOException("云端索引对应歌曲不存在")
            val remotePath = joinRemotePath(pair.remoteRootPath, relativePath)
            val url = client.streamUrlFor(remotePath)
            val now = System.currentTimeMillis()
            // 这是「释放手机空间」的关键：保留曲库索引，把它转成 NAS 云端条目。
            // 之后点播这首歌走 WebDAV 流；没有空的本地占位文件，也不需要重新扫描 NAS。
            libraryDao.upsertSong(
                song.copy(
                    filePath = url,
                    fileSize = size,
                    source = SongSource.WebDAV.ordinal,
                    protocol = profile.protocol.ordinal,
                    remoteId = remotePath,
                    dateModified = now / 1000,
                    lyricsPath = song.lyricsPath?.takeIf {
                        it.startsWith("http://") || it.startsWith("https://")
                    },
                    remoteCoverPath = null,
                ),
            )
            syncDao.upsertReleased(
                SyncReleasedFileEntity(
                    pairId = pair.id,
                    relativePath = relativePath,
                    songId = songId,
                    title = song.title.ifBlank { remotePath.substringAfterLast('/') },
                    size = size,
                    remotePath = remotePath,
                    releasedAt = now,
                ),
            )
        }
        return SyncMount(
            localRoot = "",
            remoteRoot = pair.remoteRootPath,
            local = filterTree(libraryTree, pair),
            remote = filterTree(WebDavSyncTree(profile, pair.remoteRootPath), pair),
            label = "音乐库",
        )
    }

    private fun filterTree(tree: SyncTree, pair: SyncPairEntity): SyncTree {
        if (!pair.audioOnly && !pair.skipHidden) return tree
        return FilteredSyncTree(tree, audioOnly = pair.audioOnly, skipHidden = pair.skipHidden)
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

    /**
     * 家宽常把 DDNS 解析到公网 IPv6，但 Wi-Fi 可能没有 IPv6 路由，于是公网域名只能走 5G，
     * 同步就变成蜂窝上行速度。NAS 在局域网一般会通过 mDNS 广播（例如飞牛是 FNOS.local），
     * 这里在默认域名之外尝试 `.local` 名字，确认解析到内网地址后就用它做同步连接。
     * 不改用户的连接配置，也不要求用户手工改地址。
     */
    private fun resolveLanProfile(profile: ConnectionProfile): ConnectionProfile {
        val host = profile.host
        if (host.isBlank() || host.endsWith(".local", ignoreCase = true) || isIpLiteral(host)) {
            return profile
        }
        val label = host.substringBefore('.')
        val candidates = linkedSetOf<String>()
        if (label.isNotBlank() && !label.equals("localhost", ignoreCase = true)) {
            candidates += "$label.local"
        }
        candidates += "FNOS.local"
        for (candidate in candidates) {
            val addresses = runCatching { InetAddress.getAllByName(candidate) }.getOrNull() ?: continue
            if (addresses.any { it.isPrivateLan() }) {
                return profile.copy(host = candidate)
            }
        }
        return profile
    }

    private fun isIpLiteral(host: String): Boolean =
        host.contains(':') || host.all { it.isDigit() || it == '.' }

    private fun InetAddress.isPrivateLan(): Boolean = when (this) {
        is Inet4Address -> {
            val a = address[0].toInt() and 0xFF
            val b = address[1].toInt() and 0xFF
            a == 10 || (a == 172 && b in 16..31) || (a == 192 && b == 168) || (a == 169 && b == 254)
        }
        is Inet6Address -> {
            val a = address[0].toInt() and 0xFF
            val b = address[1].toInt() and 0xFF
            (a == 0xFC || a == 0xFD) || (a == 0xFE && (b and 0xC0) == 0x80)
        }
        else -> false
    }

    /**
     * 老版本同步对可能保存的是 SAF 的 tree URI。应用已有所有文件访问权限时，
     * 直接走 PathSyncTree，避免每次上传都经过 DocumentFile/ContentResolver 的慢路径。
     * 只转换 primary / 外置存储的 ExternalStorageProvider URI；云盘和其他 provider 保持 SAF。
     */
    private fun localTree(rootPath: String): SyncTree {
        if (rootPath.startsWith("/")) return PathSyncTree(rootPath)
        safToDirectPath(rootPath)?.let { return PathSyncTree(it) }
        return SafSyncTree(context, rootPath)
    }

    private fun safToDirectPath(rootPath: String): String? {
        if (!rootPath.startsWith("content://com.android.externalstorage.documents/tree/")) return null
        val encoded = rootPath.substringAfter("/tree/", "")
        if (encoded.isBlank()) return null
        val decoded = runCatching { Uri.decode(encoded) }.getOrNull() ?: return null
        val parts = decoded.split(':', limit = 2)
        if (parts.size != 2) return null
        val volume = parts[0].ifBlank { "primary" }
        val relative = parts[1]
        val base = when (volume) {
            "primary" -> Environment.getExternalStorageDirectory()
            else -> File("/storage", volume)
        }
        val dir = if (relative.isBlank()) base else File(base, relative)
        return dir.takeIf { it.isDirectory && it.canRead() }?.absolutePath
    }
}
