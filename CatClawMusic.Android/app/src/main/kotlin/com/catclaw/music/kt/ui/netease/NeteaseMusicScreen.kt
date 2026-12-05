package com.catclaw.music.kt.ui.netease

import android.content.res.Configuration
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.netease.NeteaseArtist
import com.catclaw.music.kt.data.netease.NeteasePlaylistClient
import com.catclaw.music.kt.data.netease.OnlinePlaylist
import androidx.compose.runtime.saveable.rememberSaveable
import com.catclaw.music.kt.core.library.SongSortFields
import com.catclaw.music.kt.core.library.SongSortKey
import com.catclaw.music.kt.core.library.defaultDescending
import com.catclaw.music.kt.core.library.filterAndSortSongs
import com.catclaw.music.kt.ui.screen.sortLabelRes
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.ui.song.SongCollectionScreen
import com.catclaw.music.kt.ui.screen.PlaylistDetailHeader
import com.catclaw.music.kt.ui.screen.PlaylistSongRowUi
import com.catclaw.music.kt.ui.screen.PlaylistSongUi
import com.catclaw.music.kt.ui.components.FadeUpPage
import com.catclaw.music.kt.ui.components.SecondaryLayer
import com.catclaw.music.kt.ui.components.SecondaryPageStack
import com.catclaw.music.kt.ui.components.rememberLastNonNull
import com.catclaw.music.kt.ui.library.NeteaseImportPanel
import com.catclaw.music.kt.ui.library.NeteaseImportViewModel
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSearchField
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.isLightPalette
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import kotlinx.coroutines.delay

/**
 * 网易云在线音乐页 —— 对应插件 `NeteaseOnlineMusicPage`。
 *
 * 结构：首页（快捷入口 + 推荐歌单 + 我的歌单 + 榜单）→ 歌单/每日推荐/FM 详情 → 搜索 → 登录。
 * 数据与请求都在 [NeteaseMusicViewModel] 里，页面只按状态画。
 *
 * 竖屏优先：顶部固定两行（标题与账号 / 整行搜索框），卡片用方形封面；
 * 横屏保留单行顶栏与 112dp 封面，避免首屏被大卡片吃掉。
 */
@Composable
fun NeteaseMusicScreen(
    onBack: () -> Unit,
    /** 从歌单 tab 的「网易云歌单」货架进来时，直接打开这个歌单 */
    initialPlaylist: OnlinePlaylist? = null,
    onInitialPlaylistConsumed: () -> Unit = {},
    /** true：详情页返回时直接退出整个在线音乐路由（从歌单 tab 深链进来时用） */
    exitOnDetailClose: Boolean = false,
    viewModel: NeteaseMusicViewModel = hiltViewModel(),
    importViewModel: NeteaseImportViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val home by viewModel.home.collectAsStateWithLifecycle()
    val homeTab by viewModel.homeTab.collectAsStateWithLifecycle()
    val square by viewModel.square.collectAsStateWithLifecycle()
    val topArtists by viewModel.topArtists.collectAsStateWithLifecycle()
    val search by viewModel.search.collectAsStateWithLifecycle()
    val detail by viewModel.detail.collectAsStateWithLifecycle()
    val account by viewModel.account.collectAsStateWithLifecycle()
    val myPlaylists by viewModel.myPlaylists.collectAsStateWithLifecycle()
    val loginState by viewModel.login.collectAsStateWithLifecycle()
    val smsCountdown by viewModel.smsCountdown.collectAsStateWithLifecycle()
    val likedIds by viewModel.likedIds.collectAsStateWithLifecycle()
    val toast by viewModel.toast.collectAsStateWithLifecycle()
    val quality by viewModel.quality.collectAsStateWithLifecycle()
    var query by remember { mutableStateOf("") }
    var showLogin by remember { mutableStateOf(false) }
    var showImport by remember { mutableStateOf(false) }
    var showCreatePlaylist by remember { mutableStateOf(false) }
    var newPlaylistName by remember { mutableStateOf("") }

    // 新版网易云 Hub：推荐 / 搜索 / 歌单 / 我的（对齐官方顶部 tab，去掉了排行榜/歌手独立页）
    var hubTab by rememberSaveable { mutableIntStateOf(0) }
    val dailySongs by viewModel.dailySongs.collectAsStateWithLifecycle()
    val hotWords by viewModel.hotWords.collectAsStateWithLifecycle()
    val likedSongs by viewModel.likedSongs.collectAsStateWithLifecycle()
    val profileInfo by viewModel.profileInfo.collectAsStateWithLifecycle()
    val weeklySongs by viewModel.weeklySongs.collectAsStateWithLifecycle()
    val weeklyPlayTotal by viewModel.weeklyPlayTotal.collectAsStateWithLifecycle()
    val artistDetail by viewModel.artistDetail.collectAsStateWithLifecycle()

    LaunchedEffect(Unit) { viewModel.loadHome() }
    LaunchedEffect(hubTab) {
        when (hubTab) {
            0 -> viewModel.ensureRecommendLoaded()
            1 -> if (home.toplists.isEmpty() && !home.loading) viewModel.loadHome()
            2 -> if (topArtists.isEmpty()) viewModel.loadTopArtists()
            3 -> viewModel.ensureHotWordsLoaded()
            4 -> if (square.playlists.isEmpty() && !square.loading) viewModel.loadSquare()
            5 -> viewModel.ensureProfileLoaded()
        }
    }
    LaunchedEffect(initialPlaylist?.id) {
        initialPlaylist?.let {
            viewModel.openPlaylist(it)
            onInitialPlaylistConsumed()
        }
    }

    // 详情页在页内切换而不是导航路由：返回键应当先退回列表，再退整页
    BackHandler(enabled = detail != null) {
        if (exitOnDetailClose) onBack() else viewModel.closeDetail()
    }
    BackHandler(enabled = artistDetail != null) { viewModel.closeArtist() }
    BackHandler(enabled = showLogin) { showLogin = false }
    BackHandler(enabled = showImport) { showImport = false }

    // 改成推入转场后，hub 主内容在详情页打开时仍留在组合里（以前是整块 if 移出）：
    // hub 搜索框的焦点/键盘不会自己收，详情页底部也有搜索框，不收键盘会挡住详情页、输入还会落进被盖住的那个框里。
    val focusManager = LocalFocusManager.current
    LaunchedEffect(detail != null, artistDetail != null) {
        if (detail != null || artistDetail != null) focusManager.clearFocus()
    }

    // 详情页的过滤 / 排序状态由 VM 提供（UI 不再自己维护）
    val detailSongs by viewModel.detailDisplaySongs.collectAsStateWithLifecycle()
    val detailQuery by viewModel.detailQuery.collectAsStateWithLifecycle()
    val detailSort by viewModel.detailSort.collectAsStateWithLifecycle()
    val detailDescending by viewModel.detailDescending.collectAsStateWithLifecycle()

    // 整页二级页统一用推入转场：base（网易云 hub）→ 歌单/每日推荐/专辑详情 → 歌手详情。
    // 退出动画期间 visible 已为 false、VM 里的状态也已清空，所以要保留「上一次非空」的状态来画内容。
    val shownDetail = rememberLastNonNull(detail)
    val shownArtist = rememberLastNonNull(artistDetail)
    // 关闭详情后 detailDisplaySongs 会立刻变空：退场动画期间沿用上一次的列表，避免滑出时列表先闪空
    val shownDetailSongs = rememberLastNonNull(detailSongs.takeIf { it.isNotEmpty() })

    Box(modifier = Modifier.fillMaxSize()) {
        SecondaryPageStack(
            // 全面屏：背景铺满整屏，内容让出状态栏
            contentInsetTop = true,
            modifier = Modifier.fillMaxSize(),
            layers = listOf(
                // 歌单 / 每日推荐 / 我喜欢的音乐 / 专辑：VM 里都是同一个 detail 状态，画同一页
                SecondaryLayer("detail", visible = detail != null) {
                    shownDetail?.let { openedDetail ->
                        NeteasePlaylistDetail(
                            detail = openedDetail,
                            likedIds = likedIds,
                            onBack = { if (exitOnDetailClose) onBack() else viewModel.closeDetail() },
                            onPlayAll = { viewModel.playAll(openedDetail.songs) },
                            onPlayAllShuffled = { viewModel.playAll(openedDetail.songs.shuffled()) },
                            songs = if (detail != null) detailSongs else shownDetailSongs.orEmpty(),
                            query = detailQuery,
                            sort = detailSort,
                            descending = detailDescending,
                            onQuery = viewModel::setDetailQuery,
                            onSort = viewModel::toggleDetailSort,
                            onPlayAt = { viewModel.playFrom(openedDetail.songs, it) },
                            onLike = { song, like -> viewModel.like(song, like) },
                        )
                    }
                },
                // 歌手详情：可从 hub、排行榜、搜索结果、详情页里的歌手名进入，永远压在详情页之上
                SecondaryLayer("artistDetail", visible = artistDetail != null) {
                    shownArtist?.let { openedArtist ->
                        ArtistDetailPage(
                            state = openedArtist,
                            onBack = viewModel::closeArtist,
                            onSelectTab = viewModel::setArtistTab,
                            onPlayTop = viewModel::playArtistTop,
                            onPlayAll = viewModel::playArtistAll,
                            onOpenAlbum = viewModel::openAlbum,
                            onOpenArtist = viewModel::openArtist,
                        )
                    }
                },
            ),
            base = {
                Column(modifier = Modifier.fillMaxSize()) {
                    TopBar(
                        query = query,
                        onQueryChange = {},
                        accountName = account?.nickname,
                        quality = quality,
                        onCycleQuality = viewModel::cycleQuality,
                        onOpenLogin = { showLogin = true },
                        onBack = onBack,
                        showSearch = false,
                    )

                    HubTabsBar(selected = hubTab, onSelect = { hubTab = it })

                    when (hubTab) {
                        1 -> RankGrid(
                            toplists = home.toplists,
                            onOpenPlaylist = viewModel::openPlaylist,
                        )
                        2 -> ArtistGrid(artists = topArtists, onOpenArtist = viewModel::openArtist)
                        3 -> HubSearchTab(
                            query = query,
                            onQueryChange = {
                                query = it
                                viewModel.search(it)
                            },
                            hotWords = hotWords,
                            onSearchWord = { word ->
                                query = word
                                viewModel.search(word)
                            },
                            onOpenArtists = { hubTab = 2 },
                            onOpenSquare = { hubTab = 4 },
                            results = {
                                HubSearchResults(
                                    search = search,
                                    likedIds = likedIds,
                                    onPlay = { index -> viewModel.playFrom(search.songs, index) },
                                    onOpenPlaylist = viewModel::openPlaylist,
                                    onOpenArtist = viewModel::openArtist,
                                    onLoadMore = viewModel::loadMoreSearch,
                                )
                            },
                        )
                        4 -> SquareList(
                            square = square,
                            onSelectCategory = { viewModel.loadSquare(it) },
                            onOpenPlaylist = viewModel::openPlaylist,
                            onLoadMore = viewModel::loadMoreSquare,
                        )
                        5 -> HubProfileTab(
                            account = account?.let { HubAccount(it.nickname, it.avatarUrl) },
                            profile = profileInfo,
                            myPlaylists = myPlaylists,
                            likedSongs = likedSongs,
                            weeklySongs = weeklySongs,
                            weeklyPlayTotal = weeklyPlayTotal,
                            onLogin = { showLogin = true },
                            onLogout = { viewModel.logout() },
                            onOpenLiked = viewModel::openLikedFromHub,
                            onOpenPlaylist = viewModel::openPlaylist,
                            onOpenWeeklyRank = viewModel::openWeeklyRank,
                            onCreatePlaylist = {
                                newPlaylistName = ""
                                showCreatePlaylist = true
                            },
                            onImportPlaylist = { showImport = true },
                        )
                        else -> RecommendTab(
                            home = home,
                            daily = dailySongs,
                            artists = topArtists,
                            loggedIn = account != null,
                            onOpenDaily = viewModel::openDaily,
                            onPrivateFm = viewModel::playPrivateFm,
                            onOpenLiked = viewModel::openLiked,
                            onOpenSquare = { hubTab = 4 },
                            onOpenPlaylist = viewModel::openPlaylist,
                            onPlayDaily = { index -> viewModel.playFrom(dailySongs, index) },
                            onOpenArtist = viewModel::openArtist,
                        )
                    }
                }
            },
        )

        // 导入歌单是弹窗式面板（遮罩 + 居中卡片），用统一的淡入上浮转场，不进二级页栈
        FadeUpPage(visible = showImport) {
            val importState by importViewModel.state.collectAsStateWithLifecycle()
            NeteaseImportPanel(
                state = importState,
                onStart = importViewModel::start,
                onReset = importViewModel::reset,
                onDismiss = { showImport = false },
            )
        }

        if (showCreatePlaylist) {
            androidx.compose.ui.window.Dialog(onDismissRequest = { showCreatePlaylist = false }) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(22.dp))
                        .background(Color(0xFF14161E))
                        .padding(20.dp),
                ) {
                    Text(
                        text = stringResource(R.string.netease_profile_new_playlist),
                        fontSize = 18.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(0xFFF3F4F8),
                    )
                    Spacer(Modifier.height(14.dp))
                    GlassSearchField(
                        query = newPlaylistName,
                        onChange = { newPlaylistName = it },
                        placeholder = stringResource(R.string.netease_new_playlist_hint),
                        modifier = Modifier.fillMaxWidth(),
                        compact = true,
                    )
                    Spacer(Modifier.height(16.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.End,
                    ) {
                        PillLabel(
                            text = "取消",
                            onClick = { showCreatePlaylist = false },
                            filled = false,
                        )
                        Spacer(Modifier.width(10.dp))
                        PillLabel(
                            text = "创建",
                            onClick = {
                                viewModel.createPlaylist(newPlaylistName)
                                showCreatePlaylist = false
                            },
                            enabled = newPlaylistName.isNotBlank(),
                            filled = true,
                        )
                    }
                }
            }
        }

        // 登录面板同样是弹窗式覆盖：淡入上浮，不参与整页推入的层级
        FadeUpPage(visible = showLogin) {
            LoginOverlay(
                accountName = account?.nickname,
                state = loginState,
                countdown = smsCountdown,
                onSendSms = { phone, country -> viewModel.sendSmsCode(phone, country) },
                onLoginSms = { phone, captcha, country ->
                    viewModel.loginWithSms(phone, captcha, country)
                },
                onLoginPassword = { accountName2, password, country ->
                    viewModel.loginWithPassword(accountName2, password, country)
                },
                onLogout = {
                    viewModel.logout()
                    showLogin = false
                },
                onDismiss = {
                    viewModel.resetLoginState()
                    showLogin = false
                },
            )
        }

        toast?.let { message ->
            LaunchedEffect(message) {
                delay(2_500)
                viewModel.consumeToast()
            }
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(bottom = 92.dp)
                    .align(Alignment.BottomCenter),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    text = message,
                    fontSize = 12.sp,
                    color = Color(palette.textPrimary),
                    modifier = Modifier
                        .glassCard(palette = palette, corner = 999)
                        .padding(horizontal = 16.dp, vertical = 8.dp),
                )
            }
        }
    }
}

// ── 顶栏 ───────────────────────────────────────────────────────
