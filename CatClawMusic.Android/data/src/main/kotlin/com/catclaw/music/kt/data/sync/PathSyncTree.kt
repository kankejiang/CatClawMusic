package com.catclaw.music.kt.data.sync

import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 真实路径同步目录（自研文件夹管理器选出来的路径）。
 *
 * 与 [SafSyncTree] 的区别：直接用 `File` 读写，配合 `MANAGE_EXTERNAL_STORAGE`，
 * 不再依赖 SAF 文档 URI —— 网络下载、标签读写、后续移动/重命名都能走同一条路径。
 */
class PathSyncTree(rootPath: String) : SyncTree {

    private val root: File = File(rootPath).also {
        if (!it.isDirectory) throw IOException("本地同步目录不存在: $rootPath")
    }

    override suspend fun list(): List<SyncFileInfo> = withContext(Dispatchers.IO) {
        val out = ArrayList<SyncFileInfo>()
        root.walkTopDown()
            .onEnter { dir -> !dir.name.startsWith(".") && dir.name !in SKIP_DIRS }
            .filter { it.isFile && !it.name.startsWith(".") && it.name !in SKIP_FILES }
            .forEach { file ->
                out += SyncFileInfo(
                    relativePath = file.relativeTo(root).invariantSeparatorsPath,
                    size = file.length(),
                    modifiedSeconds = file.lastModified() / 1000L,
                )
            }
        out
    }

    override suspend fun openRead(relativePath: String): InputStream = withContext(Dispatchers.IO) {
        val file = resolve(relativePath)
        if (!file.isFile) throw IOException("本地文件不存在: $relativePath")
        FileInputStream(file)
    }

    override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo = withContext(Dispatchers.IO) {
        val file = resolve(relativePath)
        file.parentFile?.mkdirs()
        FileOutputStream(file).use { output ->
            input.use { it.copyTo(output) }
        }
        SyncFileInfo(
            relativePath = relativePath,
            size = file.length(),
            modifiedSeconds = file.lastModified() / 1000L,
        )
    }

    override suspend fun delete(relativePath: String) = withContext(Dispatchers.IO) {
        resolve(relativePath).delete()
        Unit
    }

    private fun resolve(relativePath: String): File =
        File(root, relativePath.replace('\\', '/')).let { file ->
            // 防止相对路径跳出同步根目录（服务端文件名里带 .. 时）
            val canonicalRoot = root.canonicalFile
            val canonical = file.canonicalFile
            if (canonical == canonicalRoot || canonical.path.startsWith(canonicalRoot.path + File.separator)) {
                canonical
            } else {
                throw IOException("非法同步路径: $relativePath")
            }
        }

    private companion object {
        val SKIP_DIRS = setOf("@eaDir", "#recycle")
        val SKIP_FILES = setOf(".DS_Store", ".nomedia")
    }
}
