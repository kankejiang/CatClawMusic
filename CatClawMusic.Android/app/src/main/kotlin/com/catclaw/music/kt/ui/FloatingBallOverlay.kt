package com.catclaw.music.kt.ui

import android.animation.ValueAnimator
import android.content.Context
import android.content.Intent
import android.graphics.PixelFormat
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowManager
import android.view.animation.DecelerateInterpolator
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.ComposeView
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import android.widget.FrameLayout
import androidx.compose.ui.platform.ViewCompositionStrategy
import com.catclaw.music.kt.MainActivity
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.lyrics.OverlayPermission
import dagger.hilt.EntryPoint
import dagger.hilt.InstallIn
import dagger.hilt.android.EntryPointAccessors
import dagger.hilt.components.SingletonComponent
import kotlin.math.abs
import kotlin.math.roundToInt

@EntryPoint
@InstallIn(SingletonComponent::class)
internal interface FloatingBallDeps {
    fun playerController(): PlayerController
}

/**
 * 全局悬浮球：由 SYSTEM_ALERT_WINDOW 承载，App 在前台/后台都保持同一颗。
 *
 * 画面复用 [EvaSticker]；手势/窗口移动走 WindowManager，保证拖动跟手。
 */
internal object FloatingBallOverlay {
    private const val MARGIN_DP = 10
    private const val TOUCH_SLOP_MS = 550L

    private var view: TouchHost? = null
    private var params: WindowManager.LayoutParams? = null
    private var windowManager: WindowManager? = null
    private var appContext: Context? = null
    private var snapAnimator: ValueAnimator? = null
    private val handler = Handler(Looper.getMainLooper())
    private var longPressRunnable: Runnable? = null
    private var player: PlayerController? = null
    private var lifecycleOwner: OverlayLifecycleOwner? = null

    private val idleFace = mutableStateOf(EvaState.IDLE_RIGHT)
    private val pressed = mutableStateOf(false)

    fun attach(context: Context) {
        appContext = context.applicationContext
        FloatingBallPreferences.attach(context)
    }

    /** 全局悬浮球：进入前台也保持显示，不再切换成另一颗应用内球。 */
    fun onAppForeground() {
        val context = appContext ?: return
        FloatingBallPreferences.attach(context)
        if (FloatingBallPreferences.enabled.value && OverlayPermission.granted(context)) {
            show(context)
        }
    }

    fun onAppBackground() {
        val context = appContext ?: return
        FloatingBallPreferences.attach(context)
        if (FloatingBallPreferences.enabled.value && OverlayPermission.granted(context)) {
            show(context)
        }
    }

    /** 设置开关或权限回执后调用；全局球常驻，只受开关和权限控制。 */
    fun refresh(context: Context) {
        val app = context.applicationContext
        appContext = app
        FloatingBallPreferences.attach(app)
        if (FloatingBallPreferences.enabled.value && OverlayPermission.granted(app)) {
            show(app)
        } else {
            hide()
        }
    }

    fun hide() {
        longPressRunnable?.let { handler.removeCallbacks(it) }
        longPressRunnable = null
        // 吸附动画进行中时目标位置已经先落盘；不要用动画中间帧覆盖它。
        val snapping = snapAnimator?.isRunning == true
        snapAnimator?.cancel()
        snapAnimator = null
        val current = view ?: return
        val currentParams = params
        if (currentParams != null && !snapping) {
            appContext?.let { savePosition(it, currentParams) }
        }
        runCatching { windowManager?.removeView(current) }
        lifecycleOwner?.destroy()
        lifecycleOwner = null
        view = null
        params = null
        pressed.value = false
        player = null
    }

    private fun show(context: Context) {
        if (view != null) return
        if (!OverlayPermission.granted(context)) return
        val app = context.applicationContext
        appContext = app
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        val density = app.resources.displayMetrics.density
        val size = (StickerSize.value * density).roundToInt()
        val margin = (MARGIN_DP * density).roundToInt()
        val screenW = app.resources.displayMetrics.widthPixels
        val screenH = app.resources.displayMetrics.heightPixels
        val maxX = (screenW - size - margin).coerceAtLeast(margin)
        val maxY = (screenH - size - margin).coerceAtLeast(margin)
        val saved = FloatingBallPreferences.systemPosition(app)
        val lp = WindowManager.LayoutParams(
            size,
            size,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
                WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL or
                WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            x = saved?.let { (margin + it.first * (maxX - margin)).roundToInt() } ?: maxX
            y = saved?.let { (margin + it.second * (maxY - margin)).roundToInt() }
                ?: (screenH * 0.68f).roundToInt().coerceIn(margin, maxY)
        }
        val image = TouchHost(app)
        player = runCatching {
            EntryPointAccessors.fromApplication(app, FloatingBallDeps::class.java).playerController()
        }.getOrNull()
        idleFace.value = if (ballOnLeft(lp, screenW)) EvaState.IDLE_LEFT else EvaState.IDLE_RIGHT
        attachTouch(image, lp, app, size, margin)
        val added = runCatching { wm.addView(image, lp) }.isSuccess
        if (!added) return
        windowManager = wm
        view = image
        params = lp
        val compose = ComposeView(app)
        image.addView(
            compose,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT,
            ),
        )
        val owner = OverlayLifecycleOwner().also { it.resume() }
        lifecycleOwner = owner
        attachComposeOwners(image, owner)
        compose.setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnDetachedFromWindow)
        compose.setContent {
            val playing = player?.state?.collectAsState()?.value?.isPlaying == true
            val face = if (playing) EvaState.MUSIC else idleFace.value
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                EvaSticker(
                    state = face,
                    size = StickerSize,
                    modifier = Modifier.graphicsLayer {
                        val scale = if (pressed.value) 0.90f else 1f
                        scaleX = scale
                        scaleY = scale
                    },
                )
            }
        }
        updateFace(lp, screenW)
    }

    private fun attachTouch(
        image: TouchHost,
        lp: WindowManager.LayoutParams,
        context: Context,
        size: Int,
        margin: Int,
    ) {
        val slop = ViewConfiguration.get(context).scaledTouchSlop
        var downRawX = 0f
        var downRawY = 0f
        var startX = 0
        var startY = 0
        var moved = false
        var longPressed = false
        var pressedNow = false
        fun cancelLongPress() {
            longPressRunnable?.let { handler.removeCallbacks(it) }
            longPressRunnable = null
        }
        image.touchHandler = { event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    downRawX = event.rawX
                    downRawY = event.rawY
                    startX = lp.x
                    startY = lp.y
                    moved = false
                    longPressed = false
                    pressedNow = true
                    pressed.value = true
                    cancelLongPress()
                    val runnable = Runnable {
                        if (pressedNow && !moved) {
                            longPressed = true
                            image.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                            FloatingVoiceOverlay.show(context)
                        }
                    }
                    longPressRunnable = runnable
                    handler.postDelayed(runnable, TOUCH_SLOP_MS)
                    true
                }

                MotionEvent.ACTION_MOVE -> {
                    val dx = event.rawX - downRawX
                    val dy = event.rawY - downRawY
                    if (!moved && (abs(dx) > slop || abs(dy) > slop)) {
                        moved = true
                        pressed.value = false
                        cancelLongPress()
                    }
                    if (moved && !longPressed) {
                        val metrics = context.resources.displayMetrics
                        lp.x = (startX + dx.roundToInt())
                            .coerceIn(margin, (metrics.widthPixels - size - margin).coerceAtLeast(margin))
                        lp.y = (startY + dy.roundToInt())
                            .coerceIn(margin, (metrics.heightPixels - size - margin).coerceAtLeast(margin))
                        runCatching { windowManager?.updateViewLayout(image, lp) }
                        updateFace(lp, metrics.widthPixels)
                    }
                    true
                }

                MotionEvent.ACTION_UP -> {
                    pressedNow = false
                    pressed.value = false
                    cancelLongPress()
                    if (!longPressed) {
                        if (moved) {
                            snapToEdge(image, lp, context, size, margin)
                        } else {
                            openChat(context)
                        }
                    }
                    longPressed = false
                    true
                }

                MotionEvent.ACTION_CANCEL -> {
                    pressedNow = false
                    pressed.value = false
                    cancelLongPress()
                    longPressed = false
                    true
                }

                else -> false
            }
        }
    }

    private fun snapToEdge(image: TouchHost, lp: WindowManager.LayoutParams, context: Context, size: Int, margin: Int) {
        val screenW = context.resources.displayMetrics.widthPixels
        val target = if (lp.x + size / 2 < screenW / 2) margin else (screenW - size - margin).coerceAtLeast(margin)
        val startX = lp.x
        // 先按吸附终点落盘，再把动画起点还原，避免动画从终点原地开始。
        lp.x = target
        savePosition(context, lp)
        lp.x = startX
        snapAnimator?.cancel()
        snapAnimator = ValueAnimator.ofInt(startX, target).apply {
            duration = 220
            interpolator = DecelerateInterpolator()
            addUpdateListener { animator ->
                lp.x = animator.animatedValue as Int
                runCatching { windowManager?.updateViewLayout(image, lp) }
                updateFace(lp, screenW)
            }
            start()
        }
    }

    private fun savePosition(context: Context, lp: WindowManager.LayoutParams) {
        val metrics = context.resources.displayMetrics
        val density = metrics.density
        val margin = (MARGIN_DP * density).roundToInt()
        val maxX = (metrics.widthPixels - lp.width - margin).coerceAtLeast(margin)
        val maxY = (metrics.heightPixels - lp.height - margin).coerceAtLeast(margin)
        val xRatio = if (maxX > margin) (lp.x - margin).toFloat() / (maxX - margin) else 0f
        val yRatio = if (maxY > margin) (lp.y - margin).toFloat() / (maxY - margin) else 0f
        FloatingBallPreferences.saveSystemPosition(context, xRatio, yRatio)
    }

    private fun updateFace(lp: WindowManager.LayoutParams, screenW: Int) {
        idleFace.value = if (ballOnLeft(lp, screenW)) EvaState.IDLE_LEFT else EvaState.IDLE_RIGHT
    }

    private fun ballOnLeft(lp: WindowManager.LayoutParams, screenW: Int): Boolean = lp.x + lp.width / 2 < screenW / 2

    private fun openChat(context: Context) {
        val intent = Intent(context, MainActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            putExtra(MainActivity.EXTRA_OPEN_CHAT, true)
        }
        runCatching { context.startActivity(intent) }
    }
}

/**
 * Compose 只负责画，不参与手势。手势必须在 WindowManager 层按 rawX/rawY 计算：
 * 窗口跟着手指移动后，Compose 的局部坐标会反向变化，不能拿它算拖动距离。
 *
 * 用 FrameLayout 包住 ComposeView：ComposeView 是 final，不能重写 dispatchTouchEvent；
 * 外层容器先拿到原始触摸并消费，Compose 就不会再截走拖动。
 */
private class TouchHost(context: Context) : FrameLayout(context) {
    var touchHandler: ((MotionEvent) -> Boolean)? = null

    override fun dispatchTouchEvent(ev: MotionEvent): Boolean =
        touchHandler?.invoke(ev) ?: super.dispatchTouchEvent(ev)
}

/**
 * ComposeView 在 WindowManager 里没有 Activity，必须手动挂 ViewTreeLifecycleOwner。
 * 该类在 lifecycle-runtime 的 AAR 里可见，但当前编译 classpath 不暴露它的 Kotlin 符号，
 * 用反射调用一次 set；失败时 Compose 会给出明确异常，便于定位。
 */
private fun attachComposeOwners(view: View, owner: OverlayLifecycleOwner) {
    runCatching {
        val cls = Class.forName("androidx.lifecycle.ViewTreeLifecycleOwner")
        cls.getMethod("set", View::class.java, androidx.lifecycle.LifecycleOwner::class.java)
            .invoke(null, view, owner)
    }
    runCatching {
        val cls = Class.forName("androidx.savedstate.ViewTreeSavedStateRegistryOwner")
        cls.getMethod("set", View::class.java, SavedStateRegistryOwner::class.java)
            .invoke(null, view, owner)
    }
}

private class OverlayLifecycleOwner : androidx.lifecycle.LifecycleOwner, SavedStateRegistryOwner {
    private val registry = androidx.lifecycle.LifecycleRegistry(this)
    private val savedController = SavedStateRegistryController.create(this)
    override val lifecycle: androidx.lifecycle.Lifecycle get() = registry
    override val savedStateRegistry: SavedStateRegistry get() = savedController.savedStateRegistry

    init {
        savedController.performAttach()
        savedController.performRestore(null)
    }

    fun resume() {
        registry.currentState = androidx.lifecycle.Lifecycle.State.RESUMED
    }

    fun destroy() {
        registry.currentState = androidx.lifecycle.Lifecycle.State.DESTROYED
    }
}
