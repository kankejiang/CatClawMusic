package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.data.db.sync.SyncFileEntity
import java.util.concurrent.CancellationException
import kotlin.coroutines.coroutineContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withContext

/**
 * 单方权威源的文件同步。
 *
 * 幂等规则：
 * - 首次同步只做并集：两边都复制，绝不删除；
 * - 建立基线后，权威源没有的文件才允许按 [SyncDeletePolicy] 删除；
 * - 每个文件独立执行，失败只记入报告，不阻塞其余文件；
 * - 只有成功复制（或用户明确「保留目标」）的文件才更新基线，失败/跳过的下次会重试。
 *
 * 不做双向冲突合并；同名文件只会在手动同步里通过 [ConflictResolver] 询问用户，
 * 自动同步没有界面，按权威源覆盖（与旧行为一致）。
 *
 * 一个同步任务可以包含多个 [SyncMount]：合并模式是一个挂载点（本机侧为
 * [MergedSyncTree]），分子目录模式是多个远端目录互不重叠的挂载点。
 */
object SyncEngine {

    data class Outcome(
        val report: SyncReport,
        val files: List<SyncFileEntity>,
    )

    suspend fun sync(
        pairId: Long,
        mounts: List<SyncMount>,
        direction: SyncDirection,
        deletePolicy: SyncDeletePolicy,
        firstSync: Boolean,
        known: Map<String, SyncFileEntity>,
        conflictResolver: ConflictResolver? = null,
        onProgress: (SyncProgress) -> Unit = {},
    ): Outcome = withContext(Dispatchers.IO) {
        val startedAt = System.currentTimeMillis()
        require(mounts.isNotEmpty()) { "没有可用的同步目录" }
        val syncContext = coroutineContext

        // 1. 列目录。NAS 目录可能很多，先给不确定进度和当前正在读的目录。
        val listed = ArrayList<MountFiles>(mounts.size)
        onProgress(SyncProgress(phase = SyncPhase.LISTING))
        mounts.forEach { mount ->
            coroutineContext.ensureActive()
            onProgress(
                SyncProgress(
                    phase = SyncPhase.LISTING,
                    currentPath = mount.label.ifBlank { mount.remoteRoot },
                ),
            )
            listed += MountFiles(
                mount = mount,
                local = mount.local.list().associateBy { it.relativePath },
                remote = mount.remote.list().associateBy { it.relativePath },
            )
        }

        // 2. 对比并生成操作列表。没有传输的「已一致」文件在这里直接记基线。
        val states = LinkedHashMap<String, SyncFileEntity>()
        val ops = ArrayList<Op>()
        var skipped = 0
        for (mountFiles in listed) {
            plan(
                pairId = pairId,
                mountFiles = mountFiles,
                direction = direction,
                deletePolicy = deletePolicy,
                firstSync = firstSync,
                known = known,
                ops = ops,
                states = states,
                onSkipped = { skipped++ },
            )
        }

        val total = ops.size
        val bytesTotal = ops.sumOf { it.size }
        var uploaded = 0
        var downloaded = 0
        var deletedLocal = 0
        var deletedRemote = 0
        var kept = 0
        var failed = 0
        var bytesDone = 0L
        var currentFileBytes = 0L
        var completed = 0
        val downloadedFiles = ArrayList<LocalFileRef>()
        val errors = ArrayList<String>()

        fun emit(phase: SyncPhase = SyncPhase.TRANSFERRING, currentPath: String? = null) {
            onProgress(
                SyncProgress(
                    phase = phase,
                    completed = completed,
                    total = total,
                    currentPath = currentPath,
                    uploaded = uploaded,
                    downloaded = downloaded,
                    deletedLocal = deletedLocal,
                    deletedRemote = deletedRemote,
                    skipped = skipped,
                    kept = kept,
                    failed = failed,
                    bytesDone = (bytesDone + currentFileBytes).coerceAtMost(bytesTotal),
                    bytesTotal = bytesTotal,
                ),
            )
        }

        suspend fun runOp(path: String, block: suspend () -> Unit): Boolean = try {
            block()
            true
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            // OkHttp/Okio 可能把取消包装成普通 IOException；协程已取消时一律按取消处理。
            if (!syncContext.isActive) throw CancellationException("同步已取消")
            failed++
            errors += "$path: ${e.message ?: e.javaClass.simpleName}"
            false
        }

        emit(SyncPhase.PLANNING)

        // 3. 执行。用户在询问弹层里选择「本次全部」后，后续同名文件不再暂停。
        var appliedChoice: SyncConflictChoice? = null

        suspend fun decide(op: Op): SyncConflictChoice? {
            val reason = conflictReason(op) ?: return null
            appliedChoice?.let { return it }
            val resolver = conflictResolver ?: return SyncConflictChoice.OVERWRITE
            val local = op.localInfo ?: return SyncConflictChoice.OVERWRITE
            val remote = op.remoteInfo ?: return SyncConflictChoice.OVERWRITE
            val decision = resolver(
                SyncConflict(
                    mountLabel = op.mount.label,
                    relativePath = op.relativePath,
                    direction = direction,
                    local = local,
                    remote = remote,
                    reason = reason,
                ),
            )
            if (decision.applyToAll) appliedChoice = decision.choice
            return decision.choice
        }

        for (op in ops) {
            coroutineContext.ensureActive()
            currentFileBytes = 0L
            emit(SyncPhase.TRANSFERRING, displayPath(op))

            val stateKey = op.mount.baselineKey(op.relativePath)
            when (op) {
                is Op.Upload -> {
                    val choice = decide(op) ?: SyncConflictChoice.OVERWRITE
                    when (choice) {
                        SyncConflictChoice.OVERWRITE -> {
                            var written: SyncFileInfo? = null
                            val ok = runOp(op.relativePath) {
                                op.mount.local.openRead(op.relativePath).use { input ->
                                    val counting = ProgressInputStream(
                                        input = input,
                                        totalBytes = op.size,
                                        onProgress = { copied ->
                                            currentFileBytes = copied.coerceAtMost(op.size)
                                            emit(SyncPhase.TRANSFERRING, displayPath(op))
                                        },
                                        isActive = { syncContext.isActive },
                                    )
                                    written = op.mount.remote.write(op.relativePath, counting, op.localInfo.size)
                                }
                            }
                            if (ok) {
                                uploaded++
                                currentFileBytes = 0L
                                val remote = written
                                states[stateKey] = if (remote != null) {
                                    state(pairId, stateKey, op.localInfo, remote)
                                } else {
                                    uploadedState(pairId, stateKey, op.localInfo)
                                }
                            }
                            currentFileBytes = 0L
                            bytesDone += op.size
                        }

                        SyncConflictChoice.KEEP_TARGET -> {
                            kept++
                            bytesDone += op.size
                            val remote = op.remoteInfo
                            if (remote != null) {
                                states[stateKey] = state(pairId, stateKey, op.localInfo, remote)
                            }
                        }

                        SyncConflictChoice.SKIP -> {
                            skipped++
                            bytesDone += op.size
                        }
                    }
                }

                is Op.Download -> {
                    val choice = decide(op) ?: SyncConflictChoice.OVERWRITE
                    when (choice) {
                        SyncConflictChoice.OVERWRITE -> {
                            var written: SyncFileInfo? = null
                            val ok = runOp(op.relativePath) {
                                op.mount.remote.openRead(op.relativePath).use { input ->
                                    val counting = ProgressInputStream(
                                        input = input,
                                        totalBytes = op.size,
                                        onProgress = { copied ->
                                            currentFileBytes = copied.coerceAtMost(op.size)
                                            emit(SyncPhase.TRANSFERRING, displayPath(op))
                                        },
                                        isActive = { syncContext.isActive },
                                    )
                                    written = op.mount.local.write(op.relativePath, counting, op.remoteInfo.size)
                                }
                            }
                            if (ok) {
                                downloaded++
                                currentFileBytes = 0L
                                downloadedFiles += LocalFileRef(op.mount.localRoot, op.relativePath)
                                val local = written
                                states[stateKey] = if (local != null) {
                                    state(pairId, stateKey, local, op.remoteInfo)
                                } else {
                                    downloadedState(pairId, stateKey, op.remoteInfo)
                                }
                            }
                            currentFileBytes = 0L
                            bytesDone += op.size
                        }

                        SyncConflictChoice.KEEP_TARGET -> {
                            kept++
                            bytesDone += op.size
                            val local = op.localInfo
                            if (local != null) {
                                states[stateKey] = state(pairId, stateKey, local, op.remoteInfo)
                            }
                        }

                        SyncConflictChoice.SKIP -> {
                            skipped++
                            bytesDone += op.size
                        }
                    }
                }

                is Op.DeleteRemote -> {
                    val ok = runOp(op.relativePath) { op.mount.remote.delete(op.relativePath) }
                    if (ok) {
                        deletedRemote++
                        states.remove(stateKey)
                    }
                }

                is Op.DeleteLocal -> {
                    val ok = runOp(op.relativePath) { op.mount.local.delete(op.relativePath) }
                    if (ok) {
                        deletedLocal++
                        states.remove(stateKey)
                    }
                }
            }

            completed++
            syncContext.ensureActive()
            emit(SyncPhase.TRANSFERRING)
        }

        emit(SyncPhase.FINALIZING)

        val warnings = mounts
            .flatMap { it.warnings() }
            .distinct()
            .take(10)

        Outcome(
            report = SyncReport(
                uploaded = uploaded,
                downloaded = downloaded,
                deletedLocal = deletedLocal,
                deletedRemote = deletedRemote,
                skipped = skipped,
                kept = kept,
                failed = failed,
                downloadedFiles = downloadedFiles,
                warnings = warnings,
                errors = errors.take(20),
                elapsedMs = System.currentTimeMillis() - startedAt,
            ),
            files = states.values.toList(),
        )
    }

    private fun plan(
        pairId: Long,
        mountFiles: MountFiles,
        direction: SyncDirection,
        deletePolicy: SyncDeletePolicy,
        firstSync: Boolean,
        known: Map<String, SyncFileEntity>,
        ops: MutableList<Op>,
        states: MutableMap<String, SyncFileEntity>,
        onSkipped: () -> Unit,
    ) {
        val mount = mountFiles.mount
        when (direction) {
            SyncDirection.LOCAL_TO_REMOTE -> {
                for ((path, local) in mountFiles.local) {
                    val remote = mountFiles.remote[path]
                    val key = mount.baselineKey(path)
                    val baseline = known[key]
                    if (remote == null) {
                        ops += Op.Upload(mount, path, local, null, baseline, sourceChanged = true, targetChanged = false)
                        continue
                    }
                    val sourceChanged = localChanged(local, baseline)
                    val targetChanged = remoteChanged(remote, baseline)
                    val shouldCopy = if (baseline == null) {
                        // 首次同步：两边同名同大小视为已一致，避免把整库重传一遍。
                        local.size != remote.size
                    } else {
                        // 权威源侧变了要覆盖；目标侧被别人改过也要由引擎接管（手动同步会先询问）。
                        sourceChanged || targetChanged
                    }
                    if (shouldCopy) {
                        ops += Op.Upload(mount, path, local, remote, baseline, sourceChanged, targetChanged)
                    } else {
                        onSkipped()
                        states[key] = state(pairId, key, local, remote)
                    }
                }
                for ((path, remote) in mountFiles.remote) {
                    if (mountFiles.local.containsKey(path)) continue
                    val key = mount.baselineKey(path)
                    when {
                        // 首次同步：远端独有文件先拉回本地，建立并集基线，不删。
                        firstSync -> ops += Op.Download(
                            mount, path, null, remote, known[key], sourceChanged = false, targetChanged = false,
                        )

                        deletePolicy == SyncDeletePolicy.MIRROR -> ops += Op.DeleteRemote(mount, path, remote)
                        else -> onSkipped()
                    }
                }
            }

            SyncDirection.REMOTE_TO_LOCAL -> {
                for ((path, remote) in mountFiles.remote) {
                    val local = mountFiles.local[path]
                    val key = mount.baselineKey(path)
                    val baseline = known[key]
                    if (local == null) {
                        ops += Op.Download(mount, path, null, remote, baseline, sourceChanged = true, targetChanged = false)
                        continue
                    }
                    val sourceChanged = remoteChanged(remote, baseline)
                    val targetChanged = localChanged(local, baseline)
                    val shouldCopy = if (baseline == null) {
                        remote.size != local.size
                    } else {
                        sourceChanged || targetChanged
                    }
                    if (shouldCopy) {
                        ops += Op.Download(mount, path, local, remote, baseline, sourceChanged, targetChanged)
                    } else {
                        onSkipped()
                        states[key] = state(pairId, key, local, remote)
                    }
                }
                for ((path, local) in mountFiles.local) {
                    if (mountFiles.remote.containsKey(path)) continue
                    val key = mount.baselineKey(path)
                    when {
                        firstSync -> ops += Op.Upload(
                            mount, path, local, null, known[key], sourceChanged = false, targetChanged = false,
                        )

                        deletePolicy == SyncDeletePolicy.MIRROR -> ops += Op.DeleteLocal(mount, path, local)
                        else -> onSkipped()
                    }
                }
            }
        }
    }

    private fun conflictReason(op: Op): SyncConflictReason? {
        val local = op.localInfo ?: return null
        val remote = op.remoteInfo ?: return null
        val baseline = op.baseline
        if (baseline == null) {
            return if (local.size != remote.size) SyncConflictReason.FIRST_SYNC_DIFFERENT else null
        }
        return when {
            op.sourceChanged && op.targetChanged -> SyncConflictReason.BOTH_CHANGED
            !op.sourceChanged && op.targetChanged -> SyncConflictReason.TARGET_CHANGED
            else -> null
        }
    }

    private fun localChanged(info: SyncFileInfo, baseline: SyncFileEntity?): Boolean {
        if (baseline == null) return true
        if (baseline.localSize != info.size) return true
        // 0 = 写入后没有拿到可靠时间（远端下载/SAF 部分实现），不能拿它当“变过”。
        return baseline.localModified != 0L && info.modifiedSeconds != 0L &&
            baseline.localModified != info.modifiedSeconds
    }

    private fun remoteChanged(info: SyncFileInfo, baseline: SyncFileEntity?): Boolean {
        if (baseline == null) return true
        if (baseline.remoteSize != info.size) return true
        if (baseline.remoteEtag != null && info.etag != null && baseline.remoteEtag != info.etag) return true
        return baseline.remoteModified != 0L && info.modifiedSeconds != 0L &&
            baseline.remoteModified != info.modifiedSeconds
    }

    private fun displayPath(op: Op): String =
        if (op.mount.label.isBlank()) op.relativePath else "${op.mount.label}/${op.relativePath}"

    private fun state(
        pairId: Long,
        path: String,
        local: SyncFileInfo,
        remote: SyncFileInfo,
    ): SyncFileEntity = SyncFileEntity(
        pairId = pairId,
        relativePath = path,
        localSize = local.size,
        localModified = local.modifiedSeconds,
        remoteSize = remote.size,
        remoteEtag = remote.etag,
        remoteModified = remote.modifiedSeconds,
        lastSyncedAt = System.currentTimeMillis(),
    )

    /** 上传成功但拿不到目标侧指纹：远端 etag/时间留空，下次不会被误判为“目标被改过”。 */
    private fun uploadedState(pairId: Long, path: String, local: SyncFileInfo): SyncFileEntity =
        SyncFileEntity(
            pairId = pairId,
            relativePath = path,
            localSize = local.size,
            localModified = local.modifiedSeconds,
            remoteSize = local.size,
            remoteEtag = null,
            remoteModified = 0,
            lastSyncedAt = System.currentTimeMillis(),
        )

    /** 下载成功但拿不到本机侧指纹：本机时间留空，大小以远端为准。 */
    private fun downloadedState(pairId: Long, path: String, remote: SyncFileInfo): SyncFileEntity =
        SyncFileEntity(
            pairId = pairId,
            relativePath = path,
            localSize = remote.size,
            localModified = 0,
            remoteSize = remote.size,
            remoteEtag = remote.etag,
            remoteModified = remote.modifiedSeconds,
            lastSyncedAt = System.currentTimeMillis(),
        )

    private data class MountFiles(
        val mount: SyncMount,
        val local: Map<String, SyncFileInfo>,
        val remote: Map<String, SyncFileInfo>,
    )

    private sealed interface Op {
        val mount: SyncMount
        val relativePath: String
        val localInfo: SyncFileInfo?
        val remoteInfo: SyncFileInfo?
        val baseline: SyncFileEntity?
        val sourceChanged: Boolean
        val targetChanged: Boolean

        /** 需要传输的字节数；删除为 0。 */
        val size: Long

        data class Upload(
            override val mount: SyncMount,
            override val relativePath: String,
            override val localInfo: SyncFileInfo,
            override val remoteInfo: SyncFileInfo?,
            override val baseline: SyncFileEntity?,
            override val sourceChanged: Boolean,
            override val targetChanged: Boolean,
        ) : Op {
            override val size: Long get() = localInfo.size
        }

        data class Download(
            override val mount: SyncMount,
            override val relativePath: String,
            override val localInfo: SyncFileInfo?,
            override val remoteInfo: SyncFileInfo,
            override val baseline: SyncFileEntity?,
            override val sourceChanged: Boolean,
            override val targetChanged: Boolean,
        ) : Op {
            override val size: Long get() = remoteInfo.size
        }

        data class DeleteRemote(
            override val mount: SyncMount,
            override val relativePath: String,
            override val remoteInfo: SyncFileInfo,
        ) : Op {
            override val localInfo: SyncFileInfo? get() = null
            override val baseline: SyncFileEntity? get() = null
            override val sourceChanged: Boolean get() = false
            override val targetChanged: Boolean get() = false
            override val size: Long get() = 0L
        }

        data class DeleteLocal(
            override val mount: SyncMount,
            override val relativePath: String,
            override val localInfo: SyncFileInfo,
        ) : Op {
            override val remoteInfo: SyncFileInfo? get() = null
            override val baseline: SyncFileEntity? get() = null
            override val sourceChanged: Boolean get() = false
            override val targetChanged: Boolean get() = false
            override val size: Long get() = 0L
        }
    }
}
