package com.catclaw.music.kt.ui.settings

import android.content.Context
import android.content.Intent
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import com.catclaw.music.kt.core.audio.AudioCache
import com.catclaw.music.kt.core.playback.RemoteAuthDataSources
import com.catclaw.music.kt.core.ai.LlmConfig
import com.catclaw.music.kt.core.ai.OpenAiCompatibleClient
import com.catclaw.music.kt.core.theme.AppearanceMode
import com.catclaw.music.kt.core.ai.ChatMemoryRules
import com.catclaw.music.kt.data.ai.ChatMemoryStore
import com.catclaw.music.kt.data.ai.LlmConfigStore
import com.catclaw.music.kt.data.lyrics.DesktopLyricSettings
import com.catclaw.music.kt.data.lyrics.DesktopLyricStatus
import com.catclaw.music.kt.data.download.MusicDownloader
import com.catclaw.music.kt.data.lyrics.OverlayPermission
import com.catclaw.music.kt.data.settings.AppearanceSettings
import com.catclaw.music.kt.data.settings.DiscoverBackground
import com.catclaw.music.kt.data.settings.CacheSettings
import com.catclaw.music.kt.data.settings.SettingsReset
import com.catclaw.music.kt.data.sync.NetworkSyncRepository
import com.catclaw.music.kt.ui.theme.ThemeStore
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@HiltViewModel
class SettingsViewModel @Inject constructor(
    @ApplicationContext private val context: Context,
    private val themeStore: ThemeStore,
    private val desktopLyric: DesktopLyricSettings,
    private val lyricStatus: DesktopLyricStatus,
    private val cacheSettings: CacheSettings,
    private val audioCache: AudioCache,
    private val downloader: MusicDownloader,
    private val appearance: AppearanceSettings,
    private val llmStore: LlmConfigStore,
    private val llmClient: OpenAiCompatibleClient,
    private val memory: ChatMemoryStore,
    private val settingsReset: SettingsReset,
    private val networkSyncRepository: NetworkSyncRepository,
) : ViewModel() {

    /** 网络同步入口只在存在已启用 WebDAV 连接时可用；SMB/其他协议后续扩展。 */
    val hasWebDav: StateFlow<Boolean> = networkSyncRepository.observeWebDavProfiles()
        .map { it.isNotEmpty() }
        .stateIn(viewModelScope, SharingStarted.Eagerly, false)

    /**
     * 「重置所有设置」：清空全部 SharedPreferences 存储。
     * 回调给页面的是被清掉的存储数——页面用它报"重置了 N 项"，而不是写死一个数字。
     */
    fun resetAllSettings(onDone: (Int) -> Unit) {
        viewModelScope.launch(Dispatchers.IO) {
            val cleared = settingsReset.resetNow().size
            withContext(Dispatchers.Main) { onDone(cleared) }
        }
    }

    /**
     * Yuki 的长期记忆。模型自己提炼出来的东西必须看得见、删得掉 ——
     * "它记住了我什么"这个问题不该只有模型知道答案。
     */
    val memories: StateFlow<List<ChatMemoryRules.Item>> = memory.items

    fun addMemory(content: String) {
        viewModelScope.launch { memory.add(content) }
    }

    fun removeMemory(id: String) {
        viewModelScope.launch { memory.remove(id) }
    }

    fun clearMemory() {
        viewModelScope.launch { memory.clear() }
    }

    val cacheSizeMb: StateFlow<Int> = cacheSettings.sizeMb

    /**
     * 缓存/下载分开统计：上限只约束播放缓存，下载文件是用户主动保存的，不该算进这个上限。
     * 以前把两者加在一起显示，才出现"上限 500MB、已用 1.2GB"的假象。
     */
    data class CacheUsage(
        val playbackBytes: Long = 0L,
        val otherCacheBytes: Long = 0L,
        val downloadBytes: Long = 0L,
    )

    /** 缓存占用与下载目录都要现算，所以做成手动刷新的快照而不是 Flow */
    private val _cacheUsage = MutableStateFlow(CacheUsage())
    val cacheUsage: StateFlow<CacheUsage> = _cacheUsage.asStateFlow()

    fun refreshCacheUsage() {
        viewModelScope.launch(Dispatchers.IO) {
            _cacheUsage.value = currentUsage()
        }
    }

    fun setCacheSizeMb(value: Int) {
        cacheSettings.setSizeMb(value)
        val mb = cacheSettings.sizeMb.value
        audioCache.maxSizeBytes = mb.toLong() * 1024L * 1024L
        // 播放缓存（media3）也受这个上限约束，但它的淘汰器只能在构造时给定：
        // 本次改完下次启动生效，启动时 trimIfOverLimit 会把超出的旧数据清掉。
        RemoteAuthDataSources.configureLimitMb(mb)
    }

    /** 应用私有缓存目录（`cacheDir`）总大小；下载目录单独统计，不属于缓存。 */
    private fun cacheDirBytes(): Long = runCatching {
        context.cacheDir.walkTopDown().filter { it.isFile }.sumOf { it.length() }
    }.getOrDefault(0L)

    /** 清除缓存：只清应用私有缓存，不动公共下载目录里的音乐。 */
    fun clearCaches() {
        viewModelScope.launch(Dispatchers.IO) {
            audioCache.clear()
            // player_cache 不能直接删目录：SimpleCache 还在进程里，
            // 只删文件会把索引指向「有长度、没内容」的坏数据
            RemoteAuthDataSources.clearCache()
            clearOtherCacheDirs()
            RemoteAuthDataSources.trimToLimit()
            _cacheUsage.value = currentUsage()
        }
    }

    private fun currentUsage(): CacheUsage {
        val totalCache = cacheDirBytes()
        val playback = playbackCacheBytes()
        return CacheUsage(
            playbackBytes = playback,
            otherCacheBytes = (totalCache - playback).coerceAtLeast(0L),
            downloadBytes = downloader.directorySizeBytes(),
        )
    }

    private fun playbackCacheBytes(): Long = runCatching {
        File(context.cacheDir, RemoteAuthDataSources.CACHE_DIR_NAME)
            .walkTopDown()
            .filter { it.isFile }
            .sumOf { it.length() }
    }.getOrDefault(0L)

    /**
     * 两个由各自组件负责的缓存目录已单独清理，剩下的大多是图片缓存、诊断包、临时文件，
     * 直接删目录即可，写入方下次用到会重建。
     */
    private fun clearOtherCacheDirs() {
        val managed = setOf(RemoteAuthDataSources.CACHE_DIR_NAME, "music_cache")
        context.cacheDir.listFiles()?.forEach { dir ->
            if (dir.name !in managed) runCatching { dir.deleteRecursively() }
        }
        // 远程封面 URL/内嵌图缓存放在 filesDir（重启、离线仍可显示），清缓存时一并清掉。
        runCatching { File(context.filesDir, "remote_cover_cache").deleteRecursively() }
    }

    fun downloadDirectory(): String = downloader.directoryPath()

    val startupIndex: StateFlow<Int> = appearance.startupIndex
    val monetEnabled: StateFlow<Boolean> = appearance.monetEnabled
    val frostedBgEnabled: StateFlow<Boolean> = appearance.frostedBgEnabled
    val hasCustomBackground: StateFlow<Boolean> = appearance.customBgPath
        .map { it != null }
        .stateIn(viewModelScope, SharingStarted.Eagerly, appearance.customBgPath.value != null)

    fun setStartupIndex(value: Int) = appearance.setStartupIndex(value)

    /** 发现页背景（三选一） */
    val discoverBackground: StateFlow<DiscoverBackground> = appearance.discoverBackground

    fun setDiscoverBackground(mode: DiscoverBackground) = appearance.setDiscoverBackground(mode)

    fun setMonetEnabled(value: Boolean) = appearance.setMonetEnabled(value)

    fun setFrostedBgEnabled(value: Boolean) = appearance.setFrostedBgEnabled(value)

    /**
     * 把选中的图复制进应用私有的 backgrounds 目录，文件名固定 `custom_bg.<ext>` 覆盖上一张 ——
     * 与 C# `AppearanceSettingsViewModel.cs:140-149` 同做法（不留原始 URI，重启后还能读）。
     * @return 成功与否
     */
    fun importCustomBackground(uri: android.net.Uri): Boolean {
        val ext = context.contentResolver.getType(uri)?.substringAfterLast('/', "")?.let {
            if (it.contains("jpeg") || it.contains("jpg")) "jpg" else if (it.contains("png")) "png" else "jpg"
        } ?: "jpg"
        val dest = java.io.File(context.filesDir, "backgrounds").apply { mkdirs() }
        val target = java.io.File(dest, "custom_bg.$ext")
        return runCatching {
            context.contentResolver.openInputStream(uri)?.use { input ->
                target.outputStream().use { input.copyTo(it) }
            } ?: return false
            appearance.setCustomBackground(target.absolutePath)
            true
        }.getOrDefault(false)
    }

    fun clearCustomBackground() = appearance.setCustomBackground(null)

    val mode: StateFlow<AppearanceMode> = themeStore.mode
    /**
     * 设置页要的是**用户意图**，两个都得单独给：
     * 窗口没起来时（权限被回收、服务被杀、刚装完还没附加）若这里也显示"关"，
     * 用户点开关会写成开、界面却仍是关——开关看起来是坏的，
     * 而字号/透明度/颜色这些行还被它挡住完全进不去（真机复现过）。
     */
    val desktopLyricWanted: StateFlow<Boolean> = desktopLyric.enabled
    val desktopLyricAttached: StateFlow<Boolean> = lyricStatus.attached
    val desktopLyricLocked: StateFlow<Boolean> = desktopLyric.locked
    val desktopLyricFontSize: StateFlow<Float> = desktopLyric.fontSizeSp
    val desktopLyricDoubleLine: StateFlow<Boolean> = desktopLyric.doubleLine
    val desktopLyricTextColor: StateFlow<Int> = desktopLyric.textColor
    val desktopLyricHighlightColor: StateFlow<Int> = desktopLyric.highlightColor


    fun setDesktopLyricFontSize(size: Float) = desktopLyric.setFontSize(size)

    fun setDesktopLyricDoubleLine(value: Boolean) = desktopLyric.setDoubleLine(value)

    /** 两个颜色都只写设置；悬浮窗那条 onStyleChanged 会就地重绘（#35 已验过这条链） */
    fun setDesktopLyricTextColor(argb: Int) = desktopLyric.setTextColor(argb)

    fun setDesktopLyricHighlightColor(argb: Int) = desktopLyric.setHighlightColor(argb)

    fun setMode(mode: AppearanceMode) = themeStore.setMode(mode)

    /** @return false 表示缺悬浮窗权限，调用方应转去系统设置授权 */
    fun setDesktopLyric(enabled: Boolean): Boolean {
        if (!enabled) {
            desktopLyric.setEnabled(false)
            return true
        }
        if (!OverlayPermission.granted(context)) return false
        desktopLyric.setEnabled(true)
        return true
    }

    fun setDesktopLyricLocked(locked: Boolean) = desktopLyric.setLocked(locked)

    fun overlayPermissionIntent(): Intent = OverlayPermission.requestIntent(context)

    // ── AI 设置域 ────────────────────────────────────────────────

    val llmConfigs: StateFlow<List<LlmConfig>> = llmStore.configs
    val currentConfigName: StateFlow<String> = llmStore.currentName

    var maxToolRounds: Int
        get() = llmStore.maxToolRounds
        set(value) {
            llmStore.maxToolRounds = value
        }

    var reasoningEffort: String
        get() = llmStore.reasoningEffort
        set(value) {
            llmStore.reasoningEffort = value
        }

    fun saveConfig(config: LlmConfig) = llmStore.save(config)

    fun deleteConfig(name: String) = llmStore.delete(name)

    fun useConfig(name: String) = llmStore.setCurrentName(name)

    /**
     * 连通性测试。`OpenAiCompatibleClient.testConnection` 是**阻塞**调用（内部就是同步读 SSE/HTTP），
     * 所以必须挪到 IO 线程，结果再回主线程给 UI —— 与 C# 那边同一约束。
     */
    fun testConnection(onResult: (Boolean) -> Unit) {
        viewModelScope.launch(Dispatchers.IO) {
            val ok = runCatching { llmClient.testConnection() }.getOrDefault(false)
            withContext(Dispatchers.Main) { onResult(ok) }
        }
    }

    /**
     * 「获取模型列表」。同一条阻塞约束，另外**拿的是页面上这份草稿**：
     * 用户通常是先填好 URL/Key 再点它，读当前生效配置会拉回另一个账号的模型。
     */
    fun fetchModels(config: LlmConfig, onResult: (List<String>) -> Unit) {
        viewModelScope.launch(Dispatchers.IO) {
            val models = runCatching { llmClient.listModels(config) }.getOrDefault(emptyList())
            withContext(Dispatchers.Main) { onResult(models) }
        }
    }
}
