package com.catclaw.music.kt.data.sync

import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.DocumentsContract
import java.io.File

/**
 * 把用户用 SAF 选择的同步目录映射成真实文件路径。
 *
 * 本地曲库/标签读写走真实路径（见 FileMusicScanner），同步下载完成后要用同一套
 * LibraryScanner.importFile 入库，所以必须能拿到 File 路径。
 *
 * 只处理外部存储的两种常见 volume id：
 * - `primary` → /storage/emulated/0（内部存储）
 * - 其他 volume id → /storage/<id>（SD 卡）
 * 映射不出来时返回 null，同步仍然成功，只是不自动入库。
 */
internal object SafPathResolver {

    fun resolve(context: Context, treeUri: String): String? {
        if (treeUri.isBlank()) return null
        val uri = runCatching { Uri.parse(treeUri) }.getOrNull() ?: return null
        val documentId = runCatching { DocumentsContract.getTreeDocumentId(uri) }.getOrNull()
            ?: return null
        val volume = documentId.substringBefore(':', missingDelimiterValue = "")
        val relative = documentId.substringAfter(':', missingDelimiterValue = "")
        if (volume.isBlank()) return null

        val root = when (volume) {
            "primary" -> Environment.getExternalStorageDirectory().absolutePath
            else -> "/storage/$volume"
        }
        val path = if (relative.isBlank()) root else "$root/${relative.trim('/')}"
        return path.takeIf { File(it).isDirectory }
    }
}
