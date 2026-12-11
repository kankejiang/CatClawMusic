package com.catclaw.music.kt.ui.theme

import android.graphics.Bitmap
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.ui.player.rememberCover
import com.catclaw.music.kt.core.theme.CoverFlowProcessor
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 全 app 页面外观的统一调度层（背景 + 雾面动态的唯一来源）。
 *
 * 以前每个新页面都要自己写 `catClawBackground()`，雾面动态背景更是只在 TabsHost 里建了一个实例，
 * 结果二级页 / 设置页全是纯色渐变底、跟主页不像一个 app；而且每个页面各建一份雾面实例，
 * 发版后又会「先闪纯色再变雾面」。
 *
 * 现在的约定：
 * 1. [CatClawRoot] 根部包一层 [ProvidePageBackdrop]：主题调色板、自定义背景图、当前播放封面、
 *    雾面动态参数都只在这里解析一次，通过 CompositionLocal 下发；
 * 2. 所有整页 / 二级页 / 覆盖层统一用 [CatClawPageBackground]（或 [CatClawPage]）铺背景，
 *    新页面不需要再写任何背景代码，自然继承雾面动态背景；
 * 3. 转场动画统一走 `ui/components/PageTransitions.kt`（SecondaryPageStack / SlideUpPage /
 *    FadeUpPage / PushPage），新页面同样不需要自己写动画。
 *
 * 一句话：**新页面 = 背景用 CatClawPage，转场用 PageTransitions，别自己造轮子。**
 */
class PageBackdropState(
    val isPlaying: Boolean,
    val coverAura: Bitmap?,
    val tint: Color,
    val isDark: Boolean,
    val coverSource: CoverFlowProcessor.CoverSource?,
    val accentArgb: Int,
)

val LocalPageBackdrop = staticCompositionLocalOf<PageBackdropState?> { null }

/** 只读播放状态的轻量 VM：避免在根部再建一个 PlayingViewModel（那个会重复 controller.start() 等副作用） */
@HiltViewModel
class PageBackdropViewModel @Inject constructor(
    private val controller: PlayerController,
) : ViewModel() {
    val state = controller.state
}

/**
 * 在 [com.catclaw.music.kt.ui.CatClawRoot] 根部调用一次：
 * 解析外观 / 封面 / 雾面参数，并把调色板与自定义背景一起下发。
 * 页面自己再调 [CatClawPageBackground] 就能拿到完全一致的背景。
 */
@Composable
fun ProvidePageBackdrop(content: @Composable () -> Unit) {
    val themeViewModel: ThemeViewModel = hiltViewModel()
    val mode by themeViewModel.mode.collectAsStateWithLifecycle()
    val appearance = themeViewModel.appearance
    val customBg by themeViewModel.customBackground.collectAsStateWithLifecycle()
    val systemDark = isSystemInDarkTheme()
    val palette = remember(mode, systemDark) {
        AppearancePalette.resolve(mode, systemDark, appearance)
    }
    val backdropViewModel: PageBackdropViewModel = hiltViewModel()
    val playState by backdropViewModel.state.collectAsStateWithLifecycle()
    val coverAura = rememberCover(
        coverArtPath = playState.currentSong?.coverArtPath,
        audioPath = playState.currentSong?.filePath,
        maxPx = 256,
        songId = playState.currentSong?.id ?: 0,
    )
    val coverFlowSource by androidx.compose.runtime.produceState<CoverFlowProcessor.CoverSource?>(
        null,
        coverAura,
    ) {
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
    val tint = rememberArtworkTint(coverAura)
    val state = remember(
        playState.isPlaying,
        coverAura,
        tint,
        palette,
        coverFlowSource,
    ) {
        PageBackdropState(
            isPlaying = playState.isPlaying,
            coverAura = coverAura,
            tint = tint,
            isDark = !isLightPalette(palette),
            coverSource = coverFlowSource,
            accentArgb = tint.toArgb() and 0xFFFFFF,
        )
    }
    CompositionLocalProvider(
        LocalCatClawPalette provides palette,
        LocalCustomBackground provides customBg,
        LocalPageBackdrop provides state,
    ) {
        content()
    }
}

/**
 * 统一页面背景：主题渐变 / 自定义图 + 雾面动态。
 *
 * - 所有整页、二级页、覆盖层都用它铺底（新页面不用写背景代码）；
 * - [isActive] 只给**当前可见的最上层**传 true，被盖住的页面自动冻结雾面动画（省 GPU）；
 * - 暂停时也保持动态（用户要求所有页签都有全局雾面动态背景），不再跟随播放状态冻结；
 * - 外层没有 [ProvidePageBackdrop] 时退回纯主题渐变，不会崩、也不会黑屏。
 */
@Composable
fun CatClawPageBackground(
    modifier: Modifier = Modifier,
    isActive: Boolean = true,
) {
    val backdrop = LocalPageBackdrop.current
    Box(modifier.fillMaxSize().catClawBackground()) {
        if (backdrop != null) {
            FrostedFlowBackground(
                isActive = isActive,
                isScrolling = false,
                tint = backdrop.tint,
                modifier = Modifier.fillMaxSize(),
                isDark = backdrop.isDark,
                coverSource = backdrop.coverSource,
                accentArgb = backdrop.accentArgb,
            )
        }
    }
}

/**
 * 整页统一外壳 = 背景 + 内容。新页面推荐直接：
 * ```
 * CatClawPage { 你的页面内容 }
 * ```
 * 需要转场时再套 `SecondaryPageStack` / `PushPage` 等（它们内部已经调用本组件铺底）。
 */
@Composable
fun CatClawPage(
    modifier: Modifier = Modifier,
    isActive: Boolean = true,
    content: @Composable () -> Unit,
) {
    Box(modifier.fillMaxSize()) {
        CatClawPageBackground(isActive = isActive)
        content()
    }
}
