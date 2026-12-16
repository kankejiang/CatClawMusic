package com.catclaw.music.kt.lyrico.ui

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.data.repository.netease.NeteaseCatalogRepository
import com.catclaw.music.kt.lyrico.write.EditableTags
import com.catclaw.music.kt.lyrico.write.TagEditor
import com.catclaw.music.kt.lyrico.write.TagReadOutcome
import com.catclaw.music.kt.lyrico.write.isRemoteAudioPath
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
    /** 远程曲（WebDAV/SMB）：匹配结果落到曲库，不改 NAS 文件、也不重命名 */
    val remote: Boolean = false,
    val filenameSupported: Boolean = true,
) {
    val dirty: Boolean get() = original != null && original != edited
}

@HiltViewModel
class MetadataEditViewModel @Inject constructor(
    private val tagEditor: TagEditor,
    private val catalog: NeteaseCatalogRepository,
    private val libraryDao: LibraryDao,
) : ViewModel() {

    private val _state = MutableStateFlow(MetadataEditUiState())
    val state: StateFlow<MetadataEditUiState> = _state.asStateFlow()

    fun prepare(target: LyricsMatchTarget) {
        if (_state.value.target?.songId == target.songId) return
        _state.value = MetadataEditUiState(target = target, remote = isRemoteAudioPath(target.filePath))
        if (isRemoteAudioPath(target.filePath)) {
            _state.update { it.copy(loading = true, filenameSupported = false) }
            viewModelScope.launch {
                val row = libraryDao.songById(target.songId)
                val artistName = row?.artistId?.takeIf { it > 0 }
                    ?.let { libraryDao.artistName(it) }.orEmpty()
                val albumName = row?.albumId?.takeIf { it > 0 }
                    ?.let { libraryDao.albumTitle(it) }.orEmpty()
                val tags = EditableTags(
                    title = row?.title ?: target.title,
                    artist = artistName.ifBlank { target.artist },
                    album = albumName.ifBlank { target.album },
                    albumArtist = artistName.ifBlank { target.artist },
                    genre = row?.genre.orEmpty(),
                    date = row?.year?.takeIf { it > 0 }?.toString().orEmpty(),
                    trackNumber = row?.trackNumber?.takeIf { it > 0 }?.toString().orEmpty(),
                )
                _state.update {
                    it.copy(
                        loading = false,
                        original = tags,
                        edited = tags,
                        supported = true,
                        remote = true,
                        filenameSupported = false,
                    )
                }
            }
            return
        }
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

}
