package com.catclaw.music.kt.data.sync

import java.io.InputStream
import java.io.IOException

/**
 * 把多个本机文件夹合并成一个逻辑目录。
 *
 * 只用于 [SyncLayout.MERGE]：用户在同一个同步任务里选了多个本机文件夹时，
 * 它们的内容按相对路径合并到同一个 NAS 目录。
 *
 * 同名文件规则：按用户选择的文件夹顺序取第一个，其余记为警告，绝不静默覆盖
 * 另一个本机文件夹里的同名文件。新建文件（远端下载）写入第一个文件夹。
 */
class MergedSyncTree(
    private val roots: List<Root>,
) : SyncTree {

    data class Root(
        val label: String,
        val tree: SyncTree,
    )

    private val owners = HashMap<String, SyncTree>()

    @Volatile
    private var duplicates: List<String> = emptyList()

    /** 合并后出现重名的相对路径；由 Runner 写进同步报告。 */
    fun duplicatePaths(): List<String> = duplicates

    override suspend fun list(): List<SyncFileInfo> {
        val merged = LinkedHashMap<String, SyncFileInfo>()
        val duplicatePaths = LinkedHashSet<String>()
        val ownerMap = HashMap<String, SyncTree>()
        for (root in roots) {
            for (file in root.tree.list()) {
                if (merged.containsKey(file.relativePath)) {
                    duplicatePaths += file.relativePath
                    continue
                }
                merged[file.relativePath] = file
                ownerMap[file.relativePath] = root.tree
            }
        }
        synchronized(owners) {
            owners.clear()
            owners.putAll(ownerMap)
        }
        duplicates = duplicatePaths.toList()
        return merged.values.toList()
    }

    override suspend fun openRead(relativePath: String): InputStream {
        synchronized(owners) { owners[relativePath] }?.let { return it.openRead(relativePath) }
        // 列表缓存缺失时回退到逐个目录尝试，避免引擎执行阶段和 list() 之间有文件变动。
        var lastError: IOException? = null
        for (root in roots) {
            try {
                return root.tree.openRead(relativePath)
            } catch (e: IOException) {
                lastError = e
            }
        }
        throw lastError ?: IOException("本机文件不存在: $relativePath")
    }

    override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo {
        val primary = roots.firstOrNull() ?: throw IOException("没有可用的本机同步目录")
        return primary.tree.write(relativePath, input, size) ?: SyncFileInfo(
            relativePath = relativePath,
            size = size,
            modifiedSeconds = 0,
        )
    }

    override suspend fun delete(relativePath: String) {
        synchronized(owners) { owners[relativePath] }?.let {
            it.delete(relativePath)
            return
        }
        // 列表之后文件可能被改名；逐个目录尝试，失败不抛错，和后端 delete 语义一致。
        roots.forEach { runCatching { it.tree.delete(relativePath) } }
    }
}
