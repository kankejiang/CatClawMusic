package com.catclaw.music.kt.online

import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.data.download.MusicDownloader
import com.catclaw.music.kt.lxmusic.LxMusicRepository
import com.catclaw.music.kt.lxmusic.LxSong
import javax.inject.Inject
import javax.inject.Singleton

/**
 * LX 歌曲的下载入队口。
 *
 * 架构闸门禁止 UI/VM 直接依赖 `MusicDownloader`，所以把「先按当前音源脚本取直链，
 * 再以临时 http 路径入队」这一步收在这里（与 `LxPlaylistImporter` 同属 app 的桥接层）。
 */
@Singleton
class LxDownloadEnqueuer @Inject constructor(
    private val downloader: MusicDownloader,
    private val repository: LxMusicRepository,
) {
    /** @return false 表示还没导入可用的音源脚本，取不到下载地址 */
    suspend fun enqueue(song: LxSong, quality: String? = null): Boolean {
        val resolved = runCatching { repository.musicUrl(song, quality) }.getOrNull()
        if (resolved == null) {
            AppLog.w(TAG, "musicUrl failed song=${song.remoteId} src=${song.source} quality=$quality")
            return false
        }
        AppLog.d(TAG, "enqueue song=${song.remoteId} src=${song.source} type=${resolved.type} url=${resolved.url.take(120)}")
        downloader.enqueue(song.toQueueSong().copy(filePath = resolved.url))
        return true
    }

    private companion object {
        const val TAG = "LxDownload"
    }
}
