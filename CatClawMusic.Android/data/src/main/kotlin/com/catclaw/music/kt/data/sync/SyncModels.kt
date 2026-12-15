package com.catclaw.music.kt.data.sync

import java.io.InputStream

/** 同步的一侧：本地 SAF 目录或远端 WebDAV 目录。 */
interface SyncTree {
    suspend fun list(): List<SyncFileInfo>
    suspend fun openRead(relativePath: String): InputStream

    /**
     * 写入文件，返回写入后的目标指纹（能拿到就返回）。
     *
     * 基线必须记录目标侧的真实大小/时间/etag，不能拿源侧指纹顶替；否则上传后
     * 远端 etag 永远是“变了”，下次同步会把整库重传一遍。
     */
    suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo? = null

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

/** 一个同步任务里多个本机文件夹在 NAS 上的排布方式。 */
object SyncLayout {
    /** 所有本机文件夹合并到同一个 NAS 目录。 */
    const val MERGE = 0

    /** 每个本机文件夹放到 NAS 目录下的同名子目录。 */
    const val SUBFOLDERS = 1
}

/**
 * 一个同步挂载点：一个本机目录 ⇄ 一个 NAS 目录。
 *
 * 单文件夹、多个文件夹合并、多个文件夹各用子目录，最终都归一成挂载点列表：
 * - 合并：一个挂载点，本机侧是 [MergedSyncTree]；
 * - 分子目录：每个本机文件夹一个挂载点，远端目录各不相同。
 *
 * [baselinePrefix] 用来把不同挂载点的文件指纹隔开，避免两个子目录里的
 * `album/song.mp3` 互相覆盖基线。
 */
data class SyncMount(
    val localRoot: String,
    val remoteRoot: String,
    val local: SyncTree,
    val remote: SyncTree,
    val baselinePrefix: String = "",
    val label: String = "",
    val warnings: () -> List<String> = { emptyList() },
) {
    fun baselineKey(relativePath: String): String = baselinePrefix + relativePath
}

enum class SyncPhase {
    PREPARING,
    LISTING,
    PLANNING,
    TRANSFERRING,
    FINALIZING,
    DONE,
    CANCELLED,
}

/** 手动同步时界面上的实时进度。 */
data class SyncProgress(
    val phase: SyncPhase = SyncPhase.PREPARING,
    val completed: Int = 0,
    val total: Int = 0,
    val currentPath: String? = null,
    val uploaded: Int = 0,
    val downloaded: Int = 0,
    val deletedLocal: Int = 0,
    val deletedRemote: Int = 0,
    val skipped: Int = 0,
    val kept: Int = 0,
    val failed: Int = 0,
    /** 本次为「释放手机存储空间」删掉的已上传本机文件数。 */
    val freed: Int = 0,
    val bytesDone: Long = 0,
    val bytesTotal: Long = 0,
) {
    val fraction: Float?
        get() {
            // 有字节数的复制优先按字节算：单首大文件也能平滑前进。
            // 纯删除任务没有字节数，回退到文件数。
            val byBytes = if (bytesTotal > 0) {
                (bytesDone.toFloat() / bytesTotal).coerceIn(0f, 1f)
            } else {
                null
            }
            val byFiles = if (total > 0) (completed.toFloat() / total).coerceIn(0f, 1f) else null
            return byBytes ?: byFiles
        }

    val indeterminate: Boolean get() = fraction == null
}

/** 同名文件为什么需要用户决定。 */
enum class SyncConflictReason {
    /** 首次同步：两边同名但大小不同，无法判断谁更新。 */
    FIRST_SYNC_DIFFERENT,

    /** 建立基线后两边都改过。 */
    BOTH_CHANGED,

    /** 权威源没改，但目标侧被单独改过（覆盖会丢掉目标侧的修改）。 */
    TARGET_CHANGED,
}

enum class SyncConflictChoice {
    /** 用权威源文件覆盖目标侧。 */
    OVERWRITE,

    /** 保留目标侧现有文件，并把当前两边状态记为已同步。 */
    KEEP_TARGET,

    /** 本次先跳过，下次同步仍会询问。 */
    SKIP,
}

data class SyncConflictDecision(
    val choice: SyncConflictChoice,
    val applyToAll: Boolean = false,
)

data class SyncConflict(
    val mountLabel: String,
    val relativePath: String,
    val direction: SyncDirection,
    val local: SyncFileInfo,
    val remote: SyncFileInfo,
    val reason: SyncConflictReason,
)

/** 由 UI 层实现：挂起等待用户点「覆盖 / 保留 / 跳过」。 */
typealias ConflictResolver = suspend (SyncConflict) -> SyncConflictDecision

/** 下载到本机的文件；多文件夹同步时用来还原它属于哪个本机目录。 */
data class LocalFileRef(
    val root: String,
    val relativePath: String,
)

data class SyncReport(
    val uploaded: Int = 0,
    val downloaded: Int = 0,
    val deletedLocal: Int = 0,
    val deletedRemote: Int = 0,
    val skipped: Int = 0,
    /** 用户选择「保留目标」的文件数。 */
    val kept: Int = 0,
    val failed: Int = 0,
    /** 「释放手机存储空间」：上传成功后删掉的本机源文件数 / 字节数。 */
    val freedLocal: Int = 0,
    val freedBytes: Long = 0,
    val ingested: Int = 0,
    val cancelled: Boolean = false,
    val downloadedFiles: List<LocalFileRef> = emptyList(),
    val warnings: List<String> = emptyList(),
    val errors: List<String> = emptyList(),
    val elapsedMs: Long = 0,
) {
    val changed: Int get() = uploaded + downloaded + deletedLocal + deletedRemote

    val summary: String
        get() = buildString {
            if (cancelled) append("已取消")
            fun appendPart(text: String) {
                if (isNotEmpty()) append(" · ")
                append(text)
            }
            if (uploaded > 0) appendPart("上传 $uploaded")
            if (downloaded > 0) appendPart("下载 $downloaded")
            if (deletedLocal > 0) appendPart("删除本机 $deletedLocal")
            if (deletedRemote > 0) appendPart("删除 NAS $deletedRemote")
            if (kept > 0) appendPart("保留 $kept")
            if (skipped > 0) appendPart("跳过 $skipped")
            if (failed > 0) appendPart("失败 $failed")
            if (freedLocal > 0) appendPart("释放本机 $freedLocal")
            if (warnings.isNotEmpty()) appendPart("警告 ${warnings.size}")
            if (ingested > 0) appendPart("入库 $ingested")
            if (isEmpty()) append("没有变化")
        }
}
