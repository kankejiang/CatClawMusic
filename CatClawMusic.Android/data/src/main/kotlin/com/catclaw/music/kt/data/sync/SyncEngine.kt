package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.data.db.sync.SyncFileEntity
import java.io.IOException
import java.util.concurrent.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 单方权威源的文件同步。
 *
 * 幂等规则：
 * - 首次同步只做并集：两边都复制，绝不删除；
 * - 建立基线后，权威源没有的文件才允许按 [SyncDeletePolicy] 删除；
 * - 每个文件独立执行，失败只记入报告，不阻塞其余文件；
 * - 只有成功复制的文件才更新基线，失败的下次会重试。
 *
 * 不做双向冲突合并；双向属于手动同步的后续能力，不能混进自动同步。
 */
object SyncEngine {

    data class Outcome(
        val report: SyncReport,
        val files: List<SyncFileEntity>,
    )

    suspend fun sync(
        pairId: Long,
        direction: SyncDirection,
        deletePolicy: SyncDeletePolicy,
        firstSync: Boolean,
        local: SyncTree,
        remote: SyncTree,
        known: Map<String, SyncFileEntity>,
    ): Outcome = withContext(Dispatchers.IO) {
        val startedAt = System.currentTimeMillis()
        val localFiles = local.list().associateBy { it.relativePath }
        val remoteFiles = remote.list().associateBy { it.relativePath }
        val states = LinkedHashMap<String, SyncFileEntity>()
        val errors = ArrayList<String>()
        var uploaded = 0
        var downloaded = 0
        var deletedLocal = 0
        var deletedRemote = 0
        var skipped = 0
        var failed = 0
        val downloadedPaths = ArrayList<String>()

        suspend fun copyToRemote(relativePath: String, info: SyncFileInfo) {
            runCatching {
                local.openRead(relativePath).use { input ->
                    remote.write(relativePath, input, info.size)
                }
            }.onSuccess {
                uploaded++
                states[relativePath] = state(pairId, relativePath, info, info)
            }.onFailure { e ->
                if (e is CancellationException) throw e
                failed++
                errors += "$relativePath: ${e.message ?: e.javaClass.simpleName}"
            }
        }

        suspend fun copyToLocal(relativePath: String, info: SyncFileInfo) {
            runCatching {
                remote.openRead(relativePath).use { input ->
                    local.write(relativePath, input, info.size)
                }
            }.onSuccess {
                downloaded++
                downloadedPaths += relativePath
                states[relativePath] = state(pairId, relativePath, info, info)
            }.onFailure { e ->
                if (e is CancellationException) throw e
                failed++
                errors += "$relativePath: ${e.message ?: e.javaClass.simpleName}"
            }
        }

        when (direction) {
            SyncDirection.LOCAL_TO_REMOTE -> {
                for ((path, info) in localFiles) {
                    val remoteInfo = remoteFiles[path]
                    val shouldCopy = if (remoteInfo == null) {
                        true
                    } else if (known[path] == null) {
                        // 首次同步：两边同名同大小视为已一致，避免把整库重传一遍
                        info.size != remoteInfo.size
                    } else {
                        // 权威源侧变了要覆盖；目标侧被别人改过也要用权威源覆盖回来，
                        // 否则“单方权威”在目标被手动改过时就不是权威了。
                        changedFromBaseline(path, info, known, localSide = true) ||
                            changedOnTarget(path, remoteInfo, known, localSide = false)
                    }
                    if (shouldCopy) {
                        copyToRemote(path, info)
                    } else {
                        skipped++
                        states[path] = state(pairId, path, info, remoteInfo!!)
                    }
                }
                for ((path, info) in remoteFiles) {
                    if (localFiles.containsKey(path)) continue
                    if (firstSync) {
                        // 首次同步：远端独有文件先拉回本地，建立并集基线，不删
                        copyToLocal(path, info)
                    } else if (deletePolicy == SyncDeletePolicy.MIRROR) {
                        runCatching { remote.delete(path) }
                            .onSuccess {
                                deletedRemote++
                                states.remove(path)
                            }
                            .onFailure { e ->
                                if (e is CancellationException) throw e
                                failed++
                                errors += "$path: ${e.message ?: e.javaClass.simpleName}"
                            }
                    } else {
                        skipped++
                    }
                }
            }

            SyncDirection.REMOTE_TO_LOCAL -> {
                for ((path, info) in remoteFiles) {
                    val localInfo = localFiles[path]
                    val shouldCopy = if (localInfo == null) {
                        true
                    } else if (known[path] == null) {
                        info.size != localInfo.size
                    } else {
                        changedFromBaseline(path, info, known, localSide = false) ||
                            changedOnTarget(path, localInfo, known, localSide = true)
                    }
                    if (shouldCopy) {
                        copyToLocal(path, info)
                    } else {
                        skipped++
                        states[path] = state(pairId, path, localInfo!!, info)
                    }
                }
                for ((path, info) in localFiles) {
                    if (remoteFiles.containsKey(path)) continue
                    if (firstSync) {
                        // 首次同步：本地独有文件先传到远端，建立并集基线，不删
                        copyToRemote(path, info)
                    } else if (deletePolicy == SyncDeletePolicy.MIRROR) {
                        runCatching { local.delete(path) }
                            .onSuccess {
                                deletedLocal++
                                states.remove(path)
                            }
                            .onFailure { e ->
                                if (e is CancellationException) throw e
                                failed++
                                errors += "$path: ${e.message ?: e.javaClass.simpleName}"
                            }
                    } else {
                        skipped++
                    }
                }
            }
        }

        Outcome(
            report = SyncReport(
                uploaded = uploaded,
                downloaded = downloaded,
                deletedLocal = deletedLocal,
                deletedRemote = deletedRemote,
                skipped = skipped,
                failed = failed,
                downloadedPaths = downloadedPaths,
                errors = errors.take(20),
                elapsedMs = System.currentTimeMillis() - startedAt,
            ),
            files = states.values.toList(),
        )
    }

    private fun changedFromBaseline(
        relativePath: String,
        sourceInfo: SyncFileInfo,
        known: Map<String, SyncFileEntity>,
        localSide: Boolean,
    ): Boolean {
        val baseline = known[relativePath] ?: return true
        return if (localSide) {
            baseline.localSize != sourceInfo.size || baseline.localModified != sourceInfo.modifiedSeconds
        } else {
            baseline.remoteSize != sourceInfo.size ||
                baseline.remoteEtag != sourceInfo.etag ||
                (baseline.remoteModified != 0L && sourceInfo.modifiedSeconds != 0L &&
                    baseline.remoteModified != sourceInfo.modifiedSeconds)
        }
    }

    private fun changedOnTarget(
        relativePath: String,
        targetInfo: SyncFileInfo,
        known: Map<String, SyncFileEntity>,
        localSide: Boolean,
    ): Boolean {
        val baseline = known[relativePath] ?: return false
        return if (localSide) {
            baseline.localSize != targetInfo.size || baseline.localModified != targetInfo.modifiedSeconds
        } else {
            baseline.remoteSize != targetInfo.size ||
                baseline.remoteEtag != targetInfo.etag ||
                (baseline.remoteModified != 0L && targetInfo.modifiedSeconds != 0L &&
                    baseline.remoteModified != targetInfo.modifiedSeconds)
        }
    }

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
}
