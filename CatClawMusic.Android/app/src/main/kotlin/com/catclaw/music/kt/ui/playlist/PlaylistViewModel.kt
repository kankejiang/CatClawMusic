package com.catclaw.music.kt.ui.playlist

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.data.db.PlaylistCover
import com.catclaw.music.kt.data.netease.NeteaseApiClient
import com.catclaw.music.kt.data.netease.OnlinePlaylist
import com.catclaw.music.kt.data.repository.netease.NeteaseAccountRepository
import com.catclaw.music.kt.data.repository.playlist.PlaylistRepository
import com.catclaw.music.kt.lxmusic.LxMusicRepository
import com.catclaw.music.kt.lxmusic.LxPlaylistItem
import com.catclaw.music.kt.lxmusic.LxSettingsStore
import com.catclaw.music.kt.lxmusic.LxSourceRegistry
import com.catclaw.music.kt.lxmusic.store.LxPlaylistLinkStore
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** 歌单首页「推荐歌单」里的一条 LX 歌单：列表条目 + 来源，来源要显示在角标上 */
data class LxRecommendation(
    val sourceId: String,
    val sourceName: String,
    val playlist: LxPlaylistItem,
)

/**
 * 「我的歌单」列表页 ViewModel：负责歌单集合的增删改/排序、网易云货架，
 * 以及首页推荐区需要的 LX 歌单广场数据。
 *
 * 详情页（打开某个歌单后的状态）已拆到 [PlaylistDetailViewModel]，
 * 数据统一来自 [PlaylistRepository]。
 */
@HiltViewModel
class PlaylistViewModel @Inject constructor(
    private val repo: PlaylistRepository,
    private val accountRepo: NeteaseAccountRepository,
    private val lxLinks: LxPlaylistLinkStore,
    private val lxRepository: LxMusicRepository,
    private val lxSettings: LxSettingsStore,
    private val neteaseApi: NeteaseApiClient,
) : ViewModel() {

    /**
     * LX 导入过的本地歌单 id。歌单表本身不能加列（要与 MAUI 线上库逐列一致），
     * 来源标记存在 lx.db 的 `lx_playlist_link` 里，这里只把它翻成一份 id 集合给列表打角标。
     */
    private val _lxPlaylistIds = MutableStateFlow<Set<Int>>(emptySet())
    val lxPlaylistIds: StateFlow<Set<Int>> = _lxPlaylistIds.asStateFlow()

    /** 导入发生在 LX 页，回到歌单页（ON_START）时再拉一次，新导入的歌单立即带角标 */
    fun refreshLxLinks() {
        viewModelScope.launch {
            _lxPlaylistIds.value = lxLinks.all().map { it.localPlaylistId }.toSet()
        }
    }

    /**
     * 网易云账号里的歌单（含「我喜欢的音乐」）：唯一源在 NeteaseAccountRepository，
     * 登录动作发生在网易云页，回到歌单页时调 [refreshNetease] 触发一次共享刷新。
     */
    val neteaseAccount: StateFlow<NeteaseApiClient.Account?> = accountRepo.account
    val neteasePlaylists: StateFlow<List<OnlinePlaylist>> = accountRepo.myPlaylists

    /**
     * 歌单首页「推荐」区用的**系统推荐歌单**（/personalized），不是账号里的我的歌单。
     * 我的歌单只用于下面「全部歌单」列表和源卡计数。
     */
    private val _neteaseRecommendations = MutableStateFlow<List<OnlinePlaylist>>(emptyList())
    val neteaseRecommendations: StateFlow<List<OnlinePlaylist>> = _neteaseRecommendations.asStateFlow()
    private var neteaseRecommendationsLoadedAt = 0L

    val playlists = repo.playlists.stateIn(
        scope = viewModelScope,
        started = SharingStarted.WhileSubscribed(5_000),
        initialValue = emptyList(),
    )

    /**
     * 歌单封面来源表（SQL 见 `PlaylistDao.SQL_PLAYLIST_COVERS`）。
     * 没曲的歌单不在表里，卡片自然退回首字 / 系统图标。
     */
    val covers: StateFlow<Map<Int, PlaylistCover>> = repo.covers
        .map { rows -> rows.associateBy { it.playlistId } }
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyMap())

    /** LX 启用的音源数：源卡上显示「N 源」，和 LX 页设置同源 */
    val lxSourceCount: StateFlow<Int> = lxSettings.enabledSources
        .map { it.size }
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), LxSourceRegistry.ALL.size)

    private val _lxRecommendations = MutableStateFlow<List<LxRecommendation>>(emptyList())
    val lxRecommendations: StateFlow<List<LxRecommendation>> = _lxRecommendations.asStateFlow()

    private val _lxRecommendationsLoading = MutableStateFlow(false)
    val lxRecommendationsLoading: StateFlow<Boolean> = _lxRecommendationsLoading.asStateFlow()

    private var lxRecommendationsLoadedAt = 0L

    init {
        refreshLxLinks()
        refreshLxRecommendations()
        refreshNeteaseRecommendations()
    }

    /** 系统推荐歌单：匿名接口也能用；失败只让推荐区空着，不拿“我的歌单”顶替。 */
    fun refreshNeteaseRecommendations(force: Boolean = false) {
        val now = System.currentTimeMillis()
        if (!force && now - neteaseRecommendationsLoadedAt < 10 * 60_000L) return
        viewModelScope.launch {
            val items = runCatching {
                withTimeoutOrNull(10_000L) { neteaseApi.recommendPlaylists() }
            }.getOrNull().orEmpty()
            if (items.isNotEmpty()) {
                _neteaseRecommendations.value = items
                neteaseRecommendationsLoadedAt = System.currentTimeMillis()
            }
        }
    }

    /**
     * 首页「推荐歌单」的 LX 部分：从默认音源拉歌单广场的推荐排序，取前 3 个。
     *
     * LX 的内置源只负责歌单数据，播放仍要用户音源脚本；所以这里失败只让推荐区空着，
     * 不影响本地歌单页。缓存 10 分钟，避免每次回到歌单 tab 都打一遍 LX 引擎。
     */
    fun refreshLxRecommendations(force: Boolean = false) {
        val now = System.currentTimeMillis()
        if (!force && (now - lxRecommendationsLoadedAt < 10 * 60_000L || _lxRecommendationsLoading.value)) return
        _lxRecommendationsLoading.value = true
        viewModelScope.launch {
            val enabled = lxSettings.enabledSources.value
            val source = lxSettings.defaultSource.value
                .takeIf { it in enabled }
                ?: enabled.firstOrNull()
                ?: LxSourceRegistry.ids().first()
            val sourceName = LxSourceRegistry.byId(source)?.name?.removeSuffix("音乐") ?: source
            // LX 引擎是单线程串行调用，给首屏推荐一个上限，失败就安静地留空
            val items = withTimeoutOrNull(8_000L) {
                runCatching {
                    val sorts = lxRepository.songListSorts(source)
                    val sortId = sorts.firstOrNull { it.name.contains("推荐") }?.id
                        ?: sorts.firstOrNull()?.id
                        ?: "hot"
                    lxRepository.songLists(source = source, sortId = sortId, tagId = "", page = 1).take(10)
                }.getOrDefault(emptyList())
            }.orEmpty()
            _lxRecommendations.value = items.map { LxRecommendation(source, sourceName, it) }
            _lxRecommendationsLoading.value = false
            if (items.isNotEmpty()) lxRecommendationsLoadedAt = now
        }
    }

    fun refreshNetease() {
        accountRepo.refresh(force = true)
    }

    fun create(name: String) {
        val trimmed = name.trim()
        if (trimmed.isEmpty()) return
        viewModelScope.launch {
            if (repo.byName(trimmed) == null) repo.create(trimmed)
        }
    }

    /**
     * 重命名。空名与「别的歌单已占用这个名字」直接拒，不发 SQL。
     * @return false 表示没改，UI 应当保留编辑框并说明原因
     */
    fun rename(id: Int, name: String): Boolean {
        val trimmed = name.trim()
        if (trimmed.isEmpty()) return false
        if (playlists.value.any { it.id != id && it.name == trimmed }) return false
        viewModelScope.launch { repo.rename(id, trimmed) }
        return true
    }

    /** 内置歌单（收藏 / 最近播放）删不掉：DAO 的 DELETE 带 IsSystem = 0 */
    fun delete(id: Int) {
        viewModelScope.launch {
            repo.delete(id)
            // 歌单没了，来源标记也一起清掉，免得留下悬空的 lx_playlist_link 行
            lxLinks.delete(id)
            refreshLxLinks()
        }
    }

    /**
     * 提交拖拽后的歌单顺序：只提交自建歌单（系统歌单恒在最前）。
     * 落库失败只影响下次进页的顺序，不影响本次会话显示。
     */
    fun commitPlaylistOrder(orderedIds: List<Int>) {
        val ids = orderedIds.filter { id -> playlists.value.any { it.id == id && !it.isSystem } }
        if (ids.isEmpty()) return
        viewModelScope.launch { repo.reorder(ids) }
    }
}
