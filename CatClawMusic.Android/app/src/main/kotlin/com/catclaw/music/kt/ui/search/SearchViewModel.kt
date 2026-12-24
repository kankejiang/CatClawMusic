package com.catclaw.music.kt.ui.search

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.db.AlbumListItem
import com.catclaw.music.kt.data.db.ArtistListItem
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.PlayStats
import com.catclaw.music.kt.data.db.SongListItem
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.FlowPreview
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.debounce
import kotlin.random.Random
import kotlinx.coroutines.launch

/** 发现 tab（MAUI 的 SearchPage）：搜索框 + 每日推荐 / 新曲 / 常听三段 */
@OptIn(FlowPreview::class)
@HiltViewModel
class SearchViewModel @Inject constructor(
    @dagger.hilt.android.qualifiers.ApplicationContext private val context: android.content.Context,
    private val dao: LibraryDao,
    private val controller: PlayerController,
    private val session: PlaybackSessionStarter,
    private val radio: com.catclaw.music.kt.data.repository.netease.NeteaseRadioRepository,
    private val catalog: com.catclaw.music.kt.data.repository.netease.NeteaseCatalogRepository,
    private val resolver: com.catclaw.music.kt.data.netease.NeteasePlayUrlResolver,
    private val lx: com.catclaw.music.kt.lxmusic.LxMusicRepository,
    private val lxDownloader: com.catclaw.music.kt.online.LxDownloadEnqueuer,
) : ViewModel() {

    /** 网易云账号登录态：决定发现页是否出现「私人 FM」按钮 */
    val neteaseLoggedIn: kotlinx.coroutines.flow.StateFlow<Boolean> = radio.loggedIn

    fun refreshNeteaseLogin() = Unit

    /** 私人 FM 是电台按钮：点一下直接开播（插件 LoadPrivateFmAsync 同行为） */
    fun startNeteaseFm() = radio.start()

    data class Sections(
        val daily: List<SongListItem> = emptyList(),
        val fresh: List<SongListItem> = emptyList(),
        val frequent: List<SongListItem> = emptyList(),
    )

    private val _query = MutableStateFlow("")
    val query: StateFlow<String> = _query.asStateFlow()

    private val _results = MutableStateFlow<List<SongListItem>>(emptyList())
    val results: StateFlow<List<SongListItem>> = _results.asStateFlow()

    /** 在线音乐结果（与本地结果并列展示；未登录/无网络时为空） */
    private val _onlineResults = MutableStateFlow<List<com.catclaw.music.kt.data.netease.OnlineSong>>(emptyList())
    val onlineResults: StateFlow<List<com.catclaw.music.kt.data.netease.OnlineSong>> = _onlineResults.asStateFlow()

    private val _onlineLoading = MutableStateFlow(false)
    val onlineLoading: StateFlow<Boolean> = _onlineLoading.asStateFlow()

    /** 统一搜索：LX 音源结果（与本地 / 网易云结果并排展示） */
    /** LX 聚合结果的原始分组：UI 按来源过滤用（flat 列表的 index 与分组展开顺序一致） */
    private val _lxGroups = MutableStateFlow<List<com.catclaw.music.kt.lxmusic.LxSongGroupResult>>(emptyList())
    val lxGroups: StateFlow<List<com.catclaw.music.kt.lxmusic.LxSongGroupResult>> = _lxGroups.asStateFlow()

    private val _lxResults = MutableStateFlow<List<com.catclaw.music.kt.lxmusic.LxSong>>(emptyList())
    val lxResults: StateFlow<List<com.catclaw.music.kt.lxmusic.LxSong>> = _lxResults.asStateFlow()

    private val _lxLoading = MutableStateFlow(false)
    val lxLoading: StateFlow<Boolean> = _lxLoading.asStateFlow()

    /** 统一搜索历史（SharedPreferences 持久化，与热词并排展示） */
    private val historyPrefs = context.getSharedPreferences("unified_search", android.content.Context.MODE_PRIVATE)
    private val _history = MutableStateFlow(
        historyPrefs.getString("history", null)?.split('\u0001')?.filter { it.isNotBlank() } ?: emptyList(),
    )
    val history: StateFlow<List<String>> = _history.asStateFlow()
    fun clearHistory() {
        _history.value = emptyList()
        historyPrefs.edit().remove("history").apply()
    }

    private fun rememberQuery(word: String) {
        val trimmed = word.trim()
        if (trimmed.length < 2) return
        val next = (listOf(trimmed) + _history.value.filter { it != trimmed }).take(10)
        _history.value = next
        historyPrefs.edit().putString("history", next.joinToString("\u0001")).apply()
    }

    /** 统一搜索空态热词：网易云 + LX 合并去重 */
    private val _hotWords = MutableStateFlow<List<String>>(emptyList())
    val hotWords: StateFlow<List<String>> = _hotWords.asStateFlow()

    /** 统一搜索来源筛选：0 综合 / 1 本地 / 2 网易云 / 3 LX */
    private val _sourceFilter = MutableStateFlow(0)
    val sourceFilter: StateFlow<Int> = _sourceFilter.asStateFlow()
    fun setSourceFilter(value: Int) { _sourceFilter.value = value.coerceIn(0, 3) }

    private val _lxNotice = MutableStateFlow<String?>(null)
    val lxNotice: StateFlow<String?> = _lxNotice.asStateFlow()
    fun consumeLxNotice() { _lxNotice.value = null }

    private val _sections = MutableStateFlow(Sections())
    val sections: StateFlow<Sections> = _sections.asStateFlow()

    // 「歌手」「专辑」两个分类面板要用的数据（MAUI 的 PanelArtist / PanelAlbum）
    private val _artists = MutableStateFlow<List<ArtistListItem>>(emptyList())
    val artists: StateFlow<List<ArtistListItem>> = _artists.asStateFlow()

    private val _albums = MutableStateFlow<List<AlbumListItem>>(emptyList())
    val albums: StateFlow<List<AlbumListItem>> = _albums.asStateFlow()

    /** 「我的最爱」入口：与播放页那颗心同一个数据源（收藏表） */
    private val _favorites = MutableStateFlow<List<SongListItem>>(emptyList())
    val favorites: StateFlow<List<SongListItem>> = _favorites.asStateFlow()

    /** 「随机播放」要全库随机，不是「今日推荐里抽一首」（C# 侧同样是全库随机） */
    private val _allSongs = MutableStateFlow<List<SongListItem>>(emptyList())
    val allSongs: StateFlow<List<SongListItem>> = _allSongs.asStateFlow()

    /** 统计格要的是真实聚合，不是某个货架的长度 */
    private val _stats = MutableStateFlow(PlayStats(0, 0))
    val stats: StateFlow<PlayStats> = _stats.asStateFlow()

    private var activated = false

    init {
        viewModelScope.launch { dao.observeArtists().collect { _artists.value = it } }
        viewModelScope.launch { dao.observeFavorites().collect { _favorites.value = it } }
        viewModelScope.launch {
            dao.observeAllSongs().collect {
                _allSongs.value = it
                // 曲库变动（扫描本地、导入网络源、删除歌曲）后重新抽推荐：
                // 页面常驻 Pager，不会重建；不跟着刷新的话会一直停在首次 activate 的旧快照，
                // 新导入的网络音乐在发现页的「每日推荐」里永远不出现。
                if (activated) reload()
            }
        }
        viewModelScope.launch { dao.observeAlbums().collect { _albums.value = it } }
        // LX 引擎冷启动要加载脚本（首次 10-20s）：提前在后台预热，避免统一搜索第一次等太久
        viewModelScope.launch {
            val neteaseHot = runCatching { catalog.hotWords(10) }.getOrDefault(emptyList())
            val lxHot = runCatching { lx.hotSearch("kw") }.getOrDefault(emptyList())
            _hotWords.value = (neteaseHot + lxHot).distinct().take(12)
        }
        viewModelScope.launch {
            runCatching {
                lx.search(
                    source = com.catclaw.music.kt.lxmusic.LxMusicRepository.SOURCE_ALL,
                    name = "测试",
                    page = 1,
                )
            }
        }
        viewModelScope.launch {
            _query.debounce(350L).collect { text ->
                val trimmed = text.trim()
                _results.value = if (trimmed.isEmpty()) emptyList() else dao.searchSongs(trimmed)
                if (trimmed.isEmpty()) {
                    _onlineResults.value = emptyList()
                    _onlineLoading.value = false
                    _lxResults.value = emptyList()
                    _lxLoading.value = false
                } else {
                    // 不依赖登录态：网易云 web 搜索允许匿名（登录后音质更好）
                    com.catclaw.music.kt.core.diagnostic.AppLog.d(
                        "NeteaseSearch", "start q=$trimmed loggedIn=${radio.loggedIn.value}",
                    )
                    _onlineLoading.value = true
                    rememberQuery(trimmed)
                    _onlineResults.value = catalog.searchSongs(trimmed)
                    _onlineLoading.value = false
                    // LX：脚本未导入时只返回内置源搜索结果，播放时才提示取链失败
                    _lxLoading.value = true
                    val lxGroups = runCatching {
                        // 与 LX 页默认一致：按「全部」聚合启用中的音源（显式传 kw 时内置源可能未注册）
                        lx.search(
                            source = com.catclaw.music.kt.lxmusic.LxMusicRepository.SOURCE_ALL,
                            name = trimmed,
                            page = 1,
                        )
                    }.onFailure {
                        com.catclaw.music.kt.core.diagnostic.AppLog.d("SearchLx", "search failed q=$trimmed err=${it.message}")
                    }.getOrDefault(emptyList())
                    _lxGroups.value = lxGroups
                    _lxResults.value = lxGroups.flatMap { it.songs }
                    com.catclaw.music.kt.core.diagnostic.AppLog.d(
                        "SearchLx", "q=$trimmed results=${_lxResults.value.size}",
                    )
                    _lxLoading.value = false
                }
            }
        }
    }

    /** Pager 会预组合相邻页，三段首屏查询要等这一页真被看到再发 */
    fun activate() {
        if (activated) return
        activated = true
        reload()
    }

    fun setQuery(value: String) {
        _query.value = value
    }

    fun reload() {
        viewModelScope.launch {
            _sections.value = loadSections()
            _stats.value = dao.playStats()
        }
    }

    /** 播放在线搜索结果：当前曲先取直链，其余用 outer URL 兜底（与网易云页同规则） */
    fun playOnline(list: List<com.catclaw.music.kt.data.netease.OnlineSong>, index: Int) {
        if (index !in list.indices) return
        viewModelScope.launch {
            session.ensure()
            val songs = list.map { com.catclaw.music.kt.data.netease.NeteaseSongMapper.toSong(it) }.toMutableList()
            val picked = list[index]
            val url = picked.id.toLongOrNull()?.let { runCatching { resolver.resolve(it).url }.getOrNull() }
            if (!url.isNullOrBlank()) {
                songs[index] = com.catclaw.music.kt.data.netease.NeteaseSongMapper.toQueueSong(picked, index, url)
            }
            controller.playSongs(songs, startIndex = index)
        }
    }

    /** 统一搜索里点 LX 歌曲：走脚本取链，失败时给出提示（不崩） */
    fun playLx(list: List<com.catclaw.music.kt.lxmusic.LxSong>, index: Int) {
        if (index !in list.indices) return
        viewModelScope.launch {
            session.ensure()
            val picked = list[index]
            val resolved = runCatching { lx.musicUrl(picked) }.getOrNull()
            if (resolved?.url.isNullOrBlank()) {
                _lxNotice.value = "需要先导入 LX 音源脚本才能播放"
                return@launch
            }
            val cover = runCatching { lx.coverFor(picked) }.getOrNull()
            val queue = list.map { it.toQueueSong() }.toMutableList()
            val art = cover ?: picked.img
            queue[index] = queue[index].copy(
                filePath = resolved!!.url,
                coverArtPath = art,
                remoteCoverPath = art,
            )
            controller.playSongs(queue, startIndex = index)
        }
    }

    /** 统一搜索里 LX 歌曲「下一首播放」 */
    fun playLxNext(song: com.catclaw.music.kt.lxmusic.LxSong) {
        viewModelScope.launch {
            val resolved = runCatching { lx.musicUrl(song) }.getOrNull()
            if (resolved?.url.isNullOrBlank()) {
                _lxNotice.value = "需要先导入 LX 音源脚本才能播放"
                return@launch
            }
            val cover = runCatching { lx.coverFor(song) }.getOrNull()
            val art = cover ?: song.img
            session.ensure()
            controller.addToQueue(
                song.toQueueSong().copy(filePath = resolved!!.url, coverArtPath = art, remoteCoverPath = art),
                nextUp = true,
            )
            _lxNotice.value = "已把「${song.name}」设为下一首"
        }
    }

    /** 统一搜索里 LX 歌曲下载（quality 为空则用默认音质） */
    fun downloadLx(song: com.catclaw.music.kt.lxmusic.LxSong, quality: String?) {
        viewModelScope.launch {
            val ok = runCatching { lxDownloader.enqueue(song, quality) }.getOrDefault(false)
            _lxNotice.value = if (ok) "已加入下载：${song.name}" else "下载失败：需要先导入音源脚本"
        }
    }

    /** 复制 LX 歌曲链接（优先详情页链接，失败用播放直链） */
    fun copyLxLink(song: com.catclaw.music.kt.lxmusic.LxSong) {
        viewModelScope.launch {
            val link = runCatching { lx.musicDetailUrl(song) }.getOrNull()
                ?: runCatching { lx.musicUrl(song).url }.getOrNull()
            if (link.isNullOrBlank()) {
                _lxNotice.value = "没有取到可复制的链接"
                return@launch
            }
            val cm = context.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as? android.content.ClipboardManager
            cm?.setPrimaryClip(android.content.ClipData.newPlainText("lx-song", link))
            _lxNotice.value = "链接已复制"
        }
    }

    fun play(list: List<SongListItem>, index: Int) {
        val songs = list.map { it.toSong() }
        if (songs.isEmpty()) return
        session.ensure()
        controller.playSongs(songs, startIndex = index)
    }

    /**
     * 搜索页单击：只把选中这首加入队列并播它。
     * 不替换、不清空已有播放列表，也不把一屏搜索结果整批灌进去。
     */
    fun playOne(list: List<SongListItem>, index: Int) {
        val item = list.getOrNull(index) ?: return
        session.ensure()
        controller.playSingle(item.toSong())
    }

    /** 在线结果同理：取到直链后只把这一首插进队列 */
    fun playOnlineOne(list: List<com.catclaw.music.kt.data.netease.OnlineSong>, index: Int) {
        val picked = list.getOrNull(index) ?: return
        viewModelScope.launch {
            session.ensure()
            val song = com.catclaw.music.kt.data.netease.NeteaseSongMapper.toSong(picked)
            val url = picked.id.toLongOrNull()?.let { runCatching { resolver.resolve(it).url }.getOrNull() }
            controller.playSingle(if (url.isNullOrBlank()) song else song.copy(filePath = url))
        }
    }

    /** 长按菜单要标「正在播放」：队列当前曲的 id */
    fun currentSongId(): Int? = controller.state.value.currentSong?.id

    /** 随机播放：全库随机起播 */
    fun shuffleAll() {
        val songs = _allSongs.value
        if (songs.isEmpty()) return
        play(songs, Random.nextInt(songs.size))
    }

    /** 我的最爱：从收藏里随机起播（没有收藏时不动作） */
    fun playFavorites() {
        val songs = _favorites.value
        if (songs.isEmpty()) return
        play(songs, Random.nextInt(songs.size))
    }

    private suspend fun loadSections(): Sections = Sections(
        daily = dao.dailyRecommendation(20),
        fresh = dao.newArrivals(20),
        frequent = dao.frequentSongs(20),
    )
}
