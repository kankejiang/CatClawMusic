package com.catclaw.music.kt.lxmusic.scripts

import android.content.Context
import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.lxmusic.runtime.LxHostApi
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/**
 * 用户音源脚本的调度器。
 *
 * 取链顺序与 lx 一致：启用的脚本按列表顺序逐个尝试，第一个成功即返回；
 * 全部失败返回 null，由上层回退到「无脚本」错误提示。
 */
@Singleton
class LxUserScriptManager @Inject constructor(
    private val host: LxHostApi,
    @ApplicationContext private val context: Context,
) {

    private val store = LxScriptStore(context)
    private val mutex = Mutex()

    private var runtimes: List<LxScriptRuntime> = emptyList()
    private var loadedSignature: String = ""

    private val preloadScript: String by lazy {
        context.assets.open("lx/user-api-preload.js").bufferedReader().use { it.readText() }
    }

    fun scripts(): List<LxScriptInfo> = store.list()

    fun upsert(script: LxScriptInfo) {
        store.upsert(script)
        invalidate()
    }

    fun delete(id: String) {
        store.delete(id)
        invalidate()
    }

    fun setEnabled(id: String, enabled: Boolean) {
        store.setEnabled(id, enabled)
        invalidate()
    }

    /** 上移/下移脚本（delta = -1 / +1），改变取链尝试顺序 */
    fun move(id: String, delta: Int) {
        store.move(id, delta)
        invalidate()
    }

    /**
     * 脚本主动上报的更新提示（`lx.send(showUpdateAlert)`）。
     * 只在脚本已被取链加载过之后才有值；管理页展示它，不弹窗打断播放。
     */
    fun updateAlerts(): Map<String, String> = runtimes
        .mapNotNull { runtime -> runtime.updateAlert?.let { runtime.info.id to it } }
        .toMap()

    fun invalidate() {
        loadedSignature = ""
    }

    /** 取直链；没有任何可用脚本时返回 null。 */
    suspend fun musicUrl(source: String, musicInfoJson: String, quality: String): String? {
        ensureLoaded()
        for (runtime in runtimes) {
            val url = withContext(Dispatchers.IO) {
                runCatching { runtime.musicUrl(source, musicInfoJson, quality) }.getOrNull()
            }
            if (!url.isNullOrBlank()) {
                AppLog.d(TAG, "musicUrl by '${runtime.info.name}' source=$source")
                return url
            }
        }
        return null
    }

    /** 脚本声明的能力（设置页展示 / 诊断用）。 */
    fun capabilities(): Map<String, Set<String>> = buildMap {
        runtimes.forEach { runtime ->
            runtime.initInfo?.sources?.forEach { (source, actions) ->
                put(source, (get(source) ?: emptySet()) + actions)
            }
        }
    }

    /** 强制加载所有启用脚本（管理页进入时调用：更新提示/日志/能力都依赖加载结果）。 */
    suspend fun ensureAllLoaded() {
        ensureLoaded()
    }

    /** 每个脚本的运行日志（console + 加载结果），管理页「日志」用。 */
    fun logs(): Map<String, List<String>> = runtimes.associate { it.info.id to it.logSnapshot() }

    /** 启用脚本声明的可用音质（取链降级用；未加载时会先加载一遍）。 */
    suspend fun qualitiesFor(source: String): Set<String> {
        ensureLoaded()
        return buildSet {
            runtimes.forEach { runtime -> runtime.initInfo?.qualitiesFor(source)?.let { addAll(it) } }
        }
    }

    fun close() {
        runtimes.forEach { runCatching { it.close() } }
        runtimes = emptyList()
        loadedSignature = ""
    }

    private suspend fun ensureLoaded() = mutex.withLock {
        val enabled = store.list().filter { it.enabled }
        val signature = enabled.joinToString("|") { "${it.id}:${it.script.length}:${it.script.hashCode()}" }
        if (signature == loadedSignature) return@withLock
        withContext(Dispatchers.IO) {
            runtimes.forEach { runCatching { it.close() } }
            runtimes = enabled.mapNotNull { info ->
                val runtime = LxScriptRuntime(info, host, preloadScript)
                if (runtime.load()) {
                    AppLog.i(TAG, "script loaded: ${info.name}")
                    runtime
                } else {
                    AppLog.w(TAG, "script failed: ${info.name} -> ${runtime.error}")
                    runCatching { runtime.close() }
                    null
                }
            }
            loadedSignature = signature
        }
    }

    private companion object {
        const val TAG = "LxScriptManager"
    }
}
