package com.catclaw.music.kt.lyrico.ui

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsEncoder
import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsFormat
import com.catclaw.music.kt.lyrico.lyrics.LyricoToLyrics
import com.catclaw.music.kt.lyrico.search.LyricsCandidate
import com.catclaw.music.kt.lyrico.search.LyricsSearchService
import com.catclaw.music.kt.lyrico.settings.LyricsRuleEngine
import com.catclaw.music.kt.lyrico.settings.LyricoSettings
import com.catclaw.music.kt.lyrico.settings.LyricoSettingsStore
import com.catclaw.music.kt.lyrico.search.LyricsTarget
import com.catclaw.music.kt.lyrico.write.StagedLyrics
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.launch

/** 歌词匹配页打开时带的歌曲信息（详情页已有这些字段，不必再查一次库）。 */
data class LyricsMatchTarget(
    val songId: Int,
    val title: String,
    val artist: String = "",
    val album: String = "",
    val durationMs: Long = 0L,
    val filePath: String = "",
)

/** 一个候选项在界面上的展示形态 */
data class CandidateUi(
    val index: Int,
    val sourceName: String,
    val title: String,
    val artist: String,
    val album: String,
    val durationMs: Long,
    val synced: Boolean,
    val wordByWord: Boolean,
    val score: Double,
    val lineCount: Int,
)

data class LyricsMatchUiState(
    val target: LyricsMatchTarget? = null,
    val queryTitle: String = "",
    val queryArtist: String = "",
    val searching: Boolean = false,
    val writing: Boolean = false,
    val candidates: List<CandidateUi> = emptyList(),
    val selectedIndex: Int = -1,
    val preview: String = "",
    val format: LyricoLyricsFormat = LyricoLyricsFormat.PLAIN,
    /** 一次性提示（写入成功/失败），界面消费后清空 */
    val message: String? = null,
    val sourceErrors: List<String> = emptyList(),
    /**
     * 来源筛选：null = 全部；非 null = 只看这个来源。
     *
     * 只影响列表展示。[selectedIndex] 始终指向**原始候选列表**的下标，
     * 否则筛选后点写入会写错歌词。
     */
    val sourceFilter: String? = null,
) {
    /** 当前候选里出现过的来源（按出现顺序，用于生成筛选 chip） */
    val availableSources: List<String>
        get() = candidates.map { it.sourceName }.distinct()

    /** 应用筛选后要展示的候选（保留原 index，不动 selectedIndex 语义） */
    val visibleCandidates: List<CandidateUi>
        get() = sourceFilter?.let { f -> candidates.filter { it.sourceName == f } } ?: candidates
}

@HiltViewModel
class LyricsMatchViewModel @Inject constructor(
    private val searchService: LyricsSearchService,
    private val settingsStore: LyricoSettingsStore,
) : ViewModel() {

    private val _state = MutableStateFlow(LyricsMatchUiState())
    val state: StateFlow<LyricsMatchUiState> = _state.asStateFlow()

    /** 原始候选（含完整歌词），只在这里保存，界面拿不到结构化数据也不能改它 */
    private var rawCandidates: List<LyricsCandidate> = emptyList()

    fun prepare(target: LyricsMatchTarget) {
        if (_state.value.target?.songId == target.songId) return
        rawCandidates = emptyList()
        _state.value = LyricsMatchUiState(
            target = target,
            queryTitle = target.title,
            queryArtist = target.artist,
        )
    }

    fun setQueryTitle(value: String) = _state.update { it.copy(queryTitle = value) }

    fun setQueryArtist(value: String) = _state.update { it.copy(queryArtist = value) }

    fun setFormat(format: LyricoLyricsFormat) {
        _state.update { it.copy(format = format) }
        refreshPreview()
    }

    fun search() {
        val s = _state.value
        val target = s.target ?: return
        if (s.searching) return
        val query = LyricsTarget(
            title = s.queryTitle.trim().ifBlank { target.title },
            artist = s.queryArtist.trim(),
            album = target.album,
            durationMs = target.durationMs,
        )
        viewModelScope.launch {
            _state.update { it.copy(searching = true, message = null, sourceErrors = emptyList()) }
            // 先到先返回：第一个源出结果就展示，其余源回来一个补一个。
            // 之前是等所有源结束（含一个必定超时的源），用户要干等 30 秒。
            var firstArrival = true
            runCatching {
                searchService.searchStream(query).collect { r ->
                    rawCandidates = r.candidates
                    val keepIndex = _state.value.selectedIndex
                    _state.update {
                        it.copy(
                            // 首个结果到达即结束「搜索中」，后续补充不打断用户操作
                            searching = false,
                            candidates = r.candidates.mapIndexed { index, c -> c.toUi(index) },
                            selectedIndex = when {
                                r.candidates.isEmpty() -> -1
                                // 已选过且仍在新列表范围内：保持用户选择，不要被刷新掉
                                !firstArrival && keepIndex in r.candidates.indices -> keepIndex
                                else -> 0
                            },
                            sourceErrors = r.errors,
                        )
                    }
                    if (firstArrival) {
                        firstArrival = false
                        refreshPreview()
                    }
                }
            }.onFailure { e ->
                _state.update {
                    it.copy(searching = false, message = "搜索失败：${e.message}", candidates = emptyList())
                }
            }
            _state.update { it.copy(searching = false) }
        }
    }

    fun select(index: Int) {
        _state.update { it.copy(selectedIndex = index) }
        refreshPreview()
    }

    fun consumeMessage() = _state.update { it.copy(message = null) }

    /**
     * 切换来源筛选。
     *
     * 切到某个源后，如果当前选中项不在这个源里，自动选中该源的第一条 ——
     * 否则会出现「列表里有内容但右侧预览是空的」。
     */
    fun setSourceFilter(source: String?) {
        _state.update { s ->
            val visible = source?.let { f -> s.candidates.filter { it.sourceName == f } } ?: s.candidates
            val keepSelected = visible.any { it.index == s.selectedIndex }
            s.copy(
                sourceFilter = source,
                selectedIndex = when {
                    visible.isEmpty() -> -1
                    keepSelected -> s.selectedIndex
                    else -> visible.first().index
                },
            )
        }
        refreshPreview()
    }

    /**
     * 把选中的候选编码成待保存内容，交给详情页暂存。
     * 这里不碰源文件；详情页点「保存」时才和封面/标签一起写入。
     */
    fun buildSelected(): StagedLyrics? {
        val s = _state.value
        val target = s.target ?: run {
            com.catclaw.music.kt.core.diagnostic.AppLog.w("LyricoWrite", "buildSelected(): target 为空")
            return null
        }
        val candidate = rawCandidates.getOrNull(s.selectedIndex) ?: run {
            com.catclaw.music.kt.core.diagnostic.AppLog.w(
                "LyricoWrite",
                "buildSelected(): 选中项无效 selectedIndex=${s.selectedIndex} " +
                    "rawCandidates=${rawCandidates.size} uiCandidates=${s.candidates.size}",
            )
            _state.update { it.copy(message = "请先在列表里选一个歌词来源") }
            return null
        }
        com.catclaw.music.kt.core.diagnostic.AppLog.d(
            "LyricoWrite",
            "buildSelected(): 开始 文件=${target.filePath} 格式=${s.format}",
        )

        val converted = LyricoToLyrics.convert(candidate.lyrics, fallbackTitle = target.title) ?: run {
            _state.update { it.copy(message = "该候选没有可用歌词") }
            return null
        }
        val lyrics = LyricsRuleEngine.applyTo(converted, settingsStore.current())
        val text = LyricoLyricsEncoder.encode(lyrics, s.format)
        if (text.isBlank()) {
            _state.update { it.copy(message = "编码后的歌词为空") }
            return null
        }
        return StagedLyrics(
            text = text,
            previewLines = lyrics.lines.map { it.text }.filter { it.isNotBlank() },
            format = s.format,
        )
    }

    private fun refreshPreview() {
        val s = _state.value
        val candidate = rawCandidates.getOrNull(s.selectedIndex)
        val lyrics = candidate?.let { LyricoToLyrics.convert(it.lyrics, fallbackTitle = s.target?.title) }
        // 预览与写入必须走同一套规则：否则「预览干净、写进去带制作人员行」
        val normalized = lyrics?.let { LyricsRuleEngine.applyTo(it, settingsStore.current()) }
        val preview = when {
            normalized == null -> ""
            // 预览用当前选中格式，所见即所写
            else -> LyricoLyricsEncoder.encode(normalized, s.format)
        }
        _state.update { it.copy(preview = preview) }
    }

    private fun LyricsCandidate.toUi(index: Int): CandidateUi {
        val lyrics = LyricoToLyrics.convert(this.lyrics, fallbackTitle = trackTitle)
        return CandidateUi(
            index = index,
            sourceName = sourceName,
            title = trackTitle,
            artist = artist,
            album = album,
            durationMs = durationMs,
            synced = isSynced,
            wordByWord = lyrics?.lines?.any { !it.wordTimestamps.isNullOrEmpty() } ?: false,
            score = score,
            lineCount = lyrics?.lines?.size ?: 0,
        )
    }
}
