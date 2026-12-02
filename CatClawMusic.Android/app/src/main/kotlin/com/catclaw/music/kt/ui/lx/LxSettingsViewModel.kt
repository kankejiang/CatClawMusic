package com.catclaw.music.kt.ui.lx

import androidx.lifecycle.ViewModel
import com.catclaw.music.kt.lxmusic.LxQuality
import com.catclaw.music.kt.lxmusic.LxSearchHistoryStore
import com.catclaw.music.kt.lxmusic.LxSettingsStore
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject

/** LX 设置页：默认源 / 启用源 / 播放音质 / 搜索页开关 / 列表展示项。 */
@HiltViewModel
class LxSettingsViewModel @Inject constructor(
    val settings: LxSettingsStore,
    val history: LxSearchHistoryStore,
) : ViewModel() {

    val qualities: List<String> = LxQuality.ORDER

    fun setQuality(quality: String) = settings.setQuality(quality)

    fun toggleSource(id: String, enabled: Boolean) {
        val current = settings.enabledSources.value
        settings.setEnabledSources(if (enabled) current + id else current - id)
    }

    fun setDefaultSource(id: String) = settings.setDefaultSource(id)

    fun setShowHotSearch(value: Boolean) = settings.setShowHotSearch(value)

    fun setShowHistorySearch(value: Boolean) = settings.setShowHistorySearch(value)

    fun setListShowSource(value: Boolean) = settings.setListShowSource(value)

    fun setListShowAlbum(value: Boolean) = settings.setListShowAlbum(value)

    fun setListShowInterval(value: Boolean) = settings.setListShowInterval(value)

    fun clearHistory() = history.clear()
}
