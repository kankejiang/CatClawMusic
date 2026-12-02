package com.catclaw.music.kt.ui.lx

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.R
import com.catclaw.music.kt.lxmusic.scripts.LxScriptInfo
import com.catclaw.music.kt.lxmusic.scripts.LxScriptParser
import com.catclaw.music.kt.lxmusic.scripts.LxUserScriptManager
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 音源脚本管理页：导入 / 启停 / 删除。 */
@HiltViewModel
class LxScriptsViewModel @Inject constructor(
    @ApplicationContext private val context: Context,
    private val manager: LxUserScriptManager,
) : ViewModel() {

    data class UiState(
        val scripts: List<LxScriptInfo> = emptyList(),
        val message: String? = null,
        /** 脚本 id -> 它上报的更新提示 */
        val notices: Map<String, String> = emptyMap(),
        /** 脚本 id -> 运行日志（console + 加载结果） */
        val logs: Map<String, List<String>> = emptyMap(),
    )

    private val _state = MutableStateFlow(UiState(scripts = manager.scripts()))
    val state: StateFlow<UiState> = _state.asStateFlow()

    fun consumeMessage() = _state.update { it.copy(message = null) }

    fun importText(text: String) {
        if (!LxScriptParser.looksLikeScript(text)) {
            _state.update { it.copy(message = context.getString(R.string.lx_script_invalid)) }
            return
        }
        val info = LxScriptParser.parse(text)
        manager.upsert(info)
        refresh()
        _state.update { it.copy(message = context.getString(R.string.lx_script_imported, info.name)) }
    }

    fun importUri(uri: android.net.Uri, resolver: android.content.ContentResolver) {
        viewModelScope.launch {
            val text = withContext(Dispatchers.IO) {
                runCatching {
                    resolver.openInputStream(uri)?.bufferedReader()?.use { it.readText() }
                }.getOrNull()
            }
            if (text.isNullOrBlank()) {
                _state.update { it.copy(message = context.getString(R.string.lx_script_read_failed)) }
            } else {
                importText(text)
            }
        }
    }

    /** 从链接导入：lx 的脚本分发常见形态是给一个 https 直链（GitHub raw / jsdelivr）。 */
    fun importUrl(url: String) {
        val trimmed = url.trim()
        if (trimmed.isEmpty()) return
        viewModelScope.launch {
            _state.update { it.copy(message = context.getString(R.string.lx_script_downloading)) }
            val text = withContext(Dispatchers.IO) {
                runCatching {
                    val conn = java.net.URL(trimmed).openConnection() as java.net.HttpURLConnection
                    conn.connectTimeout = 15_000
                    conn.readTimeout = 20_000
                    conn.instanceFollowRedirects = true
                    try {
                        if (conn.responseCode !in 200..299) {
                            null
                        } else {
                            conn.inputStream.bufferedReader().use { it.readText() }
                        }
                    } finally {
                        conn.disconnect()
                    }
                }.getOrNull()
            }
            if (text.isNullOrBlank()) {
                _state.update { it.copy(message = context.getString(R.string.lx_script_download_failed)) }
            } else {
                importText(text)
            }
        }
    }

    fun setEnabled(id: String, enabled: Boolean) {
        manager.setEnabled(id, enabled)
        refresh()
    }

    fun delete(id: String) {
        manager.delete(id)
        refresh()
    }

    /** 调整取链优先级（列表顺序就是尝试顺序） */
    fun move(id: String, delta: Int) {
        manager.move(id, delta)
        refresh()
    }

    private fun refresh() {
        _state.update { it.copy(scripts = manager.scripts(), notices = manager.updateAlerts()) }
        viewModelScope.launch {
            runCatching { manager.ensureAllLoaded() }
            _state.update {
                it.copy(
                    scripts = manager.scripts(),
                    notices = manager.updateAlerts(),
                    logs = manager.logs(),
                )
            }
        }
    }

    fun logsFor(id: String): List<String> = _state.value.logs[id].orEmpty()
}
