package com.catclaw.music.kt.ui.lx

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import com.catclaw.music.kt.lxmusic.LxBoard
import com.catclaw.music.kt.lxmusic.LxMusicRepository
import com.catclaw.music.kt.lxmusic.LxPlaylistGroupResult
import com.catclaw.music.kt.lxmusic.LxPlaylistItem
import com.catclaw.music.kt.lxmusic.LxSearchHistoryStore
import com.catclaw.music.kt.lxmusic.LxSettingsStore
import com.catclaw.music.kt.lxmusic.LxSong
import com.catclaw.music.kt.lxmusic.LxSongGroupResult
import com.catclaw.music.kt.lxmusic.LxSongListSort
import com.catclaw.music.kt.lxmusic.LxSongListTag
import com.catclaw.music.kt.lxmusic.LxSourceRegistry
import com.catclaw.music.kt.online.LxDownloadEnqueuer
import com.catclaw.music.kt.online.LxPlaylistImporter
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import android.content.Context
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/**
 * LX 音乐页的状态机：搜索（音乐/歌单）、排行榜、歌单广场、取链播放、下载、导入。
 *
 * 播放桥接与网易云一致：转成 core 的 `Song` 塞进现有队列；
 * 区别是 LX 的直链由用户音源脚本提供，没有脚本时这里给出明确提示而不是黑屏。
 */
@HiltViewModel
class LxMusicViewModel @Inject constructor(
    @ApplicationContext private val context: Context,
    private val repository: LxMusicRepository,
    private val settings: LxSettingsStore,
    private val historyStore: LxSearchHistoryStore,
    private val controller: PlayerController,
    private val playbackSession: PlaybackSessionStarter,
    private val importer: LxPlaylistImporter,
    private val downloadEnqueuer: LxDownloadEnqueuer,
) : ViewModel() {

    enum class SearchType { MUSIC, SONGLIST }

    data class MenuTarget(val song: LxSong, val queue: List<LxSong>)

    data class UiState(
        val query: String = "",
        val source: String = LxMusicRepository.SOURCE_ALL,
        val searchType: SearchType = SearchType.MUSIC,
        val loading: Boolean = false,
        val groups: List<LxSongGroupResult> = emptyList(),
        val playlistGroups: List<LxPlaylistGroupResult> = emptyList(),
        val page: Int = 1,
        val loadingMore: Boolean = false,
        val hasMore: Boolean = false,
        val error: String? = null,
        val hint: String? = null,
        val tab: Int = TAB_SEARCH,
        val hot: List<String> = emptyList(),
        val history: List<String> = emptyList(),
        val tips: List<String> = emptyList(),
        val boards: List<LxBoard> = emptyList(),
        val board: LxBoard? = null,
        val boardSongs: List<LxSong> = emptyList(),
        val boardPage: Int = 1,
        val boardHasMore: Boolean = false,
        val boardLoadingMore: Boolean = false,
        val songListTags: List<LxSongListTag> = emptyList(),
        val songListSorts: List<LxSongListSort> = emptyList(),
        val sortId: String = "",
        val songListTagId: String = "",
        val songLists: List<LxPlaylistItem> = emptyList(),
        val songListPage: Int = 1,
        val songListHasMore: Boolean = false,
        val songListLoadingMore: Boolean = false,
        val playlist: LxPlaylistItem? = null,
        val playlistSource: String = "",
        val playlistSongs: List<LxSong> = emptyList(),
        val playlistPage: Int = 1,
        val playlistHasMore: Boolean = false,
        val playlistLoadingMore: Boolean = false,
        val tabLoading: Boolean = false,
        val menu: MenuTarget? = null,
        /** 加入歌单弹窗：待加入歌曲与可选歌单 */
        val addSongs: List<LxSong>? = null,
        val playlistOptions: List<Pair<Int, String>> = emptyList(),
        val showHotSearch: Boolean = true,
        val showHistorySearch: Boolean = true,
        val showSource: Boolean = true,
        val showAlbum: Boolean = false,
        val showInterval: Boolean = true,
        val enabledSources: List<String> = LxSourceRegistry.ids(),
    )

    private val _state = MutableStateFlow(UiState())
    val state: StateFlow<UiState> = _state.asStateFlow()

    val sources get() = LxSourceRegistry.ALL

    /** 封面缓存：remoteId -> url（null 表示取过但失败，避免列表反复请求）。 */
    private val covers = ConcurrentHashMap<String, String>()
    private val coverMisses = ConcurrentHashMap.newKeySet<String>()

    private var tipJob: Job? = null

    init {
        viewModelScope.launch {
            historyStore.items.collect { items -> _state.update { it.copy(history = items) } }
        }
        viewModelScope.launch {
            settings.showHotSearch.collect { value -> _state.update { it.copy(showHotSearch = value) } }
        }
        viewModelScope.launch {
            settings.showHistorySearch.collect { value -> _state.update { it.copy(showHistorySearch = value) } }
        }
        viewModelScope.launch {
            settings.showSource.collect { value -> _state.update { it.copy(showSource = value) } }
        }
        viewModelScope.launch {
            settings.showAlbum.collect { value -> _state.update { it.copy(showAlbum = value) } }
        }
        viewModelScope.launch {
            settings.showInterval.collect { value -> _state.update { it.copy(showInterval = value) } }
        }
        viewModelScope.launch {
            settings.enabledSources.collect { ids ->
                val enabled = LxSourceRegistry.ALL.filter { it.id in ids }.map { it.id }
                _state.update { state ->
                    val source = if (state.source != LxMusicRepository.SOURCE_ALL && state.source !in enabled) {
                        LxMusicRepository.SOURCE_ALL
                    } else {
                        state.source
                    }
                    state.copy(enabledSources = enabled, source = source)
                }
            }
        }
    }

    fun consumeHint() {
        _state.update { it.copy(hint = null) }
    }

    fun setHint(message: String) {
        _state.update { it.copy(hint = message) }
    }

    fun selectTab(tab: Int) {
        _state.update { it.copy(tab = tab) }
        when (tab) {
            TAB_BOARD -> if (_state.value.boards.isEmpty()) loadBoards()
            TAB_SONGLIST -> if (_state.value.songLists.isEmpty()) loadSongLists()
        }
    }

    fun selectSearchType(type: SearchType) {
        if (_state.value.searchType == type) return
        _state.update {
            it.copy(
                searchType = type,
                groups = emptyList(),
                playlistGroups = emptyList(),
                error = null,
                page = 1,
                hasMore = false,
            )
        }
        if (_state.value.query.isNotBlank()) search(_state.value.query)
    }

    /** 榜单/歌单不支持「全部」，回落到默认源。 */
    private fun effectiveSource(): String {
        val current = _state.value.source
        return if (current == LxMusicRepository.SOURCE_ALL) settings.defaultSource.value else current
    }

    // ───────────────────────────── 搜索 ─────────────────────────────

    /** 输入变化：同步 state.query 并做 300ms 防抖联想。 */
    fun onQueryChanged(text: String) {
        _state.update { it.copy(query = text, tips = emptyList()) }
        tipJob?.cancel()
        val keyword = text.trim()
        if (keyword.isEmpty()) return
        // 已经是上次提交的搜索词：结果就在下面，不要再盖一层联想面板
        if (keyword == _state.value.query && (_state.value.groups.isNotEmpty() || _state.value.playlistGroups.isNotEmpty())) {
            return
        }
        tipJob = viewModelScope.launch {
            delay(TIP_DEBOUNCE_MS)
            runCatching { repository.tipSearch(effectiveSource(), keyword) }
                .onSuccess { tips ->
                    // 防抖期内用户可能已经提交搜索：提交后不再展示联想
                    if (_state.value.query == keyword && _state.value.loading) return@onSuccess
                    _state.update { it.copy(tips = tips.take(8)) }
                }
        }
    }

    fun clearHistory() = historyStore.clear()

    fun removeHistory(keyword: String) = historyStore.remove(keyword)

    fun search(query: String = _state.value.query) {
        val keyword = query.trim()
        if (keyword.isEmpty()) return
        tipJob?.cancel()
        historyStore.add(keyword)
        _state.update {
            it.copy(
                query = keyword,
                tips = emptyList(),
                loading = true,
                error = null,
                page = 1,
                hasMore = false,
                groups = emptyList(),
                playlistGroups = emptyList(),
                loadingMore = false,
            )
        }
        viewModelScope.launch {
            when (_state.value.searchType) {
                SearchType.SONGLIST -> runCatching {
                    repository.searchSongLists(
                        source = _state.value.source,
                        keyword = keyword,
                        page = 1,
                    )
                }.onSuccess { groups ->
                    _state.update {
                        it.copy(
                            loading = false,
                            playlistGroups = groups,
                            hasMore = groups.any { group -> group.page < group.allPage },
                        )
                    }
                    if (groups.isEmpty()) _state.update { it.copy(error = context.getString(R.string.lx_hint_no_playlist)) }
                }.onFailure { t ->
                    _state.update {
                        it.copy(
                            loading = false,
                            playlistGroups = emptyList(),
                            error = t.message ?: context.getString(R.string.lx_hint_search_failed),
                        )
                    }
                }

                SearchType.MUSIC -> runCatching {
                    repository.search(
                        source = _state.value.source,
                        name = keyword,
                        page = 1,
                    )
                }.onSuccess { groups ->
                    _state.update {
                        it.copy(
                            loading = false,
                            groups = groups,
                            hasMore = groups.any { group -> group.page < group.allPage },
                        )
                    }
                    if (groups.isEmpty()) _state.update { it.copy(error = context.getString(R.string.lx_hint_no_result)) }
                }.onFailure { t ->
                    _state.update {
                        it.copy(
                            loading = false,
                            groups = emptyList(),
                            error = t.message ?: context.getString(R.string.lx_hint_search_failed),
                        )
                    }
                }
            }
        }
    }

    fun loadMore() {
        val current = _state.value
        if (!current.hasMore || current.loading || current.loadingMore) return
        val nextPage = current.page + 1
        _state.update { it.copy(loadingMore = true) }
        viewModelScope.launch {
            when (current.searchType) {
                SearchType.SONGLIST -> runCatching {
                    repository.searchSongLists(current.source, current.query, nextPage)
                }.onSuccess { pageGroups ->
                    _state.update { state ->
                        val merged = state.playlistGroups.toMutableList()
                        pageGroups.forEach { incoming ->
                            val index = merged.indexOfFirst { it.source == incoming.source }
                            if (index < 0) merged += incoming
                            else merged[index] = merged[index].copy(
                                items = merged[index].items + incoming.items,
                                page = incoming.page,
                                allPage = incoming.allPage,
                            )
                        }
                        state.copy(
                            loadingMore = false,
                            page = nextPage,
                            playlistGroups = merged,
                            hasMore = pageGroups.any { it.page < it.allPage },
                        )
                    }
                }.onFailure { _state.update { it.copy(loadingMore = false) } }

                SearchType.MUSIC -> runCatching {
                    repository.search(current.source, current.query, page = nextPage)
                }.onSuccess { pageGroups ->
                    _state.update { state ->
                        // 同一源合并，避免出现两个「酷我音乐」分组
                        val merged = state.groups.toMutableList()
                        pageGroups.forEach { incoming ->
                            val index = merged.indexOfFirst { it.source == incoming.source }
                            if (index < 0) {
                                merged += incoming
                            } else {
                                val old = merged[index]
                                merged[index] = old.copy(
                                    songs = old.songs + incoming.songs,
                                    page = incoming.page,
                                    allPage = incoming.allPage,
                                )
                            }
                        }
                        state.copy(
                            loadingMore = false,
                            page = nextPage,
                            groups = merged,
                            hasMore = pageGroups.any { it.page < it.allPage },
                        )
                    }
                }.onFailure { _state.update { it.copy(loadingMore = false) } }
            }
        }
    }

    // ───────────────────────────── 排行榜 ─────────────────────────────

    fun loadBoards() {
        val source = effectiveSource()
        _state.update { it.copy(tabLoading = true, board = null) }
        viewModelScope.launch {
            runCatching { repository.leaderboardList(source) }
                .onSuccess { boards -> _state.update { it.copy(tabLoading = false, boards = boards) } }
                .onFailure { t -> _state.update { it.copy(tabLoading = false, hint = t.message) } }
        }
    }

    fun openBoard(board: LxBoard) {
        _state.update {
            it.copy(board = board, boardSongs = emptyList(), boardPage = 1, boardHasMore = false, tabLoading = true)
        }
        viewModelScope.launch {
            runCatching { repository.leaderboardSongs(effectiveSource(), board.id, page = 1) }
                .onSuccess { result ->
                    _state.update {
                        it.copy(
                            tabLoading = false,
                            boardSongs = result.songs,
                            boardPage = 1,
                            boardHasMore = result.page < result.allPage,
                        )
                    }
                }
                .onFailure { t -> _state.update { it.copy(tabLoading = false, hint = t.message) } }
        }
    }

    fun loadMoreBoardSongs() {
        val current = _state.value
        val board = current.board ?: return
        if (!current.boardHasMore || current.boardLoadingMore || current.tabLoading) return
        val next = current.boardPage + 1
        _state.update { it.copy(boardLoadingMore = true) }
        viewModelScope.launch {
            runCatching { repository.leaderboardSongs(effectiveSource(), board.id, next) }
                .onSuccess { result ->
                    _state.update {
                        it.copy(
                            boardLoadingMore = false,
                            boardPage = next,
                            boardSongs = it.boardSongs + result.songs,
                            boardHasMore = result.page < result.allPage,
                        )
                    }
                }
                .onFailure { _state.update { it.copy(boardLoadingMore = false) } }
        }
    }

    fun closeBoard() = _state.update { it.copy(board = null, boardSongs = emptyList()) }

    // ───────────────────────────── 歌单广场 ─────────────────────────────

    fun loadSongLists(tagId: String = "", sortId: String = _state.value.sortId) {
        val source = effectiveSource()
        _state.update { it.copy(tabLoading = true, songListTagId = tagId, sortId = sortId) }
        viewModelScope.launch {
            val sorts = if (_state.value.songListSorts.isEmpty()) {
                runCatching { repository.songListSorts(source) }.getOrDefault(emptyList())
            } else {
                _state.value.songListSorts
            }
            val effectiveSort = sortId.ifBlank { sorts.firstOrNull()?.id.orEmpty() }
            val tags = runCatching { repository.songListTags(source) }.getOrDefault(emptyList())
            runCatching {
                repository.songLists(source = source, sortId = effectiveSort.ifBlank { "hot" }, tagId = tagId, page = 1)
            }.onSuccess { lists ->
                _state.update {
                    it.copy(
                        tabLoading = false,
                        songListSorts = sorts,
                        sortId = effectiveSort,
                        songListTags = tags,
                        songLists = lists,
                        songListPage = 1,
                        songListHasMore = lists.isNotEmpty() && lists.size >= SONG_LIST_PAGE_SIZE,
                    )
                }
            }.onFailure { t -> _state.update { it.copy(tabLoading = false, hint = t.message) } }
        }
    }

    fun loadMoreSongLists() {
        val current = _state.value
        if (!current.songListHasMore || current.songListLoadingMore || current.tabLoading) return
        val next = current.songListPage + 1
        _state.update { it.copy(songListLoadingMore = true) }
        viewModelScope.launch {
            runCatching {
                repository.songLists(
                    source = effectiveSource(),
                    sortId = current.sortId.ifBlank { "hot" },
                    tagId = current.songListTagId,
                    page = next,
                )
            }.onSuccess { lists ->
                _state.update {
                    it.copy(
                        songListLoadingMore = false,
                        songListPage = next,
                        songLists = it.songLists + lists,
                        songListHasMore = lists.size >= SONG_LIST_PAGE_SIZE,
                    )
                }
            }.onFailure { _state.update { it.copy(songListLoadingMore = false) } }
        }
    }

    fun openPlaylist(item: LxPlaylistItem, source: String = effectiveSource()) {
        val resolvedSource = source.takeIf { it.isNotBlank() } ?: effectiveSource()
        _state.update {
            it.copy(
                tab = TAB_SONGLIST,
                playlist = item,
                playlistSource = resolvedSource,
                playlistSongs = emptyList(),
                playlistPage = 1,
                tabLoading = true,
            )
        }
        viewModelScope.launch {
            runCatching { repository.songListSongs(resolvedSource, item.id, page = 1) }
                .onSuccess { result ->
                    _state.update {
                        it.copy(
                            tabLoading = false,
                            playlistSongs = result.songs,
                            playlistPage = 1,
                            playlistHasMore = result.page < result.allPage,
                        )
                    }
                }
                .onFailure { t -> _state.update { it.copy(tabLoading = false, hint = t.message) } }
        }
    }

    fun loadMorePlaylistSongs() {
        val current = _state.value
        val playlist = current.playlist ?: return
        if (!current.playlistHasMore || current.playlistLoadingMore || current.tabLoading) return
        val source = current.playlistSource.ifBlank { effectiveSource() }
        val next = current.playlistPage + 1
        _state.update { it.copy(playlistLoadingMore = true) }
        viewModelScope.launch {
            runCatching { repository.songListSongs(source, playlist.id, next) }
                .onSuccess { result ->
                    _state.update {
                        it.copy(
                            playlistLoadingMore = false,
                            playlistPage = next,
                            playlistSongs = it.playlistSongs + result.songs,
                            playlistHasMore = result.page < result.allPage,
                        )
                    }
                }
                .onFailure { _state.update { it.copy(playlistLoadingMore = false) } }
        }
    }

    fun closePlaylist() = _state.update { it.copy(playlist = null, playlistSongs = emptyList(), playlistSource = "") }

    /** 把当前打开的歌单/榜单导入到本地歌单页。 */
    fun importCurrent() {
        val current = _state.value
        val item = current.playlist ?: current.board?.let {
            LxPlaylistItem(id = it.id, name = it.name, coverUrl = null)
        } ?: return
        val songs = current.playlistSongs.ifEmpty { current.boardSongs }
        if (songs.isEmpty()) {
            _state.update { it.copy(hint = context.getString(R.string.lx_hint_playlist_empty)) }
            return
        }
        viewModelScope.launch {
            runCatching { importer.import(effectiveSource(), item, songs) }
                .onSuccess { result ->
                    _state.update {
                        it.copy(hint = context.getString(R.string.lx_hint_imported, result.playlistName, result.imported))
                    }
                }
                .onFailure { t ->
                    _state.update {
                        it.copy(hint = context.getString(R.string.lx_hint_import_failed, t.message ?: ""))
                    }
                }
        }
    }

    fun selectSource(source: String) {
        _state.update { it.copy(source = source) }
        if (_state.value.query.isNotBlank()) search(_state.value.query)
    }

    fun refreshHot() {
        if (_state.value.hot.isNotEmpty()) return
        viewModelScope.launch {
            val source = settings.defaultSource.value
            runCatching { repository.hotSearch(source) }
                .onSuccess { hot -> _state.update { it.copy(hot = hot.take(12)) } }
        }
    }

    // ───────────────────────────── 封面/播放/下载 ─────────────────────────────

    /** 列表封面：命中就返回，未命中异步拉一次（失败后不再重试）。 */
    suspend fun coverFor(song: LxSong): String? {
        song.img?.takeIf { it.startsWith("http") }?.let { return it }
        covers[song.remoteId]?.let { return it }
        if (song.remoteId in coverMisses) return null
        val url = runCatching { repository.coverFor(song) }.getOrNull()
        return if (url.isNullOrBlank()) {
            coverMisses.add(song.remoteId)
            null
        } else {
            covers[song.remoteId] = url
            url
        }
    }

    fun play(song: LxSong, group: List<LxSong>) {
        viewModelScope.launch {
            val queue = group.map { it.toQueueSong() }.toMutableList()
            val index = group.indexOfFirst { it.remoteId == song.remoteId }.coerceAtLeast(0)
            val resolved = runCatching { repository.musicUrl(song) }.getOrNull()
            if (resolved == null) {
                _state.update { it.copy(hint = context.getString(R.string.lx_hint_no_script_play)) }
                return@launch
            }
            val cover = runCatching { coverFor(song) }.getOrNull()
            val art = cover ?: song.img
            queue[index] = queue[index].copy(filePath = resolved.url, coverArtPath = art, remoteCoverPath = art)
            // 起播预解析：把后面两首的直链也取好，避免切歌瞬间用 lx:// 占位符起播报
            // 「Malformed URL」再靠 onPlayerError 修复（§6B-13）。失败不影响起播。
            prefetchQueueUrls(queue, index, group)
            playbackSession.ensure()
            controller.playSongs(queue, startIndex = index)
        }
    }

    /** 预取 [index]+1..[index]+PREFETCH_AHEAD 的直链，总等待有上限，脚本慢时不拖住起播。 */
    private suspend fun prefetchQueueUrls(queue: MutableList<com.catclaw.music.kt.core.model.Song>, index: Int, group: List<LxSong>) {
        val targets = (1..PREFETCH_AHEAD).mapNotNull { offset ->
            val i = index + offset
            if (i in queue.indices && i in group.indices) i to group[i] else null
        }
        if (targets.isEmpty()) return
        withTimeoutOrNull(PREFETCH_TIMEOUT_MS) {
            targets.map { (i, lxSong) ->
                async {
                    val r = runCatching { repository.musicUrl(lxSong) }.getOrNull()
                    if (r != null) {
                        val art = runCatching { coverFor(lxSong) }.getOrNull() ?: lxSong.img
                        queue[i] = queue[i].copy(filePath = r.url, coverArtPath = art, remoteCoverPath = art)
                    }
                }
            }.awaitAll()
        }
    }

    fun playAll(songs: List<LxSong>) {
        if (songs.isEmpty()) return
        play(songs.first(), songs)
    }

    /** 下一首播放：取链成功后插到当前曲后面。 */
    fun playNext(song: LxSong) {
        viewModelScope.launch {
            val resolved = runCatching { repository.musicUrl(song) }.getOrNull()
            if (resolved == null) {
                _state.update { it.copy(hint = context.getString(R.string.lx_hint_no_script_play)) }
                return@launch
            }
            val cover = runCatching { coverFor(song) }.getOrNull()
            val art = cover ?: song.img
            playbackSession.ensure()
            controller.addToQueue(
                song.toQueueSong().copy(filePath = resolved.url, coverArtPath = art, remoteCoverPath = art),
                nextUp = true,
            )
            _state.update { it.copy(hint = context.getString(R.string.lx_hint_play_next, song.name)) }
        }
    }

    /**
     * 下载走现成的下载中心：取链与入队的细节在 [LxDownloadEnqueuer]，
     * 落盘/进度/暂停/重试仍由下载中心统一处理。
     */
    fun download(song: LxSong) {
        viewModelScope.launch {
            if (!downloadEnqueuer.enqueue(song, settings.quality.value)) {
                _state.update { it.copy(hint = context.getString(R.string.lx_hint_no_script_download)) }
                return@launch
            }
            _state.update { it.copy(hint = context.getString(R.string.lx_hint_enqueued_download, song.name)) }
        }
    }

    /** 复制/分享链接用的源站详情页。 */
    suspend fun detailUrl(song: LxSong): String? = runCatching { repository.musicDetailUrl(song) }.getOrNull()

    // ───────────────────────────── 行菜单 / 加入歌单 ─────────────────────────────

    fun openMenu(song: LxSong, queue: List<LxSong>) =
        _state.update { it.copy(menu = MenuTarget(song, queue)) }

    fun closeMenu() = _state.update { it.copy(menu = null) }

    fun beginAddToPlaylist(song: LxSong) {
        viewModelScope.launch {
            val options = runCatching { importer.playlistsForPicker() }.getOrDefault(emptyList())
            _state.update { it.copy(menu = null, addSongs = listOf(song), playlistOptions = options) }
        }
    }

    fun cancelAddToPlaylist() = _state.update { it.copy(addSongs = null) }

    fun confirmAddToPlaylist(playlistId: Int) {
        val songs = _state.value.addSongs ?: return
        _state.update { it.copy(addSongs = null) }
        viewModelScope.launch {
            runCatching { importer.addToPlaylist(playlistId, songs) }
                .onSuccess { count ->
                    _state.update { it.copy(hint = context.getString(R.string.lx_hint_added_playlist, count)) }
                }
                .onFailure { t ->
                    _state.update {
                        it.copy(hint = context.getString(R.string.lx_hint_add_playlist_failed, t.message ?: ""))
                    }
                }
        }
    }

    companion object {
        const val TAB_SEARCH = 0
        const val TAB_BOARD = 1
        const val TAB_SONGLIST = 2

        private const val TIP_DEBOUNCE_MS = 300L
        private const val SONG_LIST_PAGE_SIZE = 36

        /** 起播时预解析后面几首的直链（§6B-13）；超时就不等了，播放优先。 */
        private const val PREFETCH_AHEAD = 2
        private const val PREFETCH_TIMEOUT_MS = 2_500L
    }
}
