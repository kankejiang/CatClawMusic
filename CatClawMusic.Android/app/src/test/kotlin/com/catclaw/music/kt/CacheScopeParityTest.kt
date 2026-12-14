package com.catclaw.music.kt

import java.io.File
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 源码闸门：缓存统计、缓存清理都必须和下载目录划清界限。
 *
 * 之前设置页把「播放缓存 + 其他缓存 + 下载目录」加在一起显示，用户看到
 * 「上限 500MB / 已用 1.2GB」，而且「清除缓存」会连下载的音乐一起删掉。
 * 下载是用户主动保存的文件，不能算缓存，更不能被清缓存顺手删掉。
 */
class CacheScopeParityTest {

    private val viewModel by lazy {
        var dir: File? = File(".").absoluteFile
        while (dir != null && !File(dir, "app/src/main/kotlin").isDirectory) dir = dir.parentFile
        require(dir != null) { "找不到仓库根" }
        File(dir, "app/src/main/kotlin/com/catclaw/music/kt/ui/settings/SettingsViewModel.kt")
    }

    @Test
    fun `缓存用量与清理都不包含下载目录`() {
        val source = viewModel.readText()
        assertFalse(
            "缓存总量不能把下载目录加进来",
            source.contains("cacheDirBytes() + downloader.directorySizeBytes()"),
        )
        val usageBody = source.substringAfter("private fun currentUsage()", "")
            .substringBefore("private fun")
        assertTrue(
            "用量里要单列播放缓存",
            usageBody.contains("playbackCacheBytes()"),
        )
        assertTrue(
            "用量里要单列下载占用，而不是加进缓存",
            usageBody.contains("downloadBytes = downloader.directorySizeBytes()"),
        )
        val clearBody = source.substringAfter("fun clearCaches()", "").substringBefore("fun ")
        assertTrue(
            "清除缓存要清播放缓存、其余缓存目录和旧版音乐缓存",
            clearBody.contains("audioCache.clear()") &&
                clearBody.contains("RemoteAuthDataSources.clearCache()") &&
                clearBody.contains("clearOtherCacheDirs()"),
        )
        assertFalse(
            "清除缓存不能删下载的音乐",
            clearBody.contains("downloader.clearCache()"),
        )
        assertTrue(
            "清完必须重算缓存",
            clearBody.contains("currentUsage()"),
        )
    }
}
