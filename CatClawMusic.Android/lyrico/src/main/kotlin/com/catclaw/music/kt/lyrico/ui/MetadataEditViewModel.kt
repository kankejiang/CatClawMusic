package com.catclaw.music.kt.lyrico.ui

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.data.library.LibraryFileRenamer
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.data.repository.netease.NeteaseCatalogRepository
import com.catclaw.music.kt.lyrico.write.EditableTags
import com.catclaw.music.kt.lyrico.write.TagEditor
import com.catclaw.music.kt.lyrico.write.TagReadOutcome
import com.catclaw.music.kt.lyrico.write.TagSyncService
import com.catclaw.music.kt.lyrico.write.TagWriteOutcome
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

data class MetadataEditUiState(
    val target: LyricsMatchTarget? = null,
    val loading: Boolean = false,
    val saving: Boolean = false,
    val original: EditableTags? = null,
    val edited: EditableTags = EditableTags(),
    val message: String? = null,
    /** 当前歌曲在库里的既有属性，用于同步时保留未编辑字段 */
    val currentGenre: String? = null,
    val currentYear: Int = 0,
    val currentTrack: Int = 0,
    val supported: Boolean = true,
    /** 联网搜索弹层 */
    val searchOpen: Boolean = false,
    val searchQuery: String = "",
    val searching: Boolean = false,
    val searchResults: List<OnlineSong> = emptyList(),
    /** 是否已经点过搜索：避免刚打开弹层就显示“没有找到匹配结果” */
    val searchAttempted: Boolean = false,
    val renaming: Boolean = false,
) {
    val dirty: Boolean get() = original != null && original != edited
}

@HiltViewModel
class MetadataEditViewModel @Inject constructor(
    private val tagEditor: TagEditor,
    private val tagSync: TagSyncService,
    private val catalog: NeteaseCatalogRepository,
    private val fileRenamer: LibraryFileRenamer,
) : ViewModel() {

    private val _state = MutableStateFlow(MetadataEditUiState())
    val state: StateFlow<MetadataEditUiState> = _state.asStateFlow()

    fun prepare(target: LyricsMatchTarget) {
        if (_state.value.target?.songId == target.songId) return
        _state.value = MetadataEditUiState(target = target)
        viewModelScope.launch {
            _state.update { it.copy(loading = true) }
            when (val outcome = tagEditor.read(target.filePath)) {
                is TagReadOutcome.Success -> _state.update {
                    it.copy(
                        loading = false,
                        original = outcome.tags,
                        edited = outcome.tags,
                        supported = true,
                    )
                }
                is TagReadOutcome.Unsupported -> _state.update {
                    it.copy(loading = false, supported = false, message = outcome.reason)
                }
                is TagReadOutcome.Failed -> _state.update {
                    it.copy(loading = false, supported = false, message = "读取失败：${outcome.message}")
                }
            }
        }
    }

    fun update(transform: (EditableTags) -> EditableTags) =
        _state.update { it.copy(edited = transform(it.edited)) }

    fun updateCurrentAttributes(genre: String?, year: Int, track: Int) = _state.update {
        it.copy(currentGenre = genre, currentYear = year, currentTrack = track)
    }

    fun consumeMessage() = _state.update { it.copy(message = null) }

    // ── 联网搜索歌曲信息 ──────────────────────────────────────────────

    fun openSearch() = _state.update {
        val seed = listOf(it.edited.title, it.edited.artist)
            .filter { part -> part.isNotBlank() }
            .ifEmpty { listOf(it.target?.title.orEmpty(), it.target?.artist.orEmpty()) }
            .filter { part -> part.isNotBlank() }
            .joinToString(" ")
        it.copy(
            searchOpen = true,
            searchQuery = seed,
            searchResults = emptyList(),
            searchAttempted = false,
            message = null,
        )
    }

    fun closeSearch() = _state.update { it.copy(searchOpen = false, searching = false) }

    fun updateSearchQuery(query: String) =
        _state.update { it.copy(searchQuery = query, searchAttempted = false) }

    fun runSearch() {
        val query = _state.value.searchQuery.trim()
        if (query.isEmpty() || _state.value.searching) return
        viewModelScope.launch {
            _state.update { it.copy(searching = true, message = null) }
            val results = runCatching { catalog.searchSongs(query, pageSize = 10) }.getOrNull()
            _state.update {
                it.copy(
                    searching = false,
                    searchAttempted = true,
                    searchResults = results.orEmpty(),
                    message = when {
                        results == null -> "搜索失败，检查网络"
                        results.isEmpty() -> "没有找到匹配结果"
                        else -> null
                    },
                )
            }
        }
    }

    /** 选中一条在线结果：填标题/歌手/专辑/专辑艺人，其余字段不动 */
    fun applySearchResult(song: OnlineSong) = _state.update {
        it.copy(
            edited = it.edited.copy(
                title = song.title,
                artist = song.artist,
                album = song.album.ifBlank { it.edited.album },
                albumArtist = it.edited.albumArtist.ifBlank { song.artist },
            ),
            searchOpen = false,
            message = "已填入：${song.title} - ${song.artist}",
        )
    }

    // ── 把标签写进文件名 ─────────────────────────────────────────────

    fun writeFilename() {
        val s = _state.value
        val target = s.target ?: return
        if (s.renaming) return
        viewModelScope.launch {
            _state.update { it.copy(renaming = true, message = null) }
            when (val outcome = fileRenamer.renameToTags(
                songId = target.songId,
                filePath = target.filePath,
                title = s.edited.title,
                artist = s.edited.artist,
            )) {
                is LibraryFileRenamer.Result.Success -> _state.update {
                    it.copy(
                        renaming = false,
                        target = it.target?.copy(filePath = outcome.newPath),
                        message = if (outcome.changed) {
                            "已重命名为 ${outcome.newName}"
                        } else {
                            "文件名已符合「歌手 - 歌名」格式"
                        },
                    )
                }
                is LibraryFileRenamer.Result.Failure -> _state.update {
                    it.copy(renaming = false, message = "重命名失败：${outcome.reason}")
                }
            }
        }
    }

    fun save() {
        val s = _state.value
        val target = s.target ?: return
        val original = s.original ?: return
        if (s.saving || !s.dirty) return
        viewModelScope.launch {
            _state.update { it.copy(saving = true, message = null) }
            when (val outcome = tagEditor.write(target.filePath, original, s.edited)) {
                is TagWriteOutcome.Success -> {
                    if (outcome.changed.isEmpty()) {
                        _state.update { it.copy(saving = false, message = "没有改动") }
                        return@launch
                    }
                    // 同步曲库：否则回列表还是旧标题
                    val synced = runCatching {
                        tagSync.sync(
                            songId = target.songId,
                            edited = s.edited,
                            currentGenre = s.currentGenre,
                            currentYear = s.currentYear,
                            currentTrack = s.currentTrack,
                        )
                    }.onFailure {
                        // 之前这里直接 getOrDefault(false)，同步失败被完全吞掉：
                        // 用户看到「已写入但标题没变」，日志里也没有任何线索。
                        com.catclaw.music.kt.core.diagnostic.AppLog.w(
                            "LyricoTagSync",
                            "曲库同步失败 songId=${target.songId}",
                            it,
                        )
                    }.getOrDefault(false)
                    _state.update {
                        it.copy(
                            saving = false,
                            original = s.edited,
                            message = buildString {
                                append("已写入 ")
                                append(outcome.changed.size)
                                append(" 个字段")
                                if (synced) append("，曲库已同步")
                            },
                        )
                    }
                }
                is TagWriteOutcome.Unsupported -> _state.update {
                    it.copy(saving = false, message = "无法写入：${outcome.reason}")
                }
                is TagWriteOutcome.Failed -> _state.update {
                    it.copy(saving = false, message = "写入失败：${outcome.message}")
                }
            }
        }
    }
}
