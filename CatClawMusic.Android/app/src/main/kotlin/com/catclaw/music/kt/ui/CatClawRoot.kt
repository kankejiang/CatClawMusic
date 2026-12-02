package com.catclaw.music.kt.ui

import android.app.Activity
import android.content.pm.ActivityInfo
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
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
import com.catclaw.music.kt.ui.theme.BarGlass
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.LocalBackdropState
import com.catclaw.music.kt.ui.theme.backdropSource
import com.catclaw.music.kt.ui.theme.rememberBackdropState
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
 * TabBar 的一格 —— 对应 MAUI 的 `TabItem{i}`：选中态是 accent 色 α .28 的圆角 12 胶囊（`TabBg{i}` margin 4/3），
 * 图标 24、标签 10sp，选中时图标 1.15 / 标签 1.1 缩放，未选中降到 .6 亮度（MAUI 用 *_gray.svg）。
 */
@Composable
private fun TabCell(
    tab: TopTab,
    selected: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val active = Color(palette.textPrimary)
    val content = if (selected) active else active.copy(alpha = 0.6f)
    Box(modifier = modifier.clickable(onClick = onClick), contentAlignment = Alignment.Center) {
        if (selected) {
            Spacer(
                modifier = Modifier
                    .matchParentSize()
                    .padding(horizontal = 4.dp, vertical = 3.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(active.copy(alpha = 0.28f)),
            )
        }
        Column(
            modifier = Modifier.padding(vertical = 8.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Icon(
                painter = painterResource(tab.iconRes),
                contentDescription = null,
                tint = content,
                modifier = Modifier
                    .size(24.dp)
                    .scale(if (selected) 1.15f else 1f),
            )
            Text(
                text = stringResource(tab.labelRes),
                fontSize = 10.sp,
                color = content,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.scale(if (selected) 1.1f else 1f),
            )
        }
    }
}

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
    // 从歌单 tab 点网易云歌单时，先把歌单对象带到在线音乐路由，进来后由该页消费掉
    var pendingNeteasePlaylist by remember { mutableStateOf<OnlinePlaylist?>(null) }
    // 从歌单 tab 深链进网易云详情：详情页按返回应当直接回歌单 tab，而不是先退到网易云列表
    var neteaseDeepLink by remember { mutableStateOf(false) }
    // 设置路由一进来落在哪一页。用提升的状态而不是导航参数：只有「从别处直接跳某个子页」才需要它，
    // 而那条路径目前只有一个调用点（音乐库的资料库卡 → 下载管理）
    var settingsDest by remember { mutableStateOf(SettingsDest.Hub) }
    // 横屏设置内嵌状态：true 时盖在 pager 区域上（左侧导航栏保留），不跳全屏路由
    var inlineSettings by remember { mutableStateOf(false) }
    NavHost(
        navController = rootNavController,
        startDestination = ROUTE_TABS,
        modifier = Modifier.fillMaxSize(),
    ) {
        composable(ROUTE_TABS) {
            // 横屏把设置内嵌进发现页（侧栏右侧那块），不再全屏覆盖 ——
            // 否则侧栏消失、页面只剩一个孤零零的返回键
            val landscapeNow = androidx.compose.ui.platform.LocalConfiguration.current.orientation ==
                android.content.res.Configuration.ORIENTATION_LANDSCAPE
            TabsHost(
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
        Box(modifier = Modifier.fillMaxSize().catClawBackground().statusBarsPadding().imePadding(), content = { content() })
    }
}

@Composable
private fun TabsHost(
    onOpenSettings: () -> Unit,
    // 音乐库的资料库卡要用：远程音乐与下载管理都不是本页内容，得从壳层跳整页
    onOpenRemote: () -> Unit,
    // 网易云在线音乐：整页路由，资料库里那一行点进来
    onOpenNeteaseMusic: () -> Unit,
    // LX 音乐：整页路由（lx 内置源搜索/榜单/歌单）
    onOpenLxMusic: () -> Unit,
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
    // MAUI 的显隐规则：`_currentIndex <= 1`（播放页 / 全屏歌词页）收起 TabBar 与 MiniPlayer；
    // 其余页且队列非空时才显示 MiniPlayer
    val immersivePage = pagerState.settledPage <= PAGE_NOW_PLAYING
    val showMiniPlayer = !immersivePage && queueSongs.isNotEmpty() && !inlineSettings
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
                val coverAura = rememberCover(
                    coverArtPath = playState.currentSong?.coverArtPath,
                    audioPath = playState.currentSong?.filePath,
                    maxPx = 256,
                    songId = playState.currentSong?.id ?: 0,
                )
                val coverFlowSource by produceState<CoverFlowProcessor.CoverSource?>(null, coverAura) {
                    value = withContext(Dispatchers.Default) {
                        coverAura?.let { bmp ->
                            val side = maxOf(bmp.width, bmp.height)
                            val scaled = if (side > CoverFlowProcessor.SOURCE_MAX_DIM) {
                                val k = CoverFlowProcessor.SOURCE_MAX_DIM.toFloat() / side
                                Bitmap.createScaledBitmap(
                                    bmp,
                                    (bmp.width * k).toInt().coerceAtLeast(1),
                                    (bmp.height * k).toInt().coerceAtLeast(1),
                                    true,
                                )
                            } else {
                                bmp
                            }
                            val px = IntArray(scaled.width * scaled.height)
                            scaled.getPixels(px, 0, scaled.width, 0, 0, scaled.width, scaled.height)
                            CoverFlowProcessor.scaleSource(px, scaled.width, scaled.height)
                        }
                    }
                }
                Box(modifier = Modifier.fillMaxSize().catClawBackground()) {
                    // 2026-11-06：雾面背景**常驻组合**，不再按页开关。
                    // 帧是后台线程异步渲染的：换页时才组合出的实例会先画一次纯色底、再变成动态背景
                    //（发现页「从灰变动态」那一下就是这么来的）。现在实例一直都在，帧缓存也一直是热的；
                    // 动画只在三个页签与全屏歌词页跑，播放页暂停但保留最后一帧。
                    // 全屏歌词页不再自己画一层：同一实例贯穿，换页既不闪、也不会两层叠加变亮。
                    // 2026-11-07：雾面背景只给「发现页 + 选中雾面」与全屏歌词页；其它页只有主题渐变。
                    // 2026-11-15 用户反馈「切页仍有短暂闪烁」：
                    // 之前即便实例常驻，也还在按页切 `alpha`（0↔1）。`Modifier.alpha` 会为这一层
                    // 单建一个离屏 RenderNode，值一变就要重建/丢弃，中间那一帧画不出来 —— 就是闪。
                    // 现在**彻底不切显隐**：雾面一直在画，发现/歌单/库直接露出来，
                    // 播放页与全屏歌词页各自用不透明的封面底把它盖住（这正是它们本来的样子）。
                    // 没有可见性变化，就没有可丢的那一帧。
                    FrostedFlowBackground(
                        // 2026-11-07 用户要求：**暂停就冻结**、播放才流动。
                        // FrostedFlowBackground 在暂停时会先渲染一帧再停（见那里的注释），
                        // 所以启动/暂停态背景仍然可见，只是不再流动。
                        isActive = playState.isPlaying,
                        isScrolling = false,
                        tint = rememberArtworkTint(coverAura),
                        modifier = Modifier.fillMaxSize(),
                        isDark = !isLightPalette(palette),
                        coverSource = coverFlowSource,
                        accentArgb = rememberArtworkTint(coverAura).toArgb() and 0xFFFFFF,
                    )
                }
                    CompositionLocalProvider(LocalFullScreenRequest provides requestFullScreen) {
                    HorizontalPager(
                        state = pagerState,
                        // 音乐库的二级页（批量处理）或整页覆盖层（歌曲详情等）打开时禁掉横滑，避免误切页签
                        userScrollEnabled = !(librarySubPageOpen && pagerState.currentPage == PAGE_LIBRARY) &&
                            fullScreenLayers.isEmpty(),
                        modifier = Modifier
                            .fillMaxSize()
                            // 横屏让出左侧导航栏，否则封面/标题会被侧栏压住（2026-11-08 真机截图）
                            .padding(start = if (railVisible) sideRailWidth + 12.dp else 0.dp),
                        // 预组装左右各一页：发现页几十张封面的首次组装/解码挪到启动空闲期，
                        // 不再压在滑入手势里（positionMs 已收敛到进度条组件，播放页不会再高频重组）
                        beyondViewportPageCount = 1,
                    ) { page ->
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
                            2 -> Box(Modifier.fillMaxSize().statusBarsPadding()) {
                                SearchScreen(
                                    active = pagerState.currentPage == 2,
                                    // 货架右上「查看全部」：切到音乐库页并直接打开对应列表
                                    onOpenLibrary = { kind ->
                                        pendingLibraryKind = kind
                                        scope.launch { pagerState.animateScrollToPage(4) }
                                    },
                                    onOpenSettings = onOpenSettings,
                                    onChatOpen = { chatOpen = it },
                                    // 聊天模式下这条迷你条浮在输入行上面：高度让出去，
                                    // 否则输入框正好压在条子底下（MAUI 是 `SetBottomReservedHeight(extra)`）
                                    chatBottomReserve = if (showMiniPlayer) GlassTokens.BarHeight + 6.dp else 0.dp,
                                )
                            }
                            3 -> Box(Modifier.fillMaxSize().statusBarsPadding()) {
                                PlaylistScreen(onOpenNeteasePlaylist = onOpenNeteasePlaylist)
                            }
                            else -> Box(Modifier.fillMaxSize().statusBarsPadding()) {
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
            // 聊天模式下底栏让位（否则输入行被 TabBar 盖住），但**迷你条要留下** ——
            // MAUI 那条规则是「聊天模式下迷你播放器显示在聊天界面输入框上方」
            // （`MainPage.xaml.cs:1310-1316`：主壳层那条隐藏、聊天页自己再放一条），本端只有一条，
            // 所以做法就是别把它跟着一起收起来 —— 否则聊天时看不见在放什么，也回不去播放页
            var miniIn by remember { mutableStateOf(false) }
            var barIn by remember { mutableStateOf(false) }
            LaunchedEffect(chromeVisible, showMiniPlayer) {
                miniIn = showMiniPlayer
                if (chromeVisible) {
                    delay(50)
                    barIn = true
                } else {
                    barIn = false
                }
            }
            // ── 横屏内嵌设置：盖在 pager 区域上，左侧导航栏保留（侧栏在它之后绘制，仍可点） ──
            if (inlineSettings) {
                // 先注册：SettingsScreen 自己的 BackHandler 后组合、优先处理子页返回
                BackHandler(enabled = inlineSettings) { onCloseInlineSettings() }
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        // 自己铺一层主题背景：否则设置会直接叠在发现页文案上（真机第一版就是「发现」和「设置」两层字）
                        .catClawBackground()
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

            AnimatedVisibility(
                // 全屏二级页（批量处理 / 歌曲详情等）打开时整条隐藏：迷你条 + 底栏都会让出屏幕
                visible = (chromeVisible || showMiniPlayer) && !libraryImmersive && fullScreenLayers.isEmpty(),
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
                    playState.currentSong?.let { song ->
                        if (showMiniPlayer) {
                            AnimatedVisibility(
                                visible = miniIn,
                                enter = slideInHorizontally(tween(320, easing = LinearOutSlowInEasing)) { it } +
                                    fadeIn(tween(140)),
                                exit = fadeOut(tween(100)),
                            ) {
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
                                    modifier = Modifier.fillMaxWidth(),
                                    onOpen = { scope.launch { pagerState.animateScrollToPage(PAGE_NOW_PLAYING) } },
                                    onToggle = { playingViewModel.toggle() },
                                    onPrevious = { playingViewModel.previous() },
                                    onNext = { playingViewModel.next() },
                                )
                            }
                        }
                    }
                    AnimatedVisibility(
                        // 横屏：导航已在左侧栏，底部不再画一遍（否则两套导航同时出现）
                        visible = barIn && !landscape,
                        enter = slideInHorizontally(
                            tween(320, delayMillis = 50, easing = LinearOutSlowInEasing),
                        ) { it } + fadeIn(tween(140, delayMillis = 50)),
                        exit = fadeOut(tween(100)),
                    ) {
                        BarGlass(state = backdrop, modifier = Modifier.fillMaxWidth(), glassOn = glassOn) {
                            Row(modifier = Modifier.fillMaxWidth().padding(horizontal = 4.dp)) {
                                TopTab.entries.forEach { tab ->
                                    TabCell(
                                        tab = tab,
                                        selected = pagerState.settledPage == tab.pageIndex,
                                        modifier = Modifier.weight(1f),
                                        onClick = {
                                            scope.launch { pagerState.animateScrollToPage(tab.pageIndex) }
                                        },
                                    )
                                }
                            }
                        }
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
            if (showQueue) {
                QueueScreen(viewModel = playingViewModel, onBack = { showQueue = false })
            }
            // 歌曲长按菜单：同理放在根层，面板才是真液态玻璃（Dialog 是另一个窗口，采不到背景）
            SongMenuHost()
            // 分享二选一：与长按菜单同一套根层 / 液态玻璃语言
            ShareOptionsHost()
            // 音效页：MAUI 从播放页 modal push 出去，这里同样盖满整屏（不占 pager 槽位）
            if (showSoundFx) {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .catClawBackground()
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
