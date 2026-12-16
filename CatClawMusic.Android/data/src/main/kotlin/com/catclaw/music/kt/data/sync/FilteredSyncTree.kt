package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.core.library.MediaScanRules
import java.io.InputStream

/**
 * 方案级内容过滤：只列音频、跳过隐藏文件。
 *
 * 放在 [SyncTree] 上而不是各个适配器里：Path / SAF / 音乐库 / WebDAV 走同一套规则，
 * 写回/删除仍直接转发给底层实现。过滤只影响「列出来参与同步的文件」，
 * 不会去删除被过滤掉的文件。
 */
class FilteredSyncTree(
    private val delegate: SyncTree,
    private val audioOnly: Boolean,
    private val skipHidden: Boolean,
) : SyncTree {
    override suspend fun list(): List<SyncFileInfo> =
        delegate.list().filter { info ->
            val segments = info.relativePath.replace('\\', '/').split('/').filter { it.isNotEmpty() }
            val visible = !skipHidden || segments.none { segment ->
                segment.startsWith(".") || segment == "@eaDir" || segment == "#recycle" || segment == ".DS_Store"
            }
            visible && (!audioOnly || MediaScanRules.isAudioFile(info.relativePath))
        }

    override suspend fun openRead(relativePath: String): InputStream =
        delegate.openRead(relativePath)

    override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo? =
        delegate.write(relativePath, input, size)

    override suspend fun delete(relativePath: String) = delegate.delete(relativePath)
}
