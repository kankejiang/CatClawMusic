package com.catclaw.music.kt.ui

import android.app.Activity
import android.content.pm.ActivityInfo
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.FastOutLinearInEasing
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import com.catclaw.music.kt.ui.components.SlideUpPage
import com.catclaw.music.kt.ui.components.PushPage
import com.catclaw.music.kt.ui.components.CatClawDockState
import com.catclaw.music.kt.ui.components.DockVisibility
import com.catclaw.music.kt.ui.components.DockVisibilityScope
import com.catclaw.music.kt.ui.components.LocalTabActive
import com.catclaw.music.kt.ui.components.PageTransitionSpec
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideInHorizontally
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.navigationBarsPadding
import com.catclaw.music.kt.ui.chat.ChatPlusHost
import com.catclaw.music.kt.ui.chat.ChatViewModel
import com.catclaw.music.kt.ui.chat.voice.VoiceModelViewModel
import com.catclaw.music.kt.ui.theme.BarGlass
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.LocalBackdropState
import com.catclaw.music.kt.ui.theme.backdropSource
import com.catclaw.music.kt.ui.theme.rememberBackdropState
import com.catclaw.music.kt.ui.theme.CatClawPageBackground
import com.catclaw.music.kt.ui.theme.ProvidePageBackdrop
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.ui.platform.LocalContext
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.imePadding
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.setValue
import kotlinx.coroutines.delay
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.scale
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.hideFromAccessibility
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.theme.CatClawTheme
import com.catclaw.music.kt.ui.components.DropletTab
import com.catclaw.music.kt.ui.components.DropletTabBar
import com.catclaw.music.kt.ui.screen.FullLyricsScreen
import com.catclaw.music.kt.ui.screen.LibraryScreen
import com.catclaw.music.kt.ui.screen.PlayingScreen
import com.catclaw.music.kt.ui.screen.PlaylistScreen
import com.catclaw.music.kt.ui.screen.RemoteSourcesScreen
import com.catclaw.music.kt.ui.playback.PlayingViewModel
import com.catclaw.music.kt.ui.player.MiniPlayer
import com.catclaw.music.kt.ui.player.SleepTimerDialog
import com.catclaw.music.kt.ui.library.NeteaseImportPanel
import com.catclaw.music.kt.data.netease.OnlinePlaylist
import com.catclaw.music.kt.ui.netease.NeteaseMusicScreen
import com.catclaw.music.kt.ui.library.NeteaseImportViewModel
import com.catclaw.music.kt.ui.theme.GlassTokens
import com.catclaw.music.kt.ui.equalizer.SoundEffectsScreen
import com.catclaw.music.kt.ui.song.SongMenuHost
import com.catclaw.music.kt.ui.share.ShareOptionsHost
import com.catclaw.music.kt.ui.screen.QueueScreen
import com.catclaw.music.kt.ui.screen.SearchScreen
import com.catclaw.music.kt.ui.screen.SettingsDest
import com.catclaw.music.kt.ui.screen.SettingsScreen
import com.catclaw.music.kt.data.settings.AppearanceSettings
import com.catclaw.music.kt.ui.theme.AppearancePalette
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.LocalCustomBackground
import com.catclaw.music.kt.ui.theme.ThemeViewModel
import com.catclaw.music.kt.ui.theme.catClawBackground
import com.catclaw.music.kt.ui.theme.FrostedFlowBackground
import com.catclaw.music.kt.ui.theme.rememberArtworkTint
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import com.catclaw.music.kt.ui.theme.isLightPalette
import com.catclaw.music.kt.core.theme.CoverFlowProcessor
import androidx.compose.runtime.produceState
import androidx.compose.ui.graphics.toArgb
import android.graphics.Bitmap
import com.catclaw.music.kt.ui.player.rememberCover
import com.catclaw.music.kt.ui.theme.coverAuraBackground
import kotlinx.coroutines.launch

/**
 * 顶层结构照搬 MAUI 的 MainPage：五页横滑容器 + 底部四个 tab，设置与远程音乐是全屏子路由。
 *
 * ViewPager 布局：[全屏歌词(0), 正在播放(1), 发现=搜索(2), 歌单(3), 音乐库(4)] ——
 * 底部栏四个 tab 映射到 1..4，第 0 页只能从播放页右滑或点歌词行进入；
 * 歌词页与播放页固定深色预设（MAUI 同规则），其余页跟随深浅色主题。
 */
private const val PAGE_FULL_LYRICS = 0
private const val PAGE_NOW_PLAYING = 1
private const val PAGE_DISCOVER = 2
private const val PAGE_PLAYLIST = 3
private const val PAGE_LIBRARY = 4

/**
 * 页内整页覆盖层（歌曲详情 / 歌词匹配 / 元数据编辑）用它请求隐藏底栏与迷你条。
 * 登记用集合而非布尔：多层叠加时任意一层退场都不会误把 chrome 放出来。
 */
internal val LocalFullScreenRequest = androidx.compose.runtime.staticCompositionLocalOf<(Any, Boolean) -> Unit> {
    { _, _ -> }
}
private const val PAGE_COUNT = 5

/** 图标与 MAUI `MainPage.xaml` 的 TabBar 一致：24×24 的 ic_play / ic_home / ic_playlist / ic_library */
private enum class TopTab(val pageIndex: Int, val labelRes: Int, val iconRes: Int) {
    Playing(PAGE_NOW_PLAYING, R.string.TabPlaying, R.drawable.ic_play),
    Discover(2, R.string.TabDiscover, R.drawable.ic_home),
    Playlist(3, R.string.TabPlaylists, R.drawable.ic_playlist),
    Library(4, R.string.TabLibrary, R.drawable.ic_library),
}

private const val ROUTE_TABS = "tabs"
private const val ROUTE_SETTINGS = "settings"
private const val ROUTE_REMOTE = "remote"
private const val ROUTE_NETEASE = "netease"
private const val ROUTE_LX = "lx"
private const val ROUTE_LX_SCRIPTS = "lx/scripts"
private const val ROUTE_LX_SETTINGS = "lx/settings"

/**
 * 睡眠定时弹窗的「喊一声」入口。
 *
 * 弹窗必须由壳层在**录制层之外**渲染：页面（PlayingScreen）在 `backdropSource` 里面，
 * 它内部再画一块 `liquidGlass` 会采样到自己那一层 —— 真机表现为点开就整页闪退（RenderThread 自采样）。
 */
val LocalSleepTimerOpener = androidx.compose.runtime.staticCompositionLocalOf<() -> Unit> { {} }

@Composable
fun CatClawRoot() {
    val rootNavController = rememberNavController()
    // 悬浮球与聊天页共用一个 ChatViewModel：悬浮球发的消息、语音回复和聊天记录必须是同一份。
    val chatViewModel: ChatViewModel = hiltViewModel()
    val voiceViewModel: VoiceModelViewModel = hiltViewModel()
    // 从歌单 tab 点网易云歌单时，先把歌单对象带到在线音乐路由，进来后由该页消费掉
    var pendingNeteasePlaylist by remember { mutableStateOf<OnlinePlaylist?>(null) }
    var pendingLxPlaylist by remember { mutableStateOf<com.catclaw.music.kt.lxmusic.LxPlaylistItem?>(null) }
    var pendingLxSource by remember { mutableStateOf("") }
    // 从歌单 tab 深链进网易云详情：详情页按返回应当直接回歌单 tab，而不是先退到网易云列表
    var neteaseDeepLink by remember { mutableStateOf(false) }
    // 设置路由一进来落在哪一页。用提升的状态而不是导航参数：只有「从别处直接跳某个子页」才需要它，
    // 而那条路径目前只有一个调用点（音乐库的资料库卡 → 下载管理）
    var settingsDest by remember { mutableStateOf(SettingsDest.Hub) }
    // 横屏设置内嵌状态：true 时盖在 pager 区域上（左侧导航栏保留），不跳全屏路由
    var inlineSettings by remember { mutableStateOf(false) }
    LaunchedEffect(FloatingAssistantLauncher.overlayChatRequest) {
        if (FloatingAssistantLauncher.overlayChatRequest > 0) {
            if (rootNavController.currentDestination?.route != ROUTE_TABS) {
                rootNavController.popBackStack(ROUTE_TABS, false)
            }
            FloatingAssistantLauncher.openChat()
        }
    }
    LaunchedEffect(FloatingAssistantLauncher.pendingVoiceText) {
        val text = FloatingAssistantLauncher.pendingVoiceText ?: return@LaunchedEffect
        // 发完语音不打开聊天页：当前在哪个页面就停在哪个页面。
        // 用 voiceMode 等完整回复，交给悬浮球气泡显示并由 TTS 朗读。
        val reply = runCatching { chatViewModel.sendAndAwait(text) }.getOrNull().orEmpty()
        FloatingAssistantLauncher.deliverVoiceReply(reply)
        FloatingAssistantLauncher.consumeVoiceText()
    }
    LaunchedEffect(FloatingAssistantLauncher.lyricsRequest) {
        if (FloatingAssistantLauncher.lyricsRequest > 0 &&
            rootNavController.currentDestination?.route != ROUTE_TABS
        ) {
            rootNavController.popBackStack(ROUTE_TABS, false)
        }
    }
    ProvidePageBackdrop {
    NavHost(
        navController = rootNavController,
        startDestination = ROUTE_TABS,
        modifier = Modifier.fillMaxSize(),
        // 统一转场（方案 A）：进去从右侧推入、下层左移压暗；返回反向。
        // 时长/曲线全部来自 PageTransitionSpec，和页内二级页是同一套。
        enterTransition = {
            slideInHorizontally(
                animationSpec = tween(
                    durationMillis = PageTransitionSpec.PushEnterMs,
                    easing = PageTransitionSpec.Standard,
                ),
            ) { fullWidth -> fullWidth } + fadeIn(tween(180))
        },
        exitTransition = {
            slideOutHorizontally(
                animationSpec = tween(
                    durationMillis = PageTransitionSpec.PushEnterMs,
                    easing = PageTransitionSpec.Standard,
                ),
            ) { fullWidth -> -fullWidth / 5 } + fadeOut(tween(PageTransitionSpec.PushEnterMs))
        },
        popEnterTransition = {
            slideInHorizontally(
                animationSpec = tween(
                    durationMillis = PageTransitionSpec.PushExitMs,
                    easing = PageTransitionSpec.Standard,
                ),
            ) { fullWidth -> -fullWidth / 5 } + fadeIn(tween(220))
        },
        popExitTransition = {
            slideOutHorizontally(
                animationSpec = tween(
                    durationMillis = PageTransitionSpec.PushExitMs,
                    easing = PageTransitionSpec.Exit,
                ),
            ) { fullWidth -> fullWidth } + fadeOut(tween(PageTransitionSpec.PushExitMs))
        },
    ) {
        composable(ROUTE_TABS) {
            // 横屏把设置内嵌进发现页（侧栏右侧那块），不再全屏覆盖 ——
            // 否则侧栏消失、页面只剩一个孤零零的返回键
            val landscapeNow = androidx.compose.ui.platform.LocalConfiguration.current.orientation ==
                android.content.res.Configuration.ORIENTATION_LANDSCAPE
            TabsHost(
                chatViewModel = chatViewModel,
                onOpenSettings = {
                    if (landscapeNow) {
                        inlineSettings = true
                    } else {
                        settingsDest = SettingsDest.Hub
                        rootNavController.navigate(ROUTE_SETTINGS)
                    }
                },
                onOpenRemote = { rootNavController.navigate(ROUTE_REMOTE) },
                onOpenNeteaseMusic = { rootNavController.navigate(ROUTE_NETEASE) },
                onOpenLxMusic = { rootNavController.navigate(ROUTE_LX) },
                onOpenLxPlaylist = { item, source ->
                    pendingLxPlaylist = item
                    pendingLxSource = source
                    rootNavController.navigate(ROUTE_LX)
                },
                onOpenNeteasePlaylist = { playlist ->
                    pendingNeteasePlaylist = playlist
                    neteaseDeepLink = true
                    rootNavController.navigate(ROUTE_NETEASE)
                },
                onOpenDownloads = {
                    settingsDest = SettingsDest.Downloads
                    rootNavController.navigate(ROUTE_SETTINGS)
                },
                inlineSettings = inlineSettings,
                onCloseInlineSettings = { inlineSettings = false },
            )
        }
        composable(ROUTE_SETTINGS) {
            ThemedSurface {
                SettingsScreen(
                    onBack = { rootNavController.popBackStack() },
                    onOpenRemote = { rootNavController.navigate(ROUTE_REMOTE) },
                    initialDest = settingsDest,
                )
            }
        }
        composable(ROUTE_REMOTE) {
            ThemedSurface {
                RemoteSourcesScreen(onBack = { rootNavController.popBackStack() })
            }
        }
        composable(ROUTE_NETEASE) {
            ThemedSurface {
                NeteaseMusicScreen(
                    onBack = {
                        neteaseDeepLink = false
                        rootNavController.popBackStack()
                    },
                    initialPlaylist = pendingNeteasePlaylist,
                    onInitialPlaylistConsumed = { pendingNeteasePlaylist = null },
                    exitOnDetailClose = neteaseDeepLink,
                )
            }
        }
        composable(ROUTE_LX) {
            ThemedSurface {
                com.catclaw.music.kt.ui.lx.LxMusicScreen(
                    onBack = { rootNavController.popBackStack() },
                    onOpenScripts = { rootNavController.navigate(ROUTE_LX_SCRIPTS) },
                    onOpenSettings = { rootNavController.navigate(ROUTE_LX_SETTINGS) },
                    initialPlaylist = pendingLxPlaylist,
                    initialSource = pendingLxSource,
                    onInitialConsumed = {
                        pendingLxPlaylist = null
                        pendingLxSource = ""
                    },
                )
            }
        }
        composable(ROUTE_LX_SCRIPTS) {
            ThemedSurface {
                com.catclaw.music.kt.ui.lx.LxScriptsScreen(onBack = { rootNavController.popBackStack() })
            }
        }
        composable(ROUTE_LX_SETTINGS) {
            ThemedSurface {
                com.catclaw.music.kt.ui.lx.LxSettingsScreen(onBack = { rootNavController.popBackStack() })
            }
        }
    }
    }
}

/** 全屏子页：按当前外观模式取调色板，背景自己画 */
@Composable
private fun ThemedSurface(content: @Composable () -> Unit) {
    val themeViewModel: ThemeViewModel = hiltViewModel()
    val mode by themeViewModel.mode.collectAsStateWithLifecycle()
    val appearance = themeViewModel.appearance
    val systemDark = isSystemInDarkTheme()
    val palette = remember(mode, systemDark) { AppearancePalette.resolve(mode, systemDark, appearance) }
    val customBg by themeViewModel.customBackground.collectAsStateWithLifecycle()
    CompositionLocalProvider(
        LocalCatClawPalette provides palette,
        LocalCustomBackground provides customBg,
        // 这些页在录制层之外、又自己铺了背景：玻璃无从采样，显式退回实心（不是「忘了提供」）
        LocalBackdropState provides null,
    ) {
        // 全屏路由（设置 / 远程音源 / 网易云）统一在这里让出键盘高度。
        //
        // 背景：Activity 声明了 windowSoftInputMode="adjustResize"，但本工程开了 edge-to-edge，
        // 系统并不会真的压缩窗口 —— 窗口保持整屏、键盘只是盖在上面。这些路由里有表单
        // （远程连接的新增/编辑、AI 设置、网易云登录…），不自己让位的话键盘会盖住底部内容，
        // 而且因为可视区没变小，滚动也滚不到。
        //
        // 放在 ThemedSurface 而不是 NavHost：页签那一支是独立的 TabsHost（发现页/聊天页在
        // 里面自己处理），如果提到 NavHost 会把两份让位叠在一起，聊天输入框反而被顶到键盘背后。
        Box(modifier = Modifier.fillMaxSize().imePadding()) {
            // 统一背景：铺满整屏（含状态栏/手势条）；内容是否让状态栏由各页自己声明
            CatClawPageBackground()
            content()
        }
    }
}

@Composable
private fun TabsHost(
    chatViewModel: ChatViewModel,
    onOpenSettings: () -> Unit,
    // 音乐库的资料库卡要用：远程音乐与下载管理都不是本页内容，得从壳层跳整页
    onOpenRemote: () -> Unit,
    // 网易云在线音乐：整页路由，资料库里那一行点进来
    onOpenNeteaseMusic: () -> Unit,
    // LX 音乐：整页路由（lx 内置源搜索/榜单/歌单）
    onOpenLxMusic: () -> Unit,
    // LX 推荐卡：把具体歌单带进 LX 路由
    onOpenLxPlaylist: (com.catclaw.music.kt.lxmusic.LxPlaylistItem, String) -> Unit,
    // 歌单 tab 的「网易云歌单」货架：点某个歌单后直接打开它的详情
    onOpenNeteasePlaylist: (OnlinePlaylist) -> Unit,
    onOpenDownloads: () -> Unit,
    /** 横屏：设置内嵌在 pager 区域（侧栏保留），不跳全屏路由 */
    inlineSettings: Boolean = false,
    onCloseInlineSettings: () -> Unit = {},
) {
    val scope = rememberCoroutineScope()
    // 睡眠定时弹窗由壳层（录制层之外）渲染，页面只通过 LocalSleepTimerOpener 喊一声
    var sleepTimerOpen by remember { mutableStateOf(false) }
    val themeViewModel: ThemeViewModel = hiltViewModel()
    val mode by themeViewModel.mode.collectAsStateWithLifecycle()
    val systemDark = isSystemInDarkTheme()
    val monetTick by themeViewModel.monetTick.collectAsStateWithLifecycle()
    val themedPalette = remember(mode, systemDark, monetTick) {
        AppearancePalette.resolve(mode, systemDark, themeViewModel.appearance)
    }
    val customBg by themeViewModel.customBackground.collectAsStateWithLifecycle()
    // 启动页只在进入时读一次：中途改设置不该把用户从当前页弹走
    val pagerState = rememberPagerState(
        initialPage = AppearanceSettings.startupToPagerPage(themeViewModel.startupIndex.value),
    ) { PAGE_COUNT }
    LaunchedEffect(FloatingAssistantLauncher.pageRequest) {
        if (FloatingAssistantLauncher.pageRequest > 0) {
            scope.launch { pagerState.animateScrollToPage(PAGE_DISCOVER) }
        }
    }
    LaunchedEffect(FloatingAssistantLauncher.lyricsRequest) {
        if (FloatingAssistantLauncher.lyricsRequest > 0) {
            scope.launch { pagerState.animateScrollToPage(PAGE_FULL_LYRICS) }
        }
    }
    // 底栏选中态：点击的那一下立刻亮（页面先切），横滑则等停稳后再跟上
    var tabSelection by remember {
        mutableIntStateOf((pagerState.currentPage - 1).coerceIn(0, TopTab.entries.size - 1))
    }
    LaunchedEffect(pagerState) {
        snapshotFlow { pagerState.settledPage }.collect { page ->
            tabSelection = (page - 1).coerceIn(0, TopTab.entries.size - 1)
        }
    }

    // 发现页入场方向跟随 Pager 滑动方向：从左边页（播放，index 1）前进到发现 → 内容从右侧滑入；
    // 从右边页（歌单 / 音乐库）后退回发现 → 内容从左侧滑入。
    var lastNonDiscoverPage by remember { mutableIntStateOf(PAGE_NOW_PLAYING) }
    var discoverEntranceSession by remember { mutableIntStateOf(0) }
    var discoverEntranceStartedAt by remember { mutableLongStateOf(0L) }
    LaunchedEffect(pagerState) {
        var previous = pagerState.currentPage
        snapshotFlow { pagerState.currentPage }.collect { page ->
            if (page != PAGE_DISCOVER) {
                lastNonDiscoverPage = page
            } else if (previous != PAGE_DISCOVER) {
                discoverEntranceSession += 1
                discoverEntranceStartedAt = android.os.SystemClock.elapsedRealtime()
            }
            previous = page
        }
    }
    val discoverEntranceDir = if (lastNonDiscoverPage < PAGE_DISCOVER) 1 else -1

    // 歌单页复用发现页的入场动画：从播放/发现（左侧）进入 → 从右滑入；从音乐库（右侧）回来 → 从左滑入。
    var lastNonPlaylistPage by remember { mutableIntStateOf(PAGE_DISCOVER) }
    var playlistEntranceSession by remember { mutableIntStateOf(0) }
    var playlistEntranceStartedAt by remember { mutableLongStateOf(0L) }
    LaunchedEffect(pagerState) {
        var previous = pagerState.currentPage
        snapshotFlow { pagerState.currentPage }.collect { page ->
            if (page != PAGE_PLAYLIST) {
                lastNonPlaylistPage = page
            } else if (previous != PAGE_PLAYLIST) {
                playlistEntranceSession += 1
                playlistEntranceStartedAt = android.os.SystemClock.elapsedRealtime()
            }
            previous = page
        }
    }
    val playlistEntranceDir = if (lastNonPlaylistPage < PAGE_PLAYLIST) 1 else -1

    val dropletTabs = remember { TopTab.entries.map { DropletTab(it.labelRes, it.iconRes) } }


    // 发现页货架「查看全部」要跳到的音乐库列表（一次性指令，LibraryScreen 消费后清空）
    var pendingLibraryKind by remember { mutableStateOf<com.catclaw.music.kt.ui.screen.LibraryKind?>(null) }
    // 音乐库里的二级页（批量处理/任务列表）打开时要锁住 Pager 的横滑：
    // 否则左右一滑就切到别的页签，而二级页状态还留在库里，切回来仍是批量处理页，很突兀
    var librarySubPageOpen by remember { mutableStateOf(false) }
    // 批量处理这类整页二级界面要全屏沉浸：底栏与迷你播放条在它打开时整条隐藏
    var libraryImmersive by remember { mutableStateOf(false) }
    // 页内整页覆盖层（歌曲详情 / 歌词匹配 / 元数据编辑）登记在这里：
    // 用集合而不是布尔，多层叠加时任意一层退场都不会误把底栏放出来
    val fullScreenLayers = remember { androidx.compose.runtime.mutableStateListOf<Any>() }
    val requestFullScreen: (Any, Boolean) -> Unit = remember {
        { holder: Any, on: Boolean ->
            if (on) {
                if (!fullScreenLayers.contains(holder)) fullScreenLayers.add(holder)
            } else {
                fullScreenLayers.remove(holder)
            }
        }
    }
    // 按「已停稳」的页决定调色板，避免滑动中途整屏配色乱跳
    val fixedDarkPages = setOf(PAGE_FULL_LYRICS, PAGE_NOW_PLAYING)
    // 2026-11-07 用户要求：背景三选一（自定义图 / 雾面动态 / 莫奈取色）**只作用于发现页**，
    // 且三者互斥（设置页做成单选）。这里按「当前停在发现页」来决定用哪套。
    val discoverBg by themeViewModel.appearance.discoverBackground.collectAsStateWithLifecycle()
    // 2026-11-07 用户反馈「歌单页和音乐库没应用成功」：三选一的背景要覆盖**三个页签**
    // （发现 / 歌单 / 音乐库），不是只有发现页——之前只在发现页生效，另两页就退回纯渐变，看起来像没生效。
    // 背景跟随 currentPage 而不是 settledPage：settledPage 要等滑动停稳才更新，
    // 期间背景仍是上一页那套，停稳后再换 → 用户看到「先莫奈、再雾面」的两段跳。
    val onTabs = pagerState.currentPage >= 2
    val monetHere = onTabs && discoverBg == com.catclaw.music.kt.data.settings.DiscoverBackground.MONET
    val paletteHere = remember(mode, systemDark, monetTick, monetHere) {
        AppearancePalette.resolve(mode, systemDark, themeViewModel.appearance, monet = monetHere)
    }
    val palette = if (pagerState.settledPage in fixedDarkPages) CatClawTheme.dark else paletteHere
    val backdrop = rememberBackdropState()
    // 2026-11-07 用户反馈：底栏与迷你播放器是黑的，没吃到雾面动态背景。
    // 原因是它们接的是**内容层**的录制（layerBackdrop 只录宿主子节点），渐变/雾面背景是兄弟层，不进录制；
    // 底栏下方大面积没有内容，采出来就是黑。这里单独给**背景层**开一份录制，供这两条玻璃用。
    // 队列页要读同一条队列，所以 VM 在这里取一次往下传（hiltViewModel 按路由作用域，两边共享同一实例）
    val playingViewModel: PlayingViewModel = hiltViewModel()
    val queueSongs by playingViewModel.queueSongs.collectAsStateWithLifecycle()
    val sleepTimerState by playingViewModel.sleep.collectAsStateWithLifecycle()
    val playState by playingViewModel.state.collectAsStateWithLifecycle()
    val positionMs by playingViewModel.positionMs.collectAsStateWithLifecycle()
    var showQueue by remember { mutableStateOf(false) }
    // 音效页和队列页一样是整页覆盖层：它是"播放的附属设置"，不该占一个 pager 槽位
    var showSoundFx by remember { mutableStateOf(false) }
    // 在组合期算好，再喂给下面 pager 宿主的 semantics（见那处的注释）
    val coverLayersOpen = showQueue || showSoundFx
    // 聊天覆盖层打开时悬浮两栏要让位（否则输入行被 TabBar 盖住）
    var chatOpen by remember { mutableStateOf(false) }
    // 覆盖层统一声明 dock 显隐：AI 对话框自己带迷你播放器（在输入框上方），外壳整条 dock 隐藏
    DockVisibilityScope(visibility = DockVisibility.Hidden, active = chatOpen)
    DockVisibilityScope(visibility = DockVisibility.Hidden, active = inlineSettings)
    // MAUI 的显隐规则：`_currentIndex <= 1`（播放页 / 全屏歌词页）收起 TabBar 与 MiniPlayer；
    // 其余页且队列非空时才显示 MiniPlayer
    val immersivePage = pagerState.settledPage <= PAGE_NOW_PLAYING
    val showMiniPlayer = !immersivePage && queueSongs.isNotEmpty() && !inlineSettings
    // 页面级 dock 策略（二级页隐藏 / 歌单详情与 AI 对话框只留迷你条）
    val dockMode = CatClawDockState.visibility
    val dockMiniVisible = when {
        // 播放页 / 全屏歌词：整条 dock 都收起
        immersivePage -> false
        dockMode == DockVisibility.Hidden -> false
        dockMode == DockVisibility.MiniOnly -> queueSongs.isNotEmpty()
        else -> showMiniPlayer
    }
    val dockNavVisible = !immersivePage && dockMode == DockVisibility.Full && !chatOpen && !inlineSettings
    // 横屏：导航从底部搬到左侧（MAUI 横屏就是切到桌面外壳，左侧一条 244dp 侧栏；
    // 手机上 92dp 够放图标+两字标签，不占掉本就不多的横向空间）
    val landscape = androidx.compose.ui.platform.LocalConfiguration.current.orientation ==
        android.content.res.Configuration.ORIENTATION_LANDSCAPE
    val sideRailWidth = 92.dp
    // 播放页（1）与全屏歌词（0）是沉浸页：横屏也不显示侧栏（用户 2026-11-08：播放页面不要显示侧栏）
    val railVisible = landscape && pagerState.settledPage >= 2

    // 手动横屏（MAUI `NowPlayingPage` 那颗旋转按钮）：锁 SensorLandscape，让「手机竖着拿、
    // 但想躺着看播放页」不必先去打开系统的自动旋转。状态放在外壳而不是播放页：
    // 解锁要把 Activity 的 requestedOrientation 一起改回来，播放页自己做不到；
    // 且它现在**跨越页签保持**（见下面的注释），更不能随页面销毁而丢。
    var manualLandscape by remember { mutableStateOf(false) }
    val activity = LocalContext.current as? Activity
    LaunchedEffect(manualLandscape, activity) {
        // 解除时回 UNSPECIFIED（跟随系统），**不是** MAUI 的 SensorPortrait：
        // MAUI 那个应用本身就是竖屏应用，它的「还原」是回竖屏；本端默认跟随传感器，
        // 平板横着放时若被锁成竖屏，就成了另一个 bug
        activity?.requestedOrientation = if (manualLandscape) {
            ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        } else {
            ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        }
    }
    // 手动横屏是**全局**状态，切页不解锁。之前一离开播放页就把 manualLandscape 置回 false，
    // 系统开着「锁定屏幕旋转」时，UNSPECIFIED 会立刻弹回竖屏 —— 用户在横屏播放页点「收起」
    // 切到发现页时整页翻竖（2026-11-26 反馈）。横屏外壳本来就支持侧栏，保持横屏才是预期。
    // 退出横屏的入口仍在播放页 ⋮ 菜单里的「横竖屏切换」（此时值为「横屏中」）。

    CompositionLocalProvider(
        LocalCatClawPalette provides palette,
        // 自定义背景图只在「发现页 + 选中自定义」时提供：其它页拿不到 → 不会串到别的页签
        LocalCustomBackground provides if (onTabs && discoverBg == com.catclaw.music.kt.data.settings.DiscoverBackground.CUSTOM) customBg else null,
        // 液玻材质从这里取宿主层：全 app 的卡片/面板都走它，不必层层传参
        LocalBackdropState provides backdrop,
        LocalSleepTimerOpener provides { sleepTimerOpen = true },
    ) {
        Box(modifier = Modifier.fillMaxSize()) {
            // 2026-10-18 实测（本次卡顿排查）：这一层录的是**整页内容**，而歌词逐字动画每帧都在变，
            // 于是每帧重录一整屏 —— A/B 摘掉它：470fps→589 帧/20s、jank 48%→27%。
            // 但摘掉玻璃就没了，所以还留着；要既保玻璃又去掉这笔开销，得把录制层改成「只录背景」
            // （背景是静的，内容层当兄弟），见下面 [LocalBackdropState] 那段注释。
            // 宿主层：被玻璃透出的内容**必须是它的子节点**。
            // `layerBackdrop` 只录 `drawContent()`，所以写在 backdropSource 之前的 background/padding 不进录制层
            // —— 之前「有玻璃面、内容不糊」就是这个原因（真机：绿块作子节点时底栏立刻读到 (18,187,21)）。
            // 2026-10-03：排查滑动帧率时这行被 A/B 临时摘掉过，忘恢复导致底栏/迷你条玻璃失效——别再摘
            // 内容层 = **录制层**。这正是 Halcyon 的挂法：`EllaAppScreen.kt:1012` 把
            // `Modifier.layerMiuixBackdrop(backdrop)` 挂在**包住内容**的 Box 上，
            // 而它们的底栏/侧栏是这层的**兄弟** —— 消费者不能落在录制层内部。
            // 2026-10-20 实测：把录制层提到最外层（连底栏一起包住）→ 玻璃自采样 →
            // RenderThread SIGSEGV（stack overflow），进程启动即崩。
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .backdropSource(backdrop)
                    // 状态栏留白不再统一加在这里：播放页 / 全屏歌词页要沉浸到状态栏后面
                    // （封面染色铺满整个状态栏区域），留白由各页自己处理（2026-10-01）
                    // 整屏覆盖层（队列 / 音效）压住五页时，身后那页仍留在同一棵无障碍树里——
                    // 真机 dump 量到队列页上「设置」与「返回」两个节点的 bounds 100% 重叠，
                    // 读屏用户能滑进看不见、也点不到的那一层。覆盖层显示时把身后整棵子树摘掉。
                    // 条件在组合期算好再进 semantics：写在 lambda 里的话状态读取发生在语义阶段，
                    // 不会触发重组，覆盖层关掉后那棵子树就再也摘不回来了。
                    .semantics { if (coverLayersOpen) hideFromAccessibility() },
            ) {
                // 2026-11-07：背景挪进**录制层内部**（原来是兄弟层）。
                // 玻璃要透出的是「背景 + 内容」整体；只录内容时，底栏贴屏幕最下方、那里没内容 →
                // 采样成黑（用户反馈「底栏和迷你播放器是黑色的」）。现在背景也在这层里，两处玻璃都能透色。
                // 背景统一由 PageChrome 的 CatClawPageBackground 绘制（主题底 + 雾面动态），
                // 这里不再各页各建一份雾面实例；新页面只要包 CatClawPage 就自动继承。
                CatClawPageBackground()
                    CompositionLocalProvider(LocalFullScreenRequest provides requestFullScreen) {
                    HorizontalPager(
                        state = pagerState,
                        // 音乐库的二级页（批量处理）、整页覆盖层（歌曲详情等）或 AI 对话页打开时禁掉横滑，
                        // 避免在聊天里左右滑一下就把整个页签切走
                        userScrollEnabled = !(librarySubPageOpen && pagerState.currentPage == PAGE_LIBRARY) &&
                            fullScreenLayers.isEmpty() &&
                            !chatOpen,
                        modifier = Modifier
                            .fillMaxSize()
                            // 横屏让出左侧导航栏，否则封面/标题会被侧栏压住（2026-11-08 真机截图）
                            .padding(start = if (railVisible) sideRailWidth + 12.dp else 0.dp),
                        // 预组装左右各一页：发现页几十张封面的首次组装/解码挪到启动空闲期，
                        // 不再压在滑入手势里（positionMs 已收敛到进度条组件，播放页不会再高频重组）
                        beyondViewportPageCount = 1,
                    ) { page ->
                        // 只在页签真的在前台时允许二级页注册 dock 显隐（Pager 会预组装相邻页）
                        CompositionLocalProvider(LocalTabActive provides (pagerState.settledPage == page)) {
                        when (page) {
                            PAGE_FULL_LYRICS -> FullLyricsScreen(
                                // 按「已停稳」的页判可见（对齐 MAUI OnAppearing/OnDisappearing）：
                                // 驱动位置流 60fps↔120ms 降频与进页立即钉行
                                visible = pagerState.settledPage == PAGE_FULL_LYRICS,
                                onClose = { scope.launch { pagerState.animateScrollToPage(PAGE_NOW_PLAYING) } },
                            )
                            PAGE_NOW_PLAYING -> PlayingScreen(
                                onOpenLyrics = { scope.launch { pagerState.animateScrollToPage(PAGE_FULL_LYRICS) } },
                                onOpenSettings = onOpenSettings,
                                onOpenQueue = { showQueue = true },
                                onOpenSoundFx = { showSoundFx = true },
                                // ⌄ 收起：横滑回发现页（网易云的 ⌄ 是关掉播放器回主页面）
                                onCollapse = { scope.launch { pagerState.animateScrollToPage(2) } },
                                manualLandscape = manualLandscape,
                                onToggleLandscape = { manualLandscape = !manualLandscape },
                                viewModel = playingViewModel,
                            )
                            // 普通三页不画状态栏后面的区域，头部从状态栏下方开始
                            2 -> Box(Modifier.fillMaxSize()) {
                                SearchScreen(
                                    chatViewModel = chatViewModel,
                                    active = pagerState.currentPage == 2,
                                    entranceDir = discoverEntranceDir,
                                    entranceSession = discoverEntranceSession,
                                    entranceStartedAt = discoverEntranceStartedAt,
                                    // 货架右上「查看全部」：切到音乐库页并直接打开对应列表
                                    onOpenLibrary = { kind ->
                                        pendingLibraryKind = kind
                                        scope.launch { pagerState.animateScrollToPage(4) }
                                    },
                                    onOpenSettings = onOpenSettings,
                                    onChatOpen = { chatOpen = it },
                                )
                            }
                            3 -> Box(Modifier.fillMaxSize()) {
                                PlaylistScreen(
                                    onOpenNeteasePlaylist = onOpenNeteasePlaylist,
                                    onOpenNeteaseMusic = onOpenNeteaseMusic,
                                    onOpenLxMusic = onOpenLxMusic,
                                    onOpenLxPlaylist = onOpenLxPlaylist,
                                    entranceDir = playlistEntranceDir,
                                    entranceSession = playlistEntranceSession,
                                    entranceStartedAt = playlistEntranceStartedAt,
                                )
                            }
                            else -> Box(Modifier.fillMaxSize()) {
                                LibraryScreen(
                                    onOpenRemote = onOpenRemote,
                                    onOpenDownloads = onOpenDownloads,
                                    onOpenNeteaseMusic = onOpenNeteaseMusic,
                                    onOpenLxMusic = onOpenLxMusic,
                                    initialKind = pendingLibraryKind,
                                    onInitialKindConsumed = { pendingLibraryKind = null },
                                    onSubPageOpenChange = { librarySubPageOpen = it },
                                    onImmersiveChange = { libraryImmersive = it },
                                )
                            }
                        }
                        }
                    }
                    }
            }
            // 底栏/迷你条只在从播放页/歌词页切回页签时「延迟弹出」：减速滑入（LinearOutSlowIn，无回弹），
            // 迷你条先进、底栏延后 90ms 跟进；页签之间来回滑它们原地不动（反复弹会晃眼）。
            // 手势结束落定后弹出手势期间玻璃是空的，模糊不参与滑动帧（gfxinfo A/B：卡顿帧 35%→11%）
            // 「动画进行中 → 玻璃切实心」这个开关**暂时关着**（2026-10-18）。
            //
            // 试过的做法是「最近 120ms 出了几帧」的全局帧率探针，看着很巧，其实是错的：
            // `withFrameNanos` 循环**本身每帧都在请求帧回调** → 应用永远"忙碌" →
            // 玻璃永远切实心（截图里那两条栏已经不发糊了），而且一直按 120Hz 唤醒、白烧电。
            // 这是典型的观察者效应：探针把被测对象改掉了。
            //
            // 正解是让**可滚的那几个列表自己上报**：`snapshotFlow { listState.isScrollInProgress }`
            // （它同时覆盖拖动与惯性滑行）写进一个共享的活动计数，两条栏读这个计数。
            // 要改 6–8 个列表页，所以单独一步做，别在这里糊一个全局启发式。
            // 位置流只在「播放页 / 全屏歌词页真的在台上」时提到 ~60fps（见 LyricsViewModel 的注释）。
            // 由外壳按 settledPage 统一置位，而不是让页面自己 onDispose：
            // 页是**预组装**的（beyondViewportPageCount = 1），旁边那页一直 composed ——
            // 各自置位会让它也跟着 60fps 轮询，白耗电（这条流是主线程轮询）。
            val lyricsViewModel: com.catclaw.music.kt.ui.lyrics.LyricsViewModel = hiltViewModel()
            LaunchedEffect(pagerState) {
                snapshotFlow { pagerState.settledPage }.collect { page ->
                    val onPlayer = page == PAGE_NOW_PLAYING
                    val onLyrics = page == PAGE_FULL_LYRICS
                    playingViewModel.setPlayingSurfaceVisible(onPlayer)
                    lyricsViewModel.setPlayingLyricVisible(onPlayer || onLyrics)
                }
            }
            // 迷你条右侧的「当前句」：derivedStateOf 让重组只发生在**这一句变了**的时候，
            // 而不是每帧（positionMs 每 16ms 一变，直接在组合期读会让整个外壳跟着重组）。
            val lyricsState by lyricsViewModel.lyrics.collectAsStateWithLifecycle()
            val lyricLine by remember(lyricsState) {
                derivedStateOf { lyricsState?.currentLineAt(positionMs) ?: "" }
            }
            val glassOn = true
            val chromeVisible = !immersivePage && !chatOpen
            // 底部 dock（导航栏 + 迷你播放器）统一由页面策略驱动：
            // - 进入播放页 / 二级页：迷你条先下潜（190ms），导航栏晚 70ms 跟上（230ms）
            // - 回场：导航栏先升起（260ms），迷你条晚 60ms 回弹（spring）
            // 只隐藏其中一条时（AI 对话框只收起导航栏）各自单独滑出。
            val miniHideTarget = if (dockMiniVisible) 0f else 1f
            val navHideTarget = if (dockNavVisible) 0f else 1f
            val miniHide = remember { Animatable(miniHideTarget) }
            val navHide = remember { Animatable(navHideTarget) }
            LaunchedEffect(miniHideTarget, navHideTarget) {
                val hidingBoth = miniHideTarget == 1f && navHideTarget == 1f
                val showingBoth = miniHideTarget == 0f && navHideTarget == 0f
                when {
                    hidingBoth -> {
                        launch {
                            miniHide.animateTo(1f, tween(190, easing = FastOutLinearInEasing))
                        }
                        launch {
                            kotlinx.coroutines.delay(70)
                            navHide.animateTo(1f, tween(230, easing = FastOutLinearInEasing))
                        }
                    }
                    showingBoth -> {
                        launch {
                            navHide.animateTo(0f, tween(260, easing = LinearOutSlowInEasing))
                        }
                        launch {
                            kotlinx.coroutines.delay(60)
                            miniHide.animateTo(0f, spring(dampingRatio = 0.78f, stiffness = 380f))
                        }
                    }
                    else -> {
                        launch { miniHide.animateTo(miniHideTarget, tween(220, easing = LinearOutSlowInEasing)) }
                        launch { navHide.animateTo(navHideTarget, tween(220, easing = LinearOutSlowInEasing)) }
                    }
                }
            }
            // 完全退场后不再组合（否则透明元素仍会接触摸）；回场时马上组合，从屏幕外弹回
            val miniSettledHidden by remember(miniHideTarget) {
                derivedStateOf { miniHideTarget == 1f && miniHide.value >= 0.999f }
            }
            val navSettledHidden by remember(navHideTarget) {
                derivedStateOf { navHideTarget == 1f && navHide.value >= 0.999f }
            }
            // 退场动画播完再真正摘下组合（否则 AnimatedVisibility 会先 fadeOut 把动画截断）
            var dockMounted by remember { mutableStateOf(dockMiniVisible || dockNavVisible) }
            LaunchedEffect(dockMiniVisible, dockNavVisible) {
                if (dockMiniVisible || dockNavVisible) {
                    dockMounted = true
                } else {
                    kotlinx.coroutines.delay(380)
                    dockMounted = false
                }
            }
            var miniHeightPx by remember { mutableIntStateOf(0) }
            var navHeightPx by remember { mutableIntStateOf(0) }

            AnimatedVisibility(
                visible = !libraryImmersive && fullScreenLayers.isEmpty() && dockMounted,
                enter = fadeIn(tween(1)),
                exit = fadeOut(tween(130)),
                modifier = Modifier.align(Alignment.BottomCenter),
            ) {
                Column(
                    modifier = Modifier
                        .navigationBarsPadding()
                        // 迷你播放器不贴底：横屏留 12dp、竖屏留 10dp，浮起来才有层次
                        .padding(start = if (landscape) sideRailWidth + 12.dp else 18.dp, end = 18.dp, bottom = if (landscape) 12.dp else 10.dp),
                    verticalArrangement = Arrangement.spacedBy(2.dp),
                ) {
                    val song = playState.currentSong
                    if (song != null && !miniSettledHidden) {
                        MiniPlayer(
                            song = song,
                            lyric = lyricLine,
                            isPlaying = playState.isPlaying,
                            backdrop = backdrop,
                            glassOn = glassOn,
                            // 传 lambda：让这条线在绘制期读位置（否则整个外壳每帧重组，见 MiniPlayer 的注释）
                            progress = {
                                if (playState.durationMs > 0) {
                                    positionMs.toFloat() / playState.durationMs
                                } else {
                                    0f
                                }
                            },
                            modifier = Modifier
                                .fillMaxWidth()
                                .onSizeChanged { miniHeightPx = it.height }
                                .graphicsLayer {
                                    val hide = miniHide.value
                                    if (hide > 0f) {
                                        translationY = hide * miniHeightPx * 1.35f
                                        alpha = (1f - hide).coerceIn(0f, 1f)
                                    }
                                },
                            onOpen = { scope.launch { pagerState.animateScrollToPage(PAGE_NOW_PLAYING) } },
                            onToggle = { playingViewModel.toggle() },
                            onPrevious = { playingViewModel.previous() },
                            onNext = { playingViewModel.next() },
                        )
                    }
                    if (!landscape && !navSettledHidden) {
                        androidx.compose.foundation.layout.Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .onSizeChanged { navHeightPx = it.height }
                                .graphicsLayer {
                                    val hide = navHide.value
                                    if (hide > 0f) {
                                        translationY = hide * navHeightPx * 1.5f
                                        alpha = (1f - hide).coerceIn(0f, 1f)
                                    }
                                },
                        ) {
                            BarGlass(state = backdrop, modifier = Modifier.fillMaxWidth(), glassOn = glassOn) {
                                DropletTabBar(
                                    tabs = dropletTabs,
                                    selectedIndex = tabSelection,
                                    pagePosition = {
                                        (pagerState.currentPage + pagerState.currentPageOffsetFraction) - 1f
                                    },
                                    isDragging = { pagerState.isScrollInProgress },
                                    onSelect = { index ->
                                        tabSelection = index
                                        val page = TopTab.entries.getOrNull(index)?.pageIndex ?: return@DropletTabBar
                                        scope.launch { pagerState.animateScrollToPage(page) }
                                    },
                                    modifier = Modifier.fillMaxSize(),
                                )
                            }
                        }
                    }
                }
            }
            // ── 横屏内嵌设置：盖在 pager 区域上，左侧导航栏保留（侧栏在它之后绘制，仍可点） ──
            // 用统一的推入动画（方案 A）：和全屏路由的设置页同一套观感
            BackHandler(enabled = inlineSettings) { onCloseInlineSettings() }
            PushPage(visible = inlineSettings) {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        // 背景交给统一的 PushPage 外壳（CatClawPageBackground）
                        // 全屏路由的 ThemedSurface 带 statusBarsPadding，内嵌这层原来漏了：
                        // 子页的返回键会压进状态栏（真机 y=77..161px，状态栏 84px）
                        .statusBarsPadding()
                        .padding(start = if (railVisible) sideRailWidth + 12.dp else 0.dp),
                ) {
                    SettingsScreen(
                        onBack = onCloseInlineSettings,
                        onOpenRemote = onOpenRemote,
                        initialDest = SettingsDest.Hub,
                    )
                }
            }
            // ── 横屏左侧导航栏（MAUI 横屏用的是桌面外壳的侧栏；手机横屏宽度有限，收成 92dp 图标栏）
            if (railVisible) {
                androidx.compose.foundation.layout.Column(
                    modifier = Modifier
                        .align(Alignment.CenterStart)
                        .padding(start = 10.dp, top = 10.dp, bottom = 10.dp)
                        .width(sideRailWidth - 10.dp)
                        .statusBarsPadding()
                        .navigationBarsPadding()
                        // 卡面统一走 glassCard —— 手写 α.10 面 + α.16 描边会被 VisualLanguageTest 拦下
                        .glassCard(palette = palette, corner = 20)
                        .padding(vertical = 6.dp, horizontal = 4.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    // 2026-11-09 真机 dump：原来每项按 75dp 排，第 5 项「设置」的文字落在
                    // y 393..417dp，而横屏画布只有 411dp —— 齿轮看得到、文字被裁在侧栏底边外。
                    // 五项一起收紧垂直节奏，让设置也带上文字标签。
                    verticalArrangement = Arrangement.spacedBy(2.dp),
                ) {
                    TopTab.entries.forEach { tab ->
                        // 内嵌设置打开时，高亮归设置项，tab 全部让位
                        val selected = pagerState.settledPage == tab.pageIndex && !inlineSettings
                        androidx.compose.foundation.layout.Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(14.dp))
                                .then(
                                    if (selected) {
                                        Modifier.background(Color(palette.primaryLight).copy(alpha = 0.18f))
                                    } else {
                                        Modifier
                                    },
                                )
                                .clickable {
                                    // 点任意 tab 先收起内嵌设置，再切页
                                    onCloseInlineSettings()
                                    scope.launch { pagerState.animateScrollToPage(tab.pageIndex) }
                                }
                                .padding(vertical = 5.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(5.dp),
                        ) {
                            Icon(
                                painter = painterResource(tab.iconRes),
                                contentDescription = stringResource(tab.labelRes),
                                tint = if (selected) {
                                    Color(palette.textPrimary)
                                } else {
                                    Color(palette.textPrimary).copy(alpha = 0.55f)
                                },
                                modifier = Modifier.size(22.dp),
                            )
                            Text(
                                text = stringResource(tab.labelRes),
                                fontSize = 9.5.sp,
                                color = if (selected) {
                                    Color(palette.textPrimary)
                                } else {
                                    Color(palette.textPrimary).copy(alpha = 0.55f)
                                },
                            )
                        }
                    }

                    // 「设置」从顶部图标挪到侧栏（用户 2026-11-09）
                    // 内嵌设置打开时这一项要接过高亮，否则侧栏会一直停在切换前那个 tab 上
                    val settingsSelected = inlineSettings
                    androidx.compose.foundation.layout.Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(14.dp))
                            .then(
                                if (settingsSelected) {
                                    Modifier.background(Color(palette.primaryLight).copy(alpha = 0.18f))
                                } else {
                                    Modifier
                                },
                            )
                            .clickable { onOpenSettings() }
                            .padding(vertical = 5.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        Icon(
                            painter = painterResource(R.drawable.ic_settings),
                            contentDescription = stringResource(R.string.Settings),
                            tint = if (settingsSelected) {
                                Color(palette.textPrimary)
                            } else {
                                Color(palette.textPrimary).copy(alpha = 0.72f)
                            },
                            modifier = Modifier.size(22.dp),
                        )
                        Text(
                            text = stringResource(R.string.Settings),
                            fontSize = 9.5.sp,
                            color = if (settingsSelected) {
                                Color(palette.textPrimary)
                            } else {
                                Color(palette.textPrimary).copy(alpha = 0.72f)
                            },
                            maxLines = 1,
                        )
                    }
                }
            }

            // 睡眠定时弹窗：放在 backdropSource 之外，liquidGlass 才能安全地采样身后的播放页。
            // 返回键在这一层接住（弹窗内部不再重复注册）
            BackHandler(enabled = sleepTimerOpen) { sleepTimerOpen = false }
            if (sleepTimerOpen) {
                SleepTimerDialog(
                    sleep = sleepTimerState,
                    onStart = { minutes, stopAfterSong, fadeOut ->
                        playingViewModel.startSleepTimer(minutes, stopAfterSong, fadeOut)
                        sleepTimerOpen = false
                    },
                    onCancel = {
                        playingViewModel.cancelSleepTimer()
                        sleepTimerOpen = false
                    },
                    onDismiss = { sleepTimerOpen = false },
                )
            }
            // 全屏歌词页是 pager 的第 0 页而不是 NavHost 路由，没人接系统返回键就是**直接退掉整个应用**
            // （真机：歌词页按返回掉回桌面）。它是从播放页滑出来的，返回就该滑回去。
            // 排在下面两条之前：覆盖层压着歌词页时，返回要先退覆盖层（后组合者优先）。
            BackHandler(enabled = pagerState.currentPage == PAGE_FULL_LYRICS) {
                scope.launch { pagerState.animateScrollToPage(PAGE_NOW_PLAYING) }
            }
            // 系统返回键先退掉最上层的覆盖层。这两层是压在发现页（聊天/统计）之上的整屏层，
            // 而 Compose 的 BackHandler 是**后组合者优先**，所以放在这里正好盖过发现页那两条
            BackHandler(enabled = showQueue) { showQueue = false }
            BackHandler(enabled = showSoundFx) { showSoundFx = false }
            // 队列：底部液态玻璃弹窗（参考网易云队列面板），宿主就在同一窗口，能采到身后的播放页
            // 覆盖层统一从底部滑上来（SlideUpPage），关闭时滑走
            SlideUpPage(visible = showQueue) {
                QueueScreen(viewModel = playingViewModel, onBack = { showQueue = false })
            }
            // 歌曲长按菜单：同理放在根层，面板才是真液态玻璃（Dialog 是另一个窗口，采不到背景）
            SongMenuHost()
            // ＋ 面板与播放页「更多」菜单同一个根层挂点，复用同一套液态玻璃
            ChatPlusHost()
            // 分享二选一：与长按菜单同一套根层 / 液态玻璃语言
            ShareOptionsHost()
            // 音效页：MAUI 从播放页 modal push 出去，这里同样盖满整屏（不占 pager 槽位）
            SlideUpPage(visible = showSoundFx) {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .statusBarsPadding(),
                ) {
                    SoundEffectsScreen(onBack = { showSoundFx = false })
                }
            }
        }
    }
}



/**
 * 当前该显示哪一句歌词：二分找「最后一个 startMs <= position 的行」。
 * 返回空串 = 还没到第一句 / 没歌词（UI 那边据此把这块收窄，不占位）。
 */
private fun com.catclaw.music.kt.core.lyrics.Lyrics.currentLineAt(positionMs: Long): String {
    val list = lines
    if (list.isEmpty()) return ""
    var lo = 0
    var hi = list.lastIndex
    var hit = -1
    while (lo <= hi) {
        val mid = (lo + hi) ushr 1
        if (list[mid].startMs <= positionMs) {
            hit = mid
            lo = mid + 1
        } else {
            hi = mid - 1
        }
    }
    return if (hit >= 0) list[hit].text.trim() else ""
}





