package com.catclaw.music.kt.data.sync

import java.io.InputStream

/** 同步的一侧：本地 SAF 目录或远端 WebDAV 目录。 */
interface SyncTree {
    suspend fun list(): List<SyncFileInfo>
    suspend fun openRead(relativePath: String): InputStream
    suspend fun write(relativePath: String, input: InputStream, size: Long)
    suspend fun delete(relativePath: String)
}

data class SyncFileInfo(
    val relativePath: String,
    val size: Long,
    val modifiedSeconds: Long,
    val etag: String? = null,
)

enum class SyncDirection {
    LOCAL_TO_REMOTE,
    REMOTE_TO_LOCAL,
}

enum class SyncDeletePolicy {
    /** 另一侧多出来的文件保留，不删除。 */
    KEEP,
    /** 另一侧多出来的文件删除；首次同步永远不删。 */
    MIRROR,
}

data class SyncReport(
    val uploaded: Int = 0,
    val downloaded: Int = 0,
    val deletedLocal: Int = 0,
    val deletedRemote: Int = 0,
    val skipped: Int = 0,
    val failed: Int = 0,
    val ingested: Int = 0,
    val downloadedPaths: List<String> = emptyList(),
    val errors: List<String> = emptyList(),
    val elapsedMs: Long = 0,
) {
    val changed: Int get() = uploaded + downloaded + deletedLocal + deletedRemote
    val summary: String
        get() = buildString {
            if (uploaded > 0) append("上传 $uploaded")
            if (downloaded > 0) {
                if (isNotEmpty()) append(" · ")
                append("下载 $downloaded")
            }
            if (deletedLocal > 0) {
                if (isNotEmpty()) append(" · ")
                append("删除本机 $deletedLocal")
            }
            if (deletedRemote > 0) {
                if (isNotEmpty()) append(" · ")
                append("删除 NAS $deletedRemote")
            }
            if (isNotEmpty() && skipped > 0) append(" · ")
            if (skipped > 0) append("跳过 $skipped")
            if (isNotEmpty() && failed > 0) append(" · ")
            if (failed > 0) append("失败 $failed")
            if (isNotEmpty() && ingested > 0) append(" · ")
            if (ingested > 0) append("入库 $ingested")
            if (isEmpty()) append("没有变化")
        }
}
