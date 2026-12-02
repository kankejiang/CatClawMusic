package com.catclaw.music.kt.lxmusic

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * LX 搜索历史（SharedPreferences，最多 20 条，去重、最新在最前）。
 *
 * 与 lx 移动端一致：搜索成功后记录关键词，空查询时在搜索页展示；可单条删除/清空。
 */
class LxSearchHistoryStore(context: Context) {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private val _items = MutableStateFlow(load())
    val items: StateFlow<List<String>> = _items.asStateFlow()

    fun add(keyword: String) {
        val word = keyword.trim()
        if (word.isEmpty()) return
        val next = (listOf(word) + _items.value.filter { !it.equals(word, ignoreCase = true) })
            .take(MAX)
        prefs.edit().putString(KEY, next.joinToString(SEPARATOR)).apply()
        _items.value = next
    }

    fun remove(keyword: String) {
        val next = _items.value.filter { it != keyword }
        prefs.edit().putString(KEY, next.joinToString(SEPARATOR)).apply()
        _items.value = next
    }

    fun clear() {
        prefs.edit().remove(KEY).apply()
        _items.value = emptyList()
    }

    private fun load(): List<String> {
        val raw = prefs.getString(KEY, null) ?: return emptyList()
        return raw.split(SEPARATOR).map { it.trim() }.filter { it.isNotEmpty() }.distinct().take(MAX)
    }

    private companion object {
        const val PREFS = "lx_music"
        const val KEY = "search_history"
        const val SEPARATOR = "\u0001"
        const val MAX = 20
    }
}
