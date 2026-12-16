package com.catclaw.music.kt.lyrico.ui

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.lyrico.search.CoverCandidate
import com.catclaw.music.kt.lyrico.search.CoverSearchService
import com.catclaw.music.kt.lyrico.search.LyricsTarget
import com.catclaw.music.kt.lyrico.write.StagedCover
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

data class CoverMatchUiState(
    val target: LyricsMatchTarget? = null,
    val searching: Boolean = false,
    val writing: Boolean = false,
    val covers: List<CoverCandidate> = emptyList(),
    /** url -> 缩略图（懒加载，失败为 null） */
    val thumbs: Map<String, Bitmap?> = emptyMap(),
    val selectedUrl: String? = null,
    val message: String? = null,
)

@HiltViewModel
class CoverMatchViewModel @Inject constructor(
    private val coverSearch: CoverSearchService,
) : ViewModel() {

    private val _state = MutableStateFlow(CoverMatchUiState())
    val state: StateFlow<CoverMatchUiState> = _state.asStateFlow()

    fun prepare(target: LyricsMatchTarget) {
        if (_state.value.target?.songId == target.songId) return
        _state.value = CoverMatchUiState(target = target)
    }

    fun search() {
        val target = _state.value.target ?: return
        if (_state.value.searching) return
        viewModelScope.launch {
            _state.update {
                it.copy(searching = true, message = null, covers = emptyList(), thumbs = emptyMap())
            }
            val query = LyricsTarget(target.title, target.artist, target.album, target.durationMs)
            // 先到先返回：第一个源出图就展示，其余源回来一个补一张。
            // 之前等所有源（含卡住的那个），用户要干等 30 秒。
            var firstArrival = true
            runCatching {
                coverSearch.searchStream(query).collect { covers ->
                    val keepUrl = _state.value.selectedUrl
                    _state.update {
                        it.copy(
                            searching = false,
                            covers = covers,
                            // 用户已选过且那张还在新列表里：保留选择，不要被刷新掉
                            selectedUrl = if (!firstArrival && keepUrl != null &&
                                covers.any { c -> c.url == keepUrl }
                            ) {
                                keepUrl
                            } else {
                                covers.firstOrNull()?.url
                            },
                        )
                    }
                    if (firstArrival) firstArrival = false
                    // 缩略图按顺序加载，避免一次性并发几十个请求
                    covers.take(24).forEach { c -> loadThumb(c.url) }
                }
            }
            _state.update { it.copy(searching = false) }
        }
    }

    fun select(url: String) = _state.update { it.copy(selectedUrl = url) }

    fun consumeMessage() = _state.update { it.copy(message = null) }

    /** 下载选中的封面，交给详情页暂存；这里不碰音频源文件。 */
    suspend fun resolveSelected(): StagedCover? {
        val s = _state.value
        val cover = s.covers.firstOrNull { it.url == s.selectedUrl } ?: run {
            _state.update { it.copy(message = "请先选一张封面") }
            return null
        }
        if (s.writing) return null
        _state.update { it.copy(writing = true, message = null) }
        val bytes = runCatching { coverSearch.download(cover.url) }.getOrNull()
        val data = bytes?.takeIf { it.isNotEmpty() }
        _state.update {
            it.copy(
                writing = false,
                message = if (data == null) "封面下载失败" else null,
            )
        }
        if (data == null) return null
        return StagedCover(bytes = data, mime = sniffCoverMime(data))
    }

    private fun loadThumb(url: String) {
        if (_state.value.thumbs.containsKey(url)) return
        viewModelScope.launch {
            val bitmap = withContext(Dispatchers.IO) {
                val bytes = coverSearch.download(url) ?: return@withContext null
                decodeSampled(bytes, targetPx = 320)
            }
            _state.update { it.copy(thumbs = it.thumbs + (url to bitmap)) }
        }
    }

    private fun decodeSampled(bytes: ByteArray, targetPx: Int): Bitmap? = runCatching {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        var sample = 1
        while (bounds.outWidth / sample > targetPx && sample < 8) sample *= 2
        val opts = BitmapFactory.Options().apply { inSampleSize = sample }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, opts)
    }.getOrNull()

    private fun sniffCoverMime(bytes: ByteArray): String {
        if (bytes.size < 12) return "image/jpeg"
        return when {
            bytes[0] == 0x89.toByte() && bytes[1] == 0x50.toByte() -> "image/png"
            bytes[0] == 'G'.code.toByte() && bytes[1] == 'I'.code.toByte() -> "image/gif"
            bytes[0] == 'R'.code.toByte() && bytes[1] == 'I'.code.toByte() -> "image/webp"
            else -> "image/jpeg"
        }
    }
}
