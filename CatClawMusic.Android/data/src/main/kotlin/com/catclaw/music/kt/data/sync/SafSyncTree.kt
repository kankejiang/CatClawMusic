package com.catclaw.music.kt.data.sync

import android.content.Context
import android.net.Uri
import android.webkit.MimeTypeMap
import androidx.documentfile.provider.DocumentFile
import java.io.IOException
import java.io.InputStream
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * SAF 目录适配器。
 *
 * 使用用户通过 `ACTION_OPEN_DOCUMENT_TREE` 选择的目录；调用方必须先取得
 * persistable URI 权限，否则进程重启后这里会读不到。
 */
class SafSyncTree(
    private val context: Context,
    rootUri: String,
    private val skipHidden: Boolean = true,
) : SyncTree {

    private val root: DocumentFile = DocumentFile.fromTreeUri(context, Uri.parse(rootUri))
        ?: throw IOException("无法打开本地同步目录")

    override suspend fun list(): List<SyncFileInfo> = withContext(Dispatchers.IO) {
        val out = ArrayList<SyncFileInfo>()
        walk(root, "", out)
        out
    }

    private fun walk(dir: DocumentFile, prefix: String, out: MutableList<SyncFileInfo>) {
        val children = runCatching { dir.listFiles() }.getOrElse { return }
        for (child in children) {
            val name = child.name ?: continue
            if (shouldSkip(name)) continue
            val rel = if (prefix.isEmpty()) name else "$prefix/$name"
            if (child.isDirectory) {
                walk(child, rel, out)
            } else {
                out += SyncFileInfo(
                    relativePath = rel,
                    size = child.length(),
                    modifiedSeconds = child.lastModified() / 1000L,
                )
            }
        }
    }

    private fun shouldSkip(name: String): Boolean {
        if (skipHidden && name.startsWith(".")) return true
        return name == "@eaDir" || name == "#recycle" || name == ".DS_Store"
    }

    override suspend fun openRead(relativePath: String): InputStream = withContext(Dispatchers.IO) {
        val file = resolve(relativePath) ?: throw IOException("本机文件不存在: $relativePath")
        context.contentResolver.openInputStream(file.uri)
            ?: throw IOException("无法读取本机文件: $relativePath")
    }

    override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo = withContext(Dispatchers.IO) {
        val parent = ensureParent(relativePath)
        val name = relativePath.substringAfterLast('/')
        val existing = parent.findFile(name)
        val file = existing?.takeIf { it.isFile } ?: run {
            existing?.delete()
            parent.createFile(mimeOf(name), name)
                ?: throw IOException("无法创建本机文件: $relativePath")
        }
        context.contentResolver.openOutputStream(file.uri, "wt")?.use { output ->
            input.use { it.copyTo(output) }
        } ?: throw IOException("无法写入本机文件: $relativePath")
        SyncFileInfo(
            relativePath = relativePath,
            size = file.length(),
            modifiedSeconds = file.lastModified() / 1000L,
        )
    }

    override suspend fun delete(relativePath: String) = withContext(Dispatchers.IO) {
        resolve(relativePath)?.delete()
        Unit
    }

    private fun ensureParent(relativePath: String): DocumentFile {
        val segments = relativePath.split('/').filter { it.isNotBlank() }
        var current = root
        for (segment in segments.dropLast(1)) {
            val existing = current.findFile(segment)
            current = when {
                existing == null -> current.createDirectory(segment)
                    ?: throw IOException("无法创建本地目录: $segment")
                existing.isDirectory -> existing
                else -> throw IOException("本地路径不是目录: $segment")
            }
        }
        return current
    }

    private fun resolve(relativePath: String): DocumentFile? {
        var current: DocumentFile = root
        for (segment in relativePath.split('/').filter { it.isNotBlank() }) {
            current = current.findFile(segment) ?: return null
        }
        return current
    }

    private fun mimeOf(name: String): String {
        val ext = name.substringAfterLast('.', "").lowercase()
        return MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext)
            ?: "application/octet-stream"
    }
}
