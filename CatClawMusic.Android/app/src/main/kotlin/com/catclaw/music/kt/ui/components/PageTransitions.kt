package com.catclaw.music.kt.ui.components

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.Easing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.hideFromAccessibility
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.catclaw.music.kt.ui.theme.CatClawPageBackground

/**
 * 二级页面统一转场（方案 A：统一推入）。
 *
 * 全 app 只有这一套时长/缓动，改节奏只改这里：
 *  - 推入：340ms；退出：300ms；底部覆盖层：330ms / 270ms；工具模态：260ms / 220ms
 *  - 二级页从右侧整页推入（100% → 0），下层同步左移 16% 并压暗 12%
 *  - 系统「动画时长缩放 / 移除动画」为 0 时，Compose 的 Animatable 会直接到终态
 */
internal object PageTransitionSpec {
    /** 标准减速曲线：起手快、落位稳 */
    val Standard: Easing = CubicBezierEasing(0.22f, 0.8f, 0.24f, 1f)

    /** 退出用：先慢后快，滑走时更干脆 */
    val Exit: Easing = CubicBezierEasing(0.4f, 0f, 0.7f, 0.3f)

    /** 覆盖层弹起：带一点点回弹 */
    val SheetIn: Easing = CubicBezierEasing(0.2f, 1.02f, 0.26f, 1f)

    const val PushEnterMs = 340
    const val PushExitMs = 300
    const val SheetEnterMs = 330
    const val SheetExitMs = 270
    const val ModalEnterMs = 260
    const val ModalExitMs = 220

    /** 下层页左移占屏宽比例 */
    const val ParallaxFraction = 0.16f

    /** 下层页压暗程度 */
    const val ScrimAlpha = 0.12f
}


/** 覆盖层的空白区域吞掉点击，避免点到下层被遮住的按钮 */
private fun Modifier.blockClicks(): Modifier =
    this.pointerInput(Unit) { detectTapGestures { } }

/**
 * 二级页栈的一层。
 *
 * 注意：`visible = false` 只是开始退场，退场动画期间这一层的内容仍会保持组合
 * （调用方需要把「上一次非空的状态」通过 [rememberLastNonNull] 保留下来，否则退场会画成空白）。
 */
class SecondaryLayer(
    val key: String,
    val visible: Boolean,
    /**
     * 这一层内容是否要外壳替它让状态栏：null = 跟随栈的 [SecondaryPageStack.contentInsetTop]。
     * 像 [SongDetailScreen] 这种自己接了 statusBarsPadding 的页面要显式传 false，避免叠两层。
     */
    val contentInsetTop: Boolean? = null,
    val content: @Composable () -> Unit,
)

/**
 * 一个页面内的整页栈：底层内容 + 若干推入层。
 *
 * 之前各页面都是 `if (x != null) { Screen(); return }` 的瞬间切换，现在改成：
 * ```
 * SecondaryPageStack(
 *     layers = listOf(
 *         SecondaryLayer("song", visible = songId != null) { ... },
 *     ),
 *     base = { 原来的主内容 },
 * )
 * ```
 * 这样底层不会被移出组合：横滑视差、返回时状态保留、也才有"推入"的方向感。
 */
@Composable
fun SecondaryPageStack(
    modifier: Modifier = Modifier,
    layers: List<SecondaryLayer>,
    /**
     * 内容是否自动让出状态栏高度。
     *
     * 全屏适配的约定：**背景永远铺满整屏（含状态栏/手势条）**，内容从状态栏下面开始。
     * 页面自己没接 statusBarsPadding 的，就传 true；已经自己处理过的传 false（默认）。
     */
    contentInsetTop: Boolean = false,
    base: @Composable () -> Unit,
) {
    val screenWidthPx = with(LocalDensity.current) {
        LocalConfiguration.current.screenWidthDp.dp.toPx()
    }
    val anyVisible = layers.any { it.visible }
    val baseShift = remember { Animatable(if (anyVisible) 1f else 0f) }
    LaunchedEffect(anyVisible) {
        baseShift.animateTo(
            targetValue = if (anyVisible) 1f else 0f,
            animationSpec = tween(
                durationMillis = if (anyVisible) {
                    PageTransitionSpec.PushEnterMs
                } else {
                    PageTransitionSpec.PushExitMs
                },
                easing = if (anyVisible) PageTransitionSpec.Standard else PageTransitionSpec.Exit,
            ),
        )
    }

    Box(modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .graphicsLayer {
                    translationX = -screenWidthPx * PageTransitionSpec.ParallaxFraction * baseShift.value
                }
                .semantics { if (anyVisible) hideFromAccessibility() }
                .then(if (contentInsetTop) Modifier.statusBarsPadding() else Modifier),
        ) { base() }
        // 底层压暗（画在底层之上、所有推入层之下）。
        // 只在真的有一层打开时才组合：scrim 自带吞点击，常驻会把整页点击全挡住
        if (anyVisible) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .graphicsLayer { alpha = PageTransitionSpec.ScrimAlpha * baseShift.value }
                    .background(Color.Black)
                    .blockClicks(),
            )
        }
        val topVisibleIndex = layers.indexOfLast { it.visible }
        layers.forEachIndexed { index, layer ->
            val covered = layers.drop(index + 1).any { it.visible }
            PushLayer(
                visible = layer.visible,
                covered = covered,
                isTop = index == topVisibleIndex,
                contentInsetTop = layer.contentInsetTop ?: contentInsetTop,
                screenWidthPx = screenWidthPx,
            ) { layer.content() }
        }
    }
}

@Composable
private fun PushLayer(
    visible: Boolean,
    covered: Boolean,
    isTop: Boolean,
    contentInsetTop: Boolean,
    screenWidthPx: Float,
    content: @Composable () -> Unit,
) {
    var keepAlive by remember { mutableStateOf(visible) }
    val progress = remember { Animatable(if (visible) 1f else 0f) }
    val coverProgress = remember { Animatable(if (covered) 1f else 0f) }
    LaunchedEffect(visible) {
        if (visible) {
            keepAlive = true
            progress.animateTo(
                targetValue = 1f,
                animationSpec = tween(PageTransitionSpec.PushEnterMs, easing = PageTransitionSpec.Standard),
            )
        } else {
            progress.animateTo(
                targetValue = 0f,
                animationSpec = tween(PageTransitionSpec.PushExitMs, easing = PageTransitionSpec.Exit),
            )
            keepAlive = false
        }
    }
    LaunchedEffect(covered) {
        coverProgress.animateTo(
            targetValue = if (covered) 1f else 0f,
            animationSpec = tween(PageTransitionSpec.PushEnterMs, easing = PageTransitionSpec.Standard),
        )
    }
    if (visible || keepAlive) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .blockClicks()
                .graphicsLayer {
                    translationX = (1f - progress.value) * screenWidthPx -
                        coverProgress.value * screenWidthPx * PageTransitionSpec.ParallaxFraction
                },
        ) {
            // 统一背景（主题底 + 雾面动态）：所有推入层自动继承，新页面不用再写背景。
            // 背景铺满整屏（含状态栏），内容按需让出状态栏 → 全面屏适配统一在这里做。
            CatClawPageBackground(isActive = isTop && !covered)
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .then(if (contentInsetTop) Modifier.statusBarsPadding() else Modifier),
            ) { content() }
            // 被更上层盖住时自己也压暗，形成两层景深
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .graphicsLayer { alpha = PageTransitionSpec.ScrimAlpha * coverProgress.value }
                    .background(Color.Black),
            )
        }
    }
}

/**
 * 单层整页覆盖（横屏内嵌设置等）：从右侧推入 / 推出，语义与 [SecondaryPageStack] 的一层一致。
 */
@Composable
fun PushPage(
    visible: Boolean,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    val screenWidthPx = with(LocalDensity.current) {
        LocalConfiguration.current.screenWidthDp.dp.toPx()
    }
    var keepAlive by remember { mutableStateOf(visible) }
    val progress = remember { Animatable(if (visible) 1f else 0f) }
    LaunchedEffect(visible) {
        if (visible) {
            keepAlive = true
            progress.animateTo(
                targetValue = 1f,
                animationSpec = tween(PageTransitionSpec.PushEnterMs, easing = PageTransitionSpec.Standard),
            )
        } else {
            progress.animateTo(
                targetValue = 0f,
                animationSpec = tween(PageTransitionSpec.PushExitMs, easing = PageTransitionSpec.Exit),
            )
            keepAlive = false
        }
    }
    if (visible || keepAlive) {
        Box(
            modifier = modifier
                .fillMaxSize()
                .blockClicks()
                .graphicsLayer { translationX = (1f - progress.value) * screenWidthPx },
        ) {
            CatClawPageBackground(isActive = visible)
            content()
        }
    }
}

/**
 * 底部覆盖层（播放队列 / 音效 / AI 助手）：整页从底部滑上来 + 后面压暗。
 */
@Composable
fun SlideUpPage(
    visible: Boolean,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    val screenHeightPx = with(LocalDensity.current) {
        LocalConfiguration.current.screenHeightDp.dp.toPx()
    }
    var keepAlive by remember { mutableStateOf(visible) }
    val progress = remember { Animatable(if (visible) 1f else 0f) }
    LaunchedEffect(visible) {
        if (visible) {
            keepAlive = true
            progress.animateTo(
                targetValue = 1f,
                animationSpec = tween(PageTransitionSpec.SheetEnterMs, easing = PageTransitionSpec.SheetIn),
            )
        } else {
            progress.animateTo(
                targetValue = 0f,
                animationSpec = tween(PageTransitionSpec.SheetExitMs, easing = PageTransitionSpec.Exit),
            )
            keepAlive = false
        }
    }
    if (visible || keepAlive) {
        Box(modifier.fillMaxSize()) {
            CatClawPageBackground(isActive = visible)
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .graphicsLayer { alpha = 0.55f * progress.value }
                    .background(Color.Black)
                    .blockClicks(),
            )
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .blockClicks()
                    .graphicsLayer { translationY = (1f - progress.value) * screenHeightPx },
            ) { content() }
        }
    }
}

/**
 * 工具型模态页（歌词匹配 / 元数据编辑）：淡入 + 上浮 26dp + 轻微放大收束，方向感弱、层级浅。
 */
@Composable
fun FadeUpPage(
    visible: Boolean,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    val risePx = with(LocalDensity.current) { 26.dp.toPx() }
    var keepAlive by remember { mutableStateOf(visible) }
    val progress = remember { Animatable(if (visible) 1f else 0f) }
    LaunchedEffect(visible) {
        if (visible) {
            keepAlive = true
            progress.animateTo(
                targetValue = 1f,
                animationSpec = tween(PageTransitionSpec.ModalEnterMs, easing = PageTransitionSpec.Standard),
            )
        } else {
            progress.animateTo(
                targetValue = 0f,
                animationSpec = tween(PageTransitionSpec.ModalExitMs, easing = PageTransitionSpec.Exit),
            )
            keepAlive = false
        }
    }
    if (visible || keepAlive) {
        Box(
            modifier = modifier
                .fillMaxSize()
                .blockClicks()
                .graphicsLayer {
                    val p = progress.value
                    alpha = p
                    translationY = (1f - p) * risePx
                    scaleX = 0.985f + 0.015f * p
                    scaleY = 0.985f + 0.015f * p
                },
        ) {
            CatClawPageBackground(isActive = visible)
            content()
        }
    }
}

/**
 * 退出动画期间还要显示内容时，用这个把「上一次非空的参数」留住。
 *
 * 例：`val shownSongId = rememberLastNonNull(songDetailId)`，
 * 层 `visible = songDetailId != null`，内容用 `shownSongId`。
 */
@Composable
fun <T : Any> rememberLastNonNull(value: T?): T? {
    val holder = remember { arrayOfNulls<Any>(1) }
    if (value != null) holder[0] = value
    @Suppress("UNCHECKED_CAST")
    return value ?: holder[0] as T?
}
