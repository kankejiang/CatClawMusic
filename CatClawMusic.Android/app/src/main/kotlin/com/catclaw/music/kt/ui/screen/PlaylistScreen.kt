package com.catclaw.music.kt.ui.screen

import android.content.res.Configuration
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectDragGesturesAfterLongPress
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.runtime.LaunchedEffect
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.catclaw.music.kt.data.netease.OnlinePlaylist
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.ui.components.LocalTabActive
import com.catclaw.music.kt.ui.components.DockVisibilityScope
import com.catclaw.music.kt.ui.components.DockVisibility
import com.catclaw.music.kt.ui.components.SecondaryLayer
import com.catclaw.music.kt.ui.components.SecondaryPageStack
import com.catclaw.music.kt.ui.components.rememberLastNonNull
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.ui.library.LibraryViewModel
import com.catclaw.music.kt.ui.song.SongBelongs
import com.catclaw.music.kt.ui.song.SongDetailScreen
import com.catclaw.music.kt.data.db.SongListItem
import com.catclaw.music.kt.ui.song.CollectionAction
import com.catclaw.music.kt.ui.song.CollectionChip
import com.catclaw.music.kt.ui.song.CollectionCover
import com.catclaw.music.kt.ui.song.CollectionSearch
import com.catclaw.music.kt.ui.song.SongCollectionScreen
import com.catclaw.music.kt.ui.song.SongList
import com.catclaw.music.kt.ui.song.SongMenuFor
import com.catclaw.music.kt.ui.song.SongMenuTarget
import com.catclaw.music.kt.ui.song.rememberSongMenu
import com.catclaw.music.kt.ui.song.songMenuSubtitle
import com.catclaw.music.kt.data.db.PlaylistCover
import com.catclaw.music.kt.data.db.entity.PlaylistEntity
import com.catclaw.music.kt.ui.playlist.PlaylistViewModel
import com.catclaw.music.kt.ui.playlist.PlaylistDetailContent
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.inkOn
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSearchField
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.core.library.SongSortKey
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 歌单 tab —— 照 MAUI `PlaylistPage.xaml`：Hero 卡（标题/副标题 + 右上 44dp 玻璃加号）、
 * 系统歌单与自建歌单各是一张带 46dp 图标块的玻璃卡、详情层是返回块 + 两个胶囊按钮 + 歌曲行。
 */
@Composable
fun PlaylistScreen(
    /** 点开网易云账号里的歌单：整页在线音乐由壳层导航，这里只把歌单对象交出去 */
    onOpenNeteasePlaylist: (OnlinePlaylist) -> Unit = {},
    /** 网易云源卡/每日推荐/私人漫游：整页在线音乐 */
    onOpenNeteaseMusic: () -> Unit = {},
    /** LX 源卡/排行榜/歌单广场：整页 LX 音乐 */
    onOpenLxMusic: () -> Unit = {},
    /** LX 推荐卡：直接打开对应歌单（需要壳层把 item 带进 LX 路由） */
    onOpenLxPlaylist: (com.catclaw.music.kt.lxmusic.LxPlaylistItem, String) -> Unit = { _, _ -> },
    entranceDir: Int = 1,
    entranceSession: Int = 0,
    entranceStartedAt: Long = 0L,
    viewModel: PlaylistViewModel = hiltViewModel(),
    detailViewModel: com.catclaw.music.kt.ui.playlist.PlaylistDetailViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val playlists by viewModel.playlists.collectAsStateWithLifecycle()
    val neteaseAccount by viewModel.neteaseAccount.collectAsStateWithLifecycle()
    val neteasePlaylists by viewModel.neteasePlaylists.collectAsStateWithLifecycle()
    val neteaseRecommendations by viewModel.neteaseRecommendations.collectAsStateWithLifecycle()
    // 登录发生在网易云页；从那里返回时本页会重新 START，借这个时机刷新歌单列表
    LaunchedEffect(Unit) {
        viewModel.refreshNetease()
        viewModel.refreshLxLinks()
        viewModel.refreshLxRecommendations()
        viewModel.refreshNeteaseRecommendations()
    }
    LifecycleEventEffect(Lifecycle.Event.ON_START) {
        viewModel.refreshNetease()
        viewModel.refreshLxLinks()
        viewModel.refreshLxRecommendations()
        viewModel.refreshNeteaseRecommendations()
    }
    val shown by detailViewModel.displayItems.collectAsStateWithLifecycle()
    val itemSort by detailViewModel.itemSort.collectAsStateWithLifecycle()
    val itemSortDescending by detailViewModel.itemSortDescending.collectAsStateWithLifecycle()
    val itemQuery by detailViewModel.itemQuery.collectAsStateWithLifecycle()
    val openId by detailViewModel.openId.collectAsStateWithLifecycle()
    val covers by viewModel.covers.collectAsStateWithLifecycle()
    val lxPlaylistIds by viewModel.lxPlaylistIds.collectAsStateWithLifecycle()
    val lxRecommendations by viewModel.lxRecommendations.collectAsStateWithLifecycle()
    val lxRecommendationsLoading by viewModel.lxRecommendationsLoading.collectAsStateWithLifecycle()
    val lxSourceCount by viewModel.lxSourceCount.collectAsStateWithLifecycle()
    var draft by rememberSaveable { mutableStateOf("") }
    var creating by rememberSaveable { mutableStateOf(false) }
    /** 正在改名的歌单 id；同一时刻只有一行在编辑 */
    var editing by rememberSaveable { mutableStateOf<Int?>(null) }
    var draftName by rememberSaveable { mutableStateOf("") }
    var renameTaken by rememberSaveable { mutableStateOf(false) }
    // 收藏 / 最近播放这两个入口的数据与播放动作都在 LibraryViewModel 里，
    // 两个 VM 读的是同一批 Room 单例流，不会因为多拿一个 VM 而出现两份状态
    val libraryViewModel: LibraryViewModel = hiltViewModel()
    var entry by remember { mutableStateOf<PlaylistEntry?>(null) }
    var songDetailId by remember { mutableStateOf<Int?>(null) }
    // 收藏/最近列表里的歌也能跳到它的歌手页或专辑页——那两页是 LibraryScreen 的下钻页，
    // 在这里用同一份组件托管一份，省掉跨页导航（返回键行为与从音乐库进去时一致）
    var belongsDetail by remember { mutableStateOf<LibraryDetail?>(null) }
    // 歌单详情的行此前只有"点=播放"一个动作，能加进来却移不掉。长按补上菜单，
    // 能力与音乐库/播放页同一份（收藏/下一首/详情/分享/下钻），多出来的是「从歌单移除」
    var rowMenu by remember { mutableStateOf<SongMenuTarget?>(null) }
    val detailMenu = rememberSongMenu(
        viewModel = libraryViewModel,
        onOpenBelongs = { belongsDetail = it.toLibraryDetail() },
        onRemoveFromPlaylist = { detailViewModel.removeItem(it) },
        onOpenDetail = { songDetailId = it },
    )
    // 这四层整屏覆盖层各自画了返回方块，系统返回键必须逐层退掉而不是直接退出应用
    // （真机验过：在歌单详情按返回是掉回桌面）。组合在后的优先，所以按「下层 → 上层」排。
    // 歌单详情这一层别漏：它是 VM 的 openId，不像另外三层是页面里的 var
    BackHandler(enabled = openId != null) { detailViewModel.close() }
    BackHandler(enabled = entry != null) { entry = null }
    BackHandler(enabled = belongsDetail != null) { belongsDetail = null }
    BackHandler(enabled = songDetailId != null) { songDetailId = null }

    // dock 策略（用户规则）：
    // - 歌单二级页（歌单详情）→ 只保留迷你播放器，隐藏底部导航栏
    // - 更深一层（歌手/专辑详情、歌曲详情）→ 两条都隐藏
    val tabActive = LocalTabActive.current
    // 与发现页同一套入场：未显示时先摆到起点；切到歌单页后 560ms 横向滑入。
    var entranceDone by remember { mutableStateOf(false) }
    LaunchedEffect(tabActive) {
        if (!tabActive) {
            kotlinx.coroutines.delay(450)
            entranceDone = false
        } else {
            kotlinx.coroutines.delay(2_000)
            entranceDone = true
        }
    }
    val playlistEntrance = DiscoverEntrance(
        dir = if (entranceDir < 0) -1 else 1,
        animate = tabActive && !entranceDone,
        hidden = !tabActive && !entranceDone,
        session = entranceSession,
        startedAt = entranceStartedAt,
    )
    DockVisibilityScope(
        visibility = DockVisibility.MiniOnly,
        active = tabActive && openId != null,
    )
    DockVisibilityScope(
        visibility = DockVisibility.Hidden,
        active = tabActive && (entry != null || belongsDetail != null || songDetailId != null),
    )

    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val open = openId?.let { id -> playlists.firstOrNull { it.id == id } }
    // 两个虚拟入口的计数在竖屏/横屏都要用，提到分支外，避免两边各自订阅一份流
    val favorites by libraryViewModel.favorites.collectAsStateWithLifecycle()
    val recent by libraryViewModel.recent.collectAsStateWithLifecycle()
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE

    // 整页推入的三层（浅 → 深）：入口列表 → 歌手/专辑页 → 歌曲信息。
    // 退场动画期间这一层还在画，所以参数取 rememberLastNonNull 留住的最后一次非空值。
    val shownEntry = rememberLastNonNull(entry)
    val shownBelongsDetail = rememberLastNonNull(belongsDetail)
    val shownSongDetailId = rememberLastNonNull(songDetailId)

    val inkIsLight = Color(palette.textPrimary).luminance() > 0.5f
    Box(modifier = Modifier.fillMaxSize()) {
        // 背景统一由外壳的 CatClawPageBackground 画（主题底 + 全局雾面动态）。
        // 这里不再铺暖色 scrim —— 那层会把雾面动态整个盖成纯棕色。
    SecondaryPageStack(
        modifier = Modifier.fillMaxSize(),
        // 全面屏：背景铺满整屏，内容从状态栏下面开始
        contentInsetTop = true,
        layers = listOf(
            // 入口列表：从主页面（歌单架）推进来的最浅一层；歌手/专辑、歌曲信息都可能压在它上面
            SecondaryLayer("entry", visible = entry != null) {
                shownEntry?.let { kind ->
                    PlaylistEntryScreen(
                        kind = kind,
                        viewModel = libraryViewModel,
                        onBack = { entry = null },
                        onOpenDetail = { songDetailId = it },
                        onOpenBelongs = { belongsDetail = it.toLibraryDetail() },
                    )
                }
            },
            // 歌手 / 专辑页：从入口列表或歌单详情里的歌曲菜单推入，压在入口列表之上
            SecondaryLayer("belongsDetail", visible = belongsDetail != null) {
                shownBelongsDetail?.let { d ->
                    LibraryDetailScreen(
                        detail = d,
                        onBack = { belongsDetail = null },
                        onOpenSong = { songDetailId = it },
                        onOpenDetail = { belongsDetail = it },
                        viewModel = libraryViewModel,
                    )
                }
            },
            // 歌曲信息最深：从歌单详情、入口列表、歌手/专辑页都能推入，必须在它们之上
            SecondaryLayer("songDetail", visible = songDetailId != null, contentInsetTop = false) {
                shownSongDetailId?.let { id ->
                    SongDetailScreen(
                        songId = id,
                        load = { libraryViewModel.songDetail(it) },
                        loadLyrics = { libraryViewModel.lyricsFor(it) },
                        onPlay = { libraryViewModel.playSongById(it) },
                        onBack = { songDetailId = null },
                    )
                }
            },
        ),
        base = {
            RevealIn(
                entrance = playlistEntrance,
                order = 0,
                distance = 60.dp,
                modifier = Modifier.fillMaxSize(),
            ) {
            // 横屏 411dp 高的画布堆不下「大 Hero + 两张 130dp 入口卡 + 列表」，列表会被迷你条切掉。
            // 与发现页同一套「双栏舞台」：左边实图主卡、右边玻璃货架，首屏自足；竖屏完全走原来的 Column。
            if (landscape && open == null) {
                LandscapePlaylistStage(
                    playlists = playlists,
                    covers = covers,
                    favoriteCount = favorites.size,
                    recentCount = recent.size,
                    draft = draft,
                    onDraftChange = { draft = it },
                    creating = creating,
                    onToggleCreate = { creating = !creating },
                    onCreate = {
                        viewModel.create(draft)
                        draft = ""
                        creating = false
                    },
                    onOpenFavorites = { entry = PlaylistEntry.Favorites },
                    onOpenRecent = { entry = PlaylistEntry.Recent },
                    editing = editing,
                    draftName = draftName,
                    renameTaken = renameTaken,
                    onRenameDraft = { draftName = it; renameTaken = false },
                    onCancelRename = { editing = null },
                    onSaveRename = { id ->
                        if (viewModel.rename(id, draftName)) editing = null else renameTaken = true
                    },
                    onOpen = { detailViewModel.open(it) },
                    onDelete = { viewModel.delete(it) },
                    onStartRename = { id, name ->
                        draftName = name
                        renameTaken = false
                        editing = id
                    },
                    onCommitOrder = { viewModel.commitPlaylistOrder(it) },
                    primary = primary,
                    secondary = secondary,
                    lxPlaylistIds = lxPlaylistIds,
                    neteaseRecommendations = neteaseRecommendations,
                    lxRecommendations = lxRecommendations,
                    onOpenNeteasePlaylist = onOpenNeteasePlaylist,
                    onOpenLxPlaylist = onOpenLxPlaylist,
                )
            } else if (openId != null) {
                // 独立歌单详情页：一行调用，内部自己收集状态
                com.catclaw.music.kt.ui.playlist.PlaylistDetailScreen(
                    playlistId = openId!!,
                    onBack = { detailViewModel.close() },
                    onOpenMenu = { rowMenu = it },
                    viewModel = detailViewModel,
                )
            } else {
                PlaylistHomeV3(
                    playlists = playlists,
                    covers = covers,
                    favoritesCount = favorites.size,
                    recentCount = recent.size,
                    neteaseAccountName = neteaseAccount?.nickname,
                    neteasePlaylists = neteasePlaylists,
                    neteaseRecommendations = neteaseRecommendations,
                    lxRecommendations = lxRecommendations,
                    lxSourceCount = lxSourceCount,
                    lxLoading = lxRecommendationsLoading,
                    lxPlaylistIds = lxPlaylistIds,
                    draft = draft,
                    creating = creating,
                    editingId = editing,
                    draftName = draftName,
                    renameTaken = renameTaken,
                    onDraft = { draft = it },
                    onToggleCreate = { creating = !creating },
                    onCreate = {
                        if (draft.isNotBlank()) {
                            viewModel.create(draft)
                            draft = ""
                            creating = false
                        }
                    },
                    onOpenFavorites = { entry = PlaylistEntry.Favorites },
                    onOpenRecent = { entry = PlaylistEntry.Recent },
                    onOpenNeteaseMusic = onOpenNeteaseMusic,
                    onOpenLxMusic = onOpenLxMusic,
                    onOpenNeteasePlaylist = onOpenNeteasePlaylist,
                    onOpenLxPlaylist = onOpenLxPlaylist,
                    onDraftName = { draftName = it; renameTaken = false },
                    onCancelRename = { editing = null },
                    onSaveRename = { id -> if (viewModel.rename(id, draftName)) editing = null else renameTaken = true },
                    onStartRename = { id, name ->
                        draftName = name
                        renameTaken = false
                        editing = id
                    },
                    onOpenPlaylist = { detailViewModel.open(it) },
                    onDelete = viewModel::delete,
                    onRefreshLx = { viewModel.refreshLxRecommendations(force = true) },
                )
            } // else：竖屏 Column / 横屏详情层
            }
            rowMenu?.let { target -> SongMenuFor(target = target, menu = detailMenu, onDismiss = { rowMenu = null }) }
        },
    )
    }
}

/** 一张歌单卡 —— MAUI 行：46dp 图标块（系统单用 ic_favorite/ic_history，自建单用首字）+ 名称 + 计数 + 44dp 改名 / 删除 */