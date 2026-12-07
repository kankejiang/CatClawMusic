package com.catclaw.music.kt.data.lyrics

import android.animation.Animator
import android.animation.AnimatorListenerAdapter
import android.animation.ValueAnimator
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.net.Uri
import android.provider.Settings
import android.text.TextUtils
import android.util.TypedValue
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import androidx.core.net.toUri
import com.catclaw.music.kt.core.lyrics.LyricPresentation
import com.catclaw.music.kt.core.lyrics.Lyrics
import com.catclaw.music.kt.core.lyrics.LyricsState
import com.catclaw.music.kt.core.playback.PlayerController
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.launch

/** 是否授予「显示在其他应用上层」 */
object OverlayPermission {
    fun granted(context: Context): Boolean = Settings.canDrawOverlays(context)

    fun requestIntent(context: Context): Intent =
        Intent(
            Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
            ("package:" + context.packageName).toUri(),
        ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
}

/**
 * 桌面歌词悬浮窗。窗口参数与交互对齐 C# `DesktopLyricService.cs`：
 * `TYPE_APPLICATION_OVERLAY` + `NOT_FOCUSABLE | NOT_TOUCH_MODAL | LAYOUT_NO_LIMITS`，
 * 宽 MATCH_PARENT / 高 WRAP_CONTENT，gravity = TOP|CENTER_HORIZONTAL，Y = 屏高 × 比例；
 * 正文 + 彩字两层 TextView 做逐字填充；纵向拖动改位置（存比例不存像素）；
 * 锁定后加 `NOT_TOUCHABLE` 让触摸穿透到下层。
 */
@Singleton
class DesktopLyricController @Inject constructor(
    @ApplicationContext private val context: Context,
    private val settings: DesktopLyricSettings,
    private val status: DesktopLyricStatus,
) {

    private val windowManager = context.getSystemService(Context.WINDOW_SERVICE) as WindowManager
    private val density = context.resources.displayMetrics.density

    private val container = LinearLayout(context).apply {
        orientation = LinearLayout.VERTICAL
        gravity = Gravity.CENTER_HORIZONTAL
        setPadding(dp(14), dp(6), dp(14), dp(6))
    }
    private val currentBase = TextView(context).apply {
        maxLines = SENTENCE_MAX_LINES
        ellipsize = TextUtils.TruncateAt.END
        gravity = Gravity.CENTER
        includeFontPadding = false
        typeface = Typeface.DEFAULT_BOLD
    }
    private val currentFill = KaraokeTextView(context).apply {
        maxLines = SENTENCE_MAX_LINES
        ellipsize = TextUtils.TruncateAt.END
        gravity = Gravity.CENTER
        includeFontPadding = false
        typeface = Typeface.DEFAULT_BOLD
        setTextColor(Color.TRANSPARENT)
    }
    private val currentFrame = FrameLayout(context).apply {
        addView(
            currentBase,
            FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.WRAP_CONTENT),
        )
        addView(
            currentFill,
            FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.WRAP_CONTENT),
        )
    }
    private val nextLine = TextView(context).apply {
        maxLines = SENTENCE_MAX_LINES
        ellipsize = TextUtils.TruncateAt.END
        gravity = Gravity.CENTER
        includeFontPadding = false
        typeface = Typeface.DEFAULT_BOLD
        visibility = View.GONE
    }
    /**
     * 单句：只有 currentFrame。
     * 双句：currentFrame + 下一句；下一句只作预告，不参与逐字填充。
     * 长句仍在各自句内换行，所以不是“一共两行”，而是“最多两句，每句最多两行”。
     */
    private val lyricBlock = LinearLayout(context).apply {
        orientation = LinearLayout.VERTICAL
        gravity = Gravity.CENTER_HORIZONTAL
        addView(
            currentFrame,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT),
        )
        addView(
            nextLine,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(2)
            },
        )
    }
    /** 歌词裁剪区：换句时旧块与新块在这里一上一下滚动，超出部分被裁掉。 */
    private val lyricArea = FrameLayout(context).apply {
        clipChildren = true
        addView(
            lyricBlock,
            FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.WRAP_CONTENT),
        )
    }

    /**
     * 锁定按钮，照 MAUI `DesktopLyricService`：14sp、歌词下方居中、锁定后隐藏。
     * MAUI 没给它设色（跟着系统默认走，深底上会看不见），这里跟歌词同色同阴影。
     */
    private val lockButton = TextView(context).apply {
        text = LOCK_GLYPH
        setTextColor(Color.WHITE)
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
        setPadding(0, 0, 0, 0)
        gravity = Gravity.CENTER
        includeFontPadding = false
        visibility = View.INVISIBLE
    }

    private var params: WindowManager.LayoutParams? = null
    private var attached = false

    /** 窗口被系统静默拒绝时的回调（宿主用它把持久化的"开"回滚掉） */
    var onAttachRejected: (() -> Unit)? = null

    private val _visible = MutableStateFlow(false)
    val visible: StateFlow<Boolean> = _visible.asStateFlow()

    private var currentText = ""
    private var nextText = ""
    private var scrollAnimator: ValueAnimator? = null
    private var scrollSnapshot: ImageView? = null
    private var dragStartY = 0f
    private var dragStartParamsY = 0

    fun show(): Boolean {
        if (attached) return true
        if (!OverlayPermission.granted(context)) return false

        val screenHeight = context.resources.displayMetrics.heightPixels
        // 旧版本把低于 10% 的位置读成 10%；升级后第一次显示迁回状态栏下方。
        if (settings.consumeLegacyTopClampMigration()) {
            settings.savePosYRatio(topLimit().toFloat() / screenHeight, screenHeight)
        }
        params = WindowManager.LayoutParams(
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.WRAP_CONTENT,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
                WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL or
                WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS or
                WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
            PixelFormat.RGBA_8888,
        ).apply {
            gravity = Gravity.TOP or Gravity.CENTER_HORIZONTAL
            if (android.os.Build.VERSION.SDK_INT >= 28) {
                layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
            }
            // 恢复上次保存的绝对比例，不再用 topLimit 二次夹紧；否则拖到顶部后每次重启都会
            // 被状态栏高度顶下去一段。拖动时仍由 dragListener 限制在状态栏下方。
            y = (screenHeight * settings.posYRatio.value)
                .roundToInt()
                .coerceIn(0, bottomLimit())
        }

        container.removeAllViews()
        container.addView(
            lyricArea,
            LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT,
            ),
        )
        container.addView(
            lockButton,
            LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT,
            ).apply {
                topMargin = dp(4)
                gravity = Gravity.CENTER_HORIZONTAL
            },
        )
        lockButton.setOnClickListener { settings.setLocked(!settings.locked.value) }
        applyTextStyle()
        container.setOnTouchListener(dragListener)
        applyLock(settings.locked.value)

        // 锁定状态下视图不接收事件，锁定按钮也就点不动——与 C# 一致：先解锁再点
        runCatching { windowManager.addView(container, params) }.onFailure { return false }
        attached = true
        _visible.value = true
        status.setAttached(true)
        // addView 不抛 **不等于** 窗口真挂上了：Android 14+/MIUI 的悬浮窗授权是限时的，
        // `cmd appops get` 的 mode 仍然是 allow、`Settings.canDrawOverlays()` 也返回 true，
        // 系统却只在展示阶段静默拒绝 —— 真机上量到的就是"标签显示开、屏幕上什么都没有"。
        // 所以挂上之后回到 UI 线程验一次 window token，没挂上就通知宿主回滚。
        container.post {
            if (!attached) return@post
            if (!container.isAttachedToWindow || container.windowToken == null) {
                status.setAttached(false)
                runCatching { onAttachRejected?.invoke() }
            }
        }
        settings.onPosYChanged = { y -> moveVertical(y) }
        settings.onLockChanged = { locked -> applyLock(locked) }
        settings.onStyleChanged = { refreshStyle() }
        return true
    }

    fun hide() {
        if (!attached) return
        runCatching { windowManager.removeViewImmediate(container) }
        attached = false
        clearScroll()
        _visible.value = false
        status.setAttached(false)
        settings.onPosYChanged = null
        settings.onLockChanged = null
        settings.onStyleChanged = null
    }

    /** 设置页改动字号/配色后立刻重绘，不必重建窗口 */
    fun refreshStyle() {
        if (!attached) return
        applyTextStyle()
    }

    /** 用当前行 + 填充进度刷新；空行时保留上一行不闪空 */
    fun update(presentation: LyricPresentation?) {
        val current = presentation?.line?.text?.takeIf { it.isNotBlank() } ?: return
        val next = if (settings.doubleLine.value) {
            presentation.nextLine?.text?.takeIf { it.isNotBlank() }
        } else {
            null
        }
        applyLyricText(current, next)
        currentFill.fillProgress = presentation.fillProgress.toFloat().coerceIn(0f, 1f)
    }

    /** 当前句变化时旧块向上退出、新块从下方进入，节奏对齐全屏歌词的 380ms EaseInOutCubic。 */
    private fun applyLyricText(current: String, next: String?) {
        val currentChanged = currentText != current
        val nextChanged = nextText != next.orEmpty()
        if (!currentChanged && !nextChanged) {
            updateNextVisibility()
            return
        }
        val animate = currentChanged && currentText.isNotBlank() && attached && lyricArea.isAttachedToWindow
        clearScroll()
        val snapshot = if (animate) snapshotLyricBlock() else null
        val scrollDistance = currentFrame.height
            .takeIf { it > 0 }
            ?: (currentBase.lineHeight * SENTENCE_MAX_LINES).takeIf { it > 0 }
            ?: (currentBase.textSize * 1.4f).toInt()
        currentText = current
        nextText = next.orEmpty()
        currentBase.text = current
        currentFill.text = current
        nextLine.text = nextText
        updateNextVisibility()
        if (animate && snapshot != null && scrollDistance > 0) {
            scrollSnapshot = snapshot
            lyricArea.addView(
                snapshot,
                FrameLayout.LayoutParams(
                    FrameLayout.LayoutParams.MATCH_PARENT,
                    FrameLayout.LayoutParams.WRAP_CONTENT,
                ),
            )
            lyricBlock.translationY = scrollDistance.toFloat()
            lyricBlock.setLayerType(View.LAYER_TYPE_HARDWARE, null)
            startScroll(snapshot, scrollDistance)
        } else {
            lyricBlock.translationY = 0f
        }
    }

    /**
     * 只截当前句，不截下一句。
     * 旧块如果连下一句一起截，滚动时旧“下一句”和新“当前句”是同一句，会重叠成拖影。
     */
    private fun snapshotLyricBlock(): ImageView? {
        val w = currentFrame.width
        val h = currentFrame.height
        if (w <= 0 || h <= 0) return null
        val bitmap = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        currentFrame.draw(Canvas(bitmap))
        return ImageView(context).apply {
            setImageBitmap(bitmap)
            scaleType = ImageView.ScaleType.FIT_XY
            setLayerType(View.LAYER_TYPE_HARDWARE, null)
        }
    }

    private fun startScroll(snapshot: ImageView, distance: Int) {
        val animator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 380L
            interpolator = PathInterpolator(0.65f, 0f, 0.35f, 1f)
            addUpdateListener {
                val fraction = it.animatedValue as Float
                snapshot.translationY = -distance * fraction
                lyricBlock.translationY = distance * (1f - fraction)
            }
            addListener(object : AnimatorListenerAdapter() {
                override fun onAnimationEnd(animation: Animator) {
                    if (scrollAnimator === animation) finishScroll()
                }
            })
        }
        scrollAnimator = animator
        animator.start()
    }

    private fun finishScroll() {
        scrollAnimator = null
        scrollSnapshot?.let { lyricArea.removeView(it) }
        scrollSnapshot = null
        lyricBlock.translationY = 0f
        lyricBlock.alpha = 1f
        lyricBlock.setLayerType(View.LAYER_TYPE_NONE, null)
    }

    private fun clearScroll() {
        scrollAnimator?.cancel()
        scrollAnimator = null
        scrollSnapshot?.let { lyricArea.removeView(it) }
        scrollSnapshot = null
        lyricBlock.translationY = 0f
        lyricBlock.alpha = 1f
        lyricBlock.setLayerType(View.LAYER_TYPE_NONE, null)
    }

    private fun updateNextVisibility() {
        nextLine.visibility = if (settings.doubleLine.value && nextText.isNotBlank()) {
            View.VISIBLE
        } else {
            View.GONE
        }
    }

    fun updateFor(lyrics: Lyrics?, positionMs: Long) {
        update(LyricsState.present(lyrics, positionMs))
    }

    private fun moveVertical(y: Int) {
        val p = params ?: return
        p.y = y
        if (attached) runCatching { windowManager.updateViewLayout(container, p) }
    }

    private val dragListener = View.OnTouchListener { _, event ->
        val p = params ?: return@OnTouchListener false
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                dragStartY = event.rawY
                dragStartParamsY = p.y
                true
            }
            MotionEvent.ACTION_MOVE -> {
                val next = (dragStartParamsY + (event.rawY - dragStartY)).roundToInt()
                moveVertical(next.coerceIn(topLimit(), bottomLimit()))
                true
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                settings.savePosYRatio(
                    ratio = p.y.toFloat() / context.resources.displayMetrics.heightPixels,
                    screenHeightPx = context.resources.displayMetrics.heightPixels,
                )
                true
            }
            else -> false
        }
    }

    private fun applyLock(locked: Boolean) {
        // 锁定时窗口不吃触摸，按钮留着也点不动 —— 与 MAUI 一样直接藏掉
        lockButton.visibility = if (locked) View.GONE else View.VISIBLE
        val p = params ?: return
        p.flags = if (locked) {
            p.flags or WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
        } else {
            p.flags and WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE.inv()
        }
        if (attached) runCatching { windowManager.updateViewLayout(container, p) }
    }

    private fun applyTextStyle() {
        val bold = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
        listOf(currentBase, currentFill, nextLine).forEach {
            it.setTextSize(TypedValue.COMPLEX_UNIT_SP, settings.fontSizeSp.value)
            it.typeface = bold
            it.paint.isFakeBoldText = true
            it.maxLines = SENTENCE_MAX_LINES
            it.ellipsize = TextUtils.TruncateAt.END
            it.requestLayout()
        }
        currentBase.setTextColor(settings.textColor.value)
        // 填充层用 Layout 逐行裁切，正文本身保持透明，避免同一句的两行同时着色。
        currentFill.setTextColor(Color.TRANSPARENT)
        currentFill.fillColor = settings.highlightColor.value
        nextLine.setTextColor(settings.textColor.value)
        updateNextVisibility()
        // 按钮跟着正文色走：写死的白色在浅色壁纸上等于隐形（MAUI 就是没设色才发虚）
        lockButton.setTextColor(settings.textColor.value)
    }

    private fun systemDimen(name: String, fallbackDp: Int): Int {
        val id = context.resources.getIdentifier(name, "dimen", "android")
        return if (id > 0) context.resources.getDimensionPixelSize(id) else dp(fallbackDp)
    }

    /** 窗口顶边最小 Y：状态栏正下方，允许把歌词拖到状态栏下面而不是卡在 10% 屏高处。 */
    private fun topLimit(): Int = systemDimen("status_bar_height", 24) + dp(2)

    /** 窗口底边最大 Y：不让歌词整行拖出屏幕。 */
    private fun bottomLimit(): Int {
        val screenHeight = context.resources.displayMetrics.heightPixels
        val navHeight = systemDimen("navigation_bar_height", 48)
        return (screenHeight - navHeight - container.height).coerceAtLeast(topLimit())
    }

    private fun dp(value: Int): Int = (value * density).roundToInt()

    private companion object {
        /** 锁定按钮的字形，与 MAUI 桌面歌词同款 */
        const val LOCK_GLYPH = "🔒"
        /** 每一句最多两行，长句在句内换行；双句模式总高度可达四行。 */
        const val SENTENCE_MAX_LINES = 2
    }
}

/**
 * 把播放状态推给悬浮窗：切歌时读歌词，播放中按进度刷填充。
 * 由前台服务启动，因此 App 退到后台 / 锁屏继续播放时桌面歌词仍然更新。
 */
@Singleton
@OptIn(ExperimentalCoroutinesApi::class)
class DesktopLyricHost @Inject constructor(
    private val controller: DesktopLyricController,
    private val settings: DesktopLyricSettings,
    private val player: PlayerController,
    private val reader: LyricsReader,
) {
    private var job: Job? = null
    private var loadedSongId: Int? = null
    private var loadedLyrics: Lyrics? = null

    fun start(scope: CoroutineScope) {
        if (job?.isActive == true) return
        job = scope.launch(Dispatchers.Main.immediate) {
            // 窗口被系统静默拒绝时，把持久化的"开"回滚掉 —— 否则标签会一直撒谎
            controller.onAttachRejected = { settings.setEnabled(false) }
            launch {
                settings.enabled.collect { enabled ->
                    if (enabled) {
                        // show() 会因悬浮窗权限失效而返回 false（Android 14+ 与 MIUI 的授权是限时的，
                        // 过期后 canDrawOverlays 变 false）。不接住这个 false 的话，
                        // 持久化的"开"会一直挂在设置上，界面显示「桌面歌词：开」而屏幕上什么都没有。
                        if (!controller.show()) settings.setEnabled(false)
                    } else {
                        controller.hide()
                    }
                }
            }
            launch {
                player.state.collect { state ->
                    val song = state.currentSong
                    if (song != null && song.id != loadedSongId) {
                        loadedSongId = song.id
                        loadedLyrics = runCatching { reader.loadFor(song) }.getOrNull()
                    }
                    if (song == null) {
                        loadedSongId = null
                        loadedLyrics = null
                    }
                }
            }
            launch {
                controller.visible
                    .flatMapLatest { visible -> player.positionMsFlow(if (visible) 16L else 250L) }
                    .collect { position ->
                        if (controller.visible.value) {
                            controller.updateFor(loadedLyrics, position)
                        }
                    }
            }
        }
    }

    fun stop() {
        job?.cancel()
        job = null
        controller.hide()
    }
}
