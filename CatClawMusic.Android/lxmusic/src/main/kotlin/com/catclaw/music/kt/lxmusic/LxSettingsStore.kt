package com.catclaw.music.kt.lxmusic

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * LX 的设置（SharedPreferences，与项目既有设置同一套做法）：
 * 启用源、默认源、播放音质、搜索页开关、列表展示项。
 *
 * 这些值此前只有存储没有 UI；LX 设置页与列表渲染都从这里读。
 */
class LxSettingsStore(context: Context) {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private val _enabledSources = MutableStateFlow(loadEnabledSources())
    val enabledSources: StateFlow<Set<String>> = _enabledSources.asStateFlow()

    private val _defaultSource = MutableStateFlow(prefs.getString(KEY_DEFAULT_SOURCE, "kw") ?: "kw")
    val defaultSource: StateFlow<String> = _defaultSource.asStateFlow()

    private val _quality = MutableStateFlow(prefs.getString(KEY_QUALITY, "320k") ?: "320k")
    val quality: StateFlow<String> = _quality.asStateFlow()

    private val _showHotSearch = MutableStateFlow(readBool(KEY_SHOW_HOT_SEARCH, true))
    val showHotSearch: StateFlow<Boolean> = _showHotSearch.asStateFlow()

    private val _showHistorySearch = MutableStateFlow(readBool(KEY_SHOW_HISTORY_SEARCH, true))
    val showHistorySearch: StateFlow<Boolean> = _showHistorySearch.asStateFlow()

    private val _showSource = MutableStateFlow(readBool(KEY_LIST_SHOW_SOURCE, true))
    val showSource: StateFlow<Boolean> = _showSource.asStateFlow()

    private val _showAlbum = MutableStateFlow(readBool(KEY_LIST_SHOW_ALBUM, false))
    val showAlbum: StateFlow<Boolean> = _showAlbum.asStateFlow()

    private val _showInterval = MutableStateFlow(readBool(KEY_LIST_SHOW_INTERVAL, true))
    val showInterval: StateFlow<Boolean> = _showInterval.asStateFlow()

    fun setEnabledSources(ids: Set<String>) {
        val valid = ids.filter { LxSourceRegistry.byId(it) != null }.toSet()
            .ifEmpty { LxSourceRegistry.ids().toSet() }
        prefs.edit().putStringSet(KEY_ENABLED_SOURCES, valid).apply()
        _enabledSources.value = valid
        if (_defaultSource.value !in valid) setDefaultSource(valid.first())
    }

    fun setDefaultSource(id: String) {
        if (LxSourceRegistry.byId(id) == null) return
        prefs.edit().putString(KEY_DEFAULT_SOURCE, id).apply()
        _defaultSource.value = id
    }

    fun setQuality(quality: String) {
        if (LxQuality.rank(quality) >= LxQuality.ORDER.size) return
        prefs.edit().putString(KEY_QUALITY, quality).apply()
        _quality.value = quality
    }

    fun setShowHotSearch(value: Boolean) = writeBool(KEY_SHOW_HOT_SEARCH, value) { _showHotSearch.value = it }

    fun setShowHistorySearch(value: Boolean) =
        writeBool(KEY_SHOW_HISTORY_SEARCH, value) { _showHistorySearch.value = it }

    fun setListShowSource(value: Boolean) = writeBool(KEY_LIST_SHOW_SOURCE, value) { _showSource.value = it }

    fun setListShowAlbum(value: Boolean) = writeBool(KEY_LIST_SHOW_ALBUM, value) { _showAlbum.value = it }

    fun setListShowInterval(value: Boolean) = writeBool(KEY_LIST_SHOW_INTERVAL, value) { _showInterval.value = it }

    private fun loadEnabledSources(): Set<String> {
        val saved = prefs.getStringSet(KEY_ENABLED_SOURCES, null) ?: return LxSourceRegistry.ids().toSet()
        val valid = saved.filter { LxSourceRegistry.byId(it) != null }.toSet()
        return valid.ifEmpty { LxSourceRegistry.ids().toSet() }
    }

    private fun readBool(key: String, fallback: Boolean): Boolean = prefs.getBoolean(key, fallback)

    private inline fun writeBool(key: String, value: Boolean, update: (Boolean) -> Unit) {
        prefs.edit().putBoolean(key, value).apply()
        update(value)
    }

    private companion object {
        const val PREFS = "lx_music"
        const val KEY_ENABLED_SOURCES = "enabled_sources"
        const val KEY_DEFAULT_SOURCE = "default_source"
        const val KEY_QUALITY = "quality"
        const val KEY_SHOW_HOT_SEARCH = "show_hot_search"
        const val KEY_SHOW_HISTORY_SEARCH = "show_history_search"
        const val KEY_LIST_SHOW_SOURCE = "list_show_source"
        const val KEY_LIST_SHOW_ALBUM = "list_show_album"
        const val KEY_LIST_SHOW_INTERVAL = "list_show_interval"
    }
}
