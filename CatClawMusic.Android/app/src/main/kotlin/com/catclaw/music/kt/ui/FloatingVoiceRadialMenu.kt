package com.catclaw.music.kt.ui

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.AnimatedImageDrawable
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.View
import android.view.inputmethod.InputMethodManager
import android.view.WindowManager
import android.view.animation.DecelerateInterpolator
import android.view.animation.OvershootInterpolator
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import android.text.InputType
import com.catclaw.music.kt.R
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.roundToInt
import kotlin.math.sin

/** 长按语音时半圆菜单里的七个动作，顺序就是菜单从正上到正下的顺序。 */
internal enum class RadialAction(val label: String, val glyph: String) {
    CANCEL("取消", "×"),
    EDIT("编辑", "✎"),
    PREVIOUS("上一首", "⏮"),
    PLAY_PAUSE("播放/暂停", "▶"),
    NEXT("下一曲", "⏭"),
    FAVORITE("收藏", "♥"),
    RECOGNIZE("识曲", "识"),
}

/**
 * 长按悬浮球时的半圆菜单；只负责画，不接收触摸。
 *
 * 触摸仍由小球窗口处理：手指从球滑到菜单时，小球窗口继续收到 MOVE/UP，
 * 这里只根据坐标更新高亮，避免再开一个会抢焦点的全屏输入窗口。
 */
internal object FloatingVoiceRadialMenu {
    private const val RADIUS_DP = 150f
    private const val ITEM_W_DP = 68f
    private const val DISC_DP = 48f
    private const val LABEL_GAP_DP = 6f
    private const val HIT_DP = 56f

    private var root: FrameLayout? = null
    private var windowManager: WindowManager? = null
    private var params: WindowManager.LayoutParams? = null
    private var centerX = 0f
    private var centerY = 0f
    private var density = 1f
    private var sideLeft = false
    private var selected: RadialAction? = null
    private val itemViews = linkedMapOf<RadialAction, ItemView>()
    private var transcript: TextView? = null
    private var playIcon: TextView? = null
    private var coreView: ImageView? = null
    private var coreAura: View? = null
    private var currentAngles: FloatArray = floatArrayOf(270f, 240f, 210f, 180f, 150f, 120f, 90f)
    private val breathAnimators = mutableListOf<ValueAnimator>()
    private var editorRoot: FrameLayout? = null
    private var editorWm: WindowManager? = null
    private var editorParams: WindowManager.LayoutParams? = null
    private var editorInput: EditText? = null
    private val mainHandler = Handler(Looper.getMainLooper())

    private data class ItemView(
        val action: RadialAction,
        val cx: Float,
        val cy: Float,
        val container: LinearLayout,
        val disc: TextView,
        val label: TextView,
        val index: Int,
    )

    /** 右侧停靠时菜单朝左，左侧停靠时菜单朝右；角度按屏幕坐标（0°=右，90°=下）。 */
    private val rightAngles = floatArrayOf(270f, 240f, 210f, 180f, 150f, 120f, 90f)
    private val leftAngles = floatArrayOf(270f, 300f, 330f, 0f, 30f, 60f, 90f)

    fun show(context: Context, anchorX: Int, anchorY: Int, ballOnLeft: Boolean) {
        close(animate = false)
        val app = context.applicationContext
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        val metrics = app.resources.displayMetrics
        density = metrics.density
        centerX = anchorX.toFloat()
        centerY = anchorY.toFloat()
        sideLeft = ballOnLeft
        selected = null
        itemViews.clear()
        currentAngles = if (ballOnLeft) leftAngles else rightAngles

        val frame = FrameLayout(app).apply {
            setBackgroundColor(Color.argb(96, 0, 0, 0))
            isClickable = false
            isFocusable = false
            clipChildren = false
            clipToPadding = false
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        // 球本身也画在菜单层，避免菜单窗口盖住原窗口后看不到中心。
        val coreSize = (62 * density).roundToInt()
        val core = ImageView(app).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            contentDescription = null
            runCatching {
                val d = ImageDecoder.decodeDrawable(
                    ImageDecoder.createSource(app.resources, R.drawable.eva_listen_left),
                )
                (d as? AnimatedImageDrawable)?.apply {
                    repeatCount = AnimatedImageDrawable.REPEAT_INFINITE
                    start()
                }
                setImageDrawable(d)
            }
        }
        val auraSize = (104 * density).roundToInt()
        val aura = View(app).apply {
            background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(Color.TRANSPARENT)
                setStroke(dp(1), Color.argb(95, 132, 255, 208))
            }
            alpha = 0f
        }
        frame.addView(
            aura,
            FrameLayout.LayoutParams(auraSize, auraSize).apply {
                leftMargin = (centerX - auraSize / 2f).roundToInt()
                topMargin = (centerY - auraSize / 2f).roundToInt()
            },
        )
        coreView = core
        coreAura = aura
        core.scaleX = .5f
        core.scaleY = .5f
        core.alpha = 0f
        frame.addView(
            core,
            FrameLayout.LayoutParams(coreSize, coreSize).apply {
                leftMargin = (centerX - coreSize / 2f).roundToInt()
                topMargin = (centerY - coreSize / 2f).roundToInt()
            },
        )

        val angles = if (ballOnLeft) leftAngles else rightAngles
        val radius = RADIUS_DP * density
        val itemW = (ITEM_W_DP * density).roundToInt()
        val disc = (DISC_DP * density).roundToInt()
        val labelGap = (LABEL_GAP_DP * density).roundToInt()

        RadialAction.entries.forEachIndexed { index, action ->
            val rad = Math.toRadians(angles[index].toDouble())
            val cx = centerX + cos(rad).toFloat() * radius
            val cy = centerY + sin(rad).toFloat() * radius

            val container = LinearLayout(app).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.CENTER_HORIZONTAL
                isClickable = false
                isFocusable = false
                // 选中时 disc 会放大到 1.26 倍；父容器必须允许画到边界外，
                // 否则按钮上半圆会被 LinearLayout 的默认 clipChildren 切平。
                clipChildren = false
                clipToPadding = false
            }
            val discView = TextView(app).apply {
                text = action.glyph
                gravity = Gravity.CENTER
                setTextColor(Color.WHITE)
                textSize = if (action == RadialAction.RECOGNIZE) 13f else 18f
                typeface = Typeface.DEFAULT_BOLD
                background = discBackground(false)
            }
            container.addView(discView, LinearLayout.LayoutParams(disc, disc))
            val label = TextView(app).apply {
                text = action.label
                gravity = Gravity.CENTER
                setTextColor(Color.argb(210, 220, 234, 251))
                textSize = 10.5f
                setShadowLayer(6f, 0f, 1f, Color.BLACK)
            }
            container.addView(
                label,
                LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                    topMargin = labelGap
                },
            )
            container.alpha = 0f
            container.scaleX = .2f
            container.scaleY = .2f
            container.translationX = centerX - cx
            container.translationY = centerY - cy
            frame.addView(
                container,
                FrameLayout.LayoutParams(itemW, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                    leftMargin = (cx - itemW / 2f).roundToInt()
                    topMargin = (cy - disc / 2f).roundToInt()
                },
            )
            if (action == RadialAction.PLAY_PAUSE) playIcon = discView
            itemViews[action] = ItemView(action, cx, cy, container, discView, label, index)
        }

        val text = TextView(app).apply {
            text = "松开立即发送，滑到图标执行动作"
            setTextColor(Color.argb(225, 228, 240, 255))
            textSize = 12f
            gravity = Gravity.CENTER
            maxWidth = (metrics.widthPixels * 0.78f).roundToInt()
            setPadding(dp(14), dp(9), dp(14), dp(9))
            background = GradientDrawable().apply {
                cornerRadius = dp(13).toFloat()
                setColor(Color.argb(220, 8, 16, 26))
                setStroke(dp(1), Color.argb(50, 160, 220, 245))
            }
        }
        frame.addView(
            text,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT,
                FrameLayout.LayoutParams.WRAP_CONTENT,
            ).apply {
                gravity = Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL
                bottomMargin = dp(112)
            },
        )
        transcript = text

        val lp = WindowManager.LayoutParams(
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
                WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE or
                WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            x = 0
            y = 0
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                fitInsetsTypes = 0
            }
        }
        val added = runCatching { wm.addView(frame, lp) }.isSuccess
        if (!added) return
        windowManager = wm
        params = lp
        root = frame
        frame.alpha = 0f
        frame.animate().alpha(1f).setDuration(180L).start()
        core.animate()
            .alpha(1f).scaleX(1f).scaleY(1f)
            .setDuration(420L)
            .setInterpolator(OvershootInterpolator(.85f))
            .start()
        itemViews.values.forEach { item ->
            item.container.animate()
                .alpha(1f).scaleX(1f).scaleY(1f)
                .translationX(0f).translationY(0f)
                .setStartDelay(60L + item.index * 38L)
                .setDuration(520L)
                .setInterpolator(OvershootInterpolator(.9f))
                .start()
        }
        startBreathing()
    }

    private fun startBreathing() {
        stopBreathing()
        val core = coreView ?: return
        val breath = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 1_700L
            repeatCount = ValueAnimator.INFINITE
            repeatMode = ValueAnimator.REVERSE
            interpolator = DecelerateInterpolator()
            addUpdateListener { anim ->
                val t = anim.animatedValue as Float
                val scale = 1f + t * .045f
                core.scaleX = scale
                core.scaleY = scale
            }
            start()
        }
        val aura = coreAura ?: return
        val auraAnim = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 2_300L
            repeatCount = ValueAnimator.INFINITE
            addUpdateListener { anim ->
                val t = anim.animatedValue as Float
                aura.scaleX = .82f + t * .75f
                aura.scaleY = .82f + t * .75f
                aura.alpha = .55f * (1f - t)
            }
            start()
        }
        breathAnimators += breath
        breathAnimators += auraAnim
    }

    private fun stopBreathing() {
        breathAnimators.forEach { runCatching { it.cancel() } }
        breathAnimators.clear()
    }

    fun setTranscript(value: String) {
        transcript?.text = value
    }

    fun highlight(action: RadialAction?) {
        if (selected == action) return
        selected = action
        val angles = currentAngles
        val selectedIndex = action?.let { itemViews[it]?.index } ?: -1
        val baseRadius = RADIUS_DP * density
        itemViews.values.forEach { item ->
            val isSelected = item.index == selectedIndex
            item.disc.background = discBackground(isSelected)
            item.disc.animate()
                .scaleX(if (isSelected) 1.26f else if (selectedIndex >= 0) .84f else 1f)
                .scaleY(if (isSelected) 1.26f else if (selectedIndex >= 0) .84f else 1f)
                .alpha(if (selectedIndex >= 0 && !isSelected) .62f else 1f)
                .setDuration(240L)
                .start()
            item.label.animate()
                .alpha(if (selectedIndex >= 0 && !isSelected) .38f else 1f)
                .setDuration(180L)
                .start()
            item.label.setTextColor(
                if (isSelected) Color.rgb(132, 255, 208)
                else Color.argb(210, 220, 234, 251),
            )
            if (selectedIndex < 0) {
                item.container.animate().translationX(0f).translationY(0f).setDuration(240L).start()
                return@forEach
            }
            if (isSelected) {
                item.container.animate().translationX(0f).translationY(0f).setDuration(240L).start()
                return@forEach
            }
            var delta = angles[item.index] - angles[selectedIndex]
            while (delta > 180f) delta -= 360f
            while (delta < -180f) delta += 360f
            val dir = if (delta >= 0f) 1f else -1f
            val distance = kotlin.math.abs(delta)
            val push = when {
                distance <= 31f -> 8.5f
                distance <= 61f -> 4.5f
                else -> 1.5f
            }
            val newAngle = angles[item.index] + dir * push
            val newRadius = baseRadius + if (distance <= 31f) 12f else 6f
            val ox = Math.cos(Math.toRadians(newAngle.toDouble())).toFloat() * newRadius -
                Math.cos(Math.toRadians(angles[item.index].toDouble())).toFloat() * baseRadius
            val oy = Math.sin(Math.toRadians(newAngle.toDouble())).toFloat() * newRadius -
                Math.sin(Math.toRadians(angles[item.index].toDouble())).toFloat() * baseRadius
            item.container.animate()
                .translationX(ox).translationY(oy)
                .setDuration(280L)
                .setInterpolator(OvershootInterpolator(.65f))
                .start()
        }
    }

    fun updateSelection(rawX: Float, rawY: Float) {
        var best: RadialAction? = null
        var bestDist = HIT_DP * density
        itemViews.forEach { (action, item) ->
            val d = hypot(rawX - item.cx, rawY - item.cy)
            if (d < bestDist) {
                bestDist = d
                best = action
            }
        }
        highlight(best)
    }

    fun selectedAction(): RadialAction? = selected

    fun setPlaying(playing: Boolean) {
        playIcon?.text = if (playing) "❚❚" else "▶"
        playIcon?.textSize = if (playing) 15f else 18f
    }

    /**
     * 圆盘里的「编辑」直接在当前悬浮层上弹输入框，不跳聊天页。
     * 这个窗口需要可聚焦，才能弹输入法。
     */
    fun showEditor(
        context: Context,
        initial: String,
        onSend: (String) -> Unit,
        onCancel: () -> Unit,
    ) {
        closeEditor()
        val app = context.applicationContext
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        density = app.resources.displayMetrics.density

        val frame = FrameLayout(app).apply {
            setBackgroundColor(Color.argb(150, 0, 0, 0))
            isClickable = true
            isFocusable = true
            isFocusableInTouchMode = true
        }
        val card = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(14), dp(16), dp(16))
            background = GradientDrawable().apply {
                cornerRadius = dp(20).toFloat()
                setColor(Color.rgb(12, 21, 33))
                setStroke(dp(1), Color.argb(45, 170, 215, 245))
            }
        }
        val title = TextView(app).apply {
            text = "编辑后发送"
            setTextColor(Color.WHITE)
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
        }
        card.addView(title)
        val input = EditText(app).apply {
            setText(initial)
            setSelection(text.length)
            hint = "没有听清，直接改一下"
            setHintTextColor(Color.argb(120, 185, 210, 235))
            setTextColor(Color.WHITE)
            textSize = 14f
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE
            minLines = 3
            maxLines = 5
            setPadding(dp(11), dp(9), dp(11), dp(9))
            background = GradientDrawable().apply {
                cornerRadius = dp(12).toFloat()
                setColor(Color.rgb(4, 10, 17))
                setStroke(dp(1), Color.argb(55, 175, 215, 245))
            }
        }
        card.addView(
            input,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(10)
            },
        )
        val row = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.END
        }
        val cancel = TextView(app).apply {
            text = "取消"
            setTextColor(Color.argb(220, 200, 218, 238))
            textSize = 13f
            gravity = Gravity.CENTER
            setPadding(dp(16), dp(9), dp(16), dp(9))
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.argb(25, 255, 255, 255))
            }
            setOnClickListener {
                closeEditor()
                onCancel()
            }
        }
        val send = TextView(app).apply {
            text = "发送"
            setTextColor(Color.rgb(5, 24, 17))
            textSize = 13f
            typeface = Typeface.DEFAULT_BOLD
            gravity = Gravity.CENTER
            setPadding(dp(18), dp(9), dp(18), dp(9))
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.rgb(132, 255, 208))
            }
            setOnClickListener {
                val value = input.text?.toString()?.trim().orEmpty()
                if (value.isEmpty()) return@setOnClickListener
                closeEditor()
                onSend(value)
            }
        }
        row.addView(cancel, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
            marginEnd = dp(8)
        })
        row.addView(send, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        card.addView(row, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(10)
        })

        frame.addView(
            card,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.WRAP_CONTENT,
            ).apply {
                gravity = Gravity.BOTTOM
                leftMargin = dp(14)
                rightMargin = dp(14)
                bottomMargin = dp(20)
            },
        )

        val lp = WindowManager.LayoutParams(
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            x = 0
            y = 0
            softInputMode = WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE or
                WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE
        }
        val added = runCatching { wm.addView(frame, lp) }.isSuccess
        if (!added) return
        editorRoot = frame
        editorWm = wm
        editorParams = lp
        editorInput = input
        input.requestFocus()
        mainHandler.postDelayed({
            input.requestFocus()
            (app.getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager)
                ?.showSoftInput(input, InputMethodManager.SHOW_IMPLICIT)
        }, 180L)
    }

    fun closeEditor() {
        val frame = editorRoot ?: return
        val wm = editorWm
        editorRoot = null
        editorWm = null
        editorParams = null
        editorInput = null
        val imm = frame.context.getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager
        imm?.hideSoftInputFromWindow(frame.windowToken, 0)
        runCatching { wm?.removeView(frame) }
    }

    fun close(animate: Boolean = true) {
        val frame = root ?: return
        root = null
        stopBreathing()
        transcript = null
        playIcon = null
        coreView = null
        coreAura = null
        selected = null
        val items = itemViews.values.toList()
        itemViews.clear()
        if (animate) {
            frame.animate().alpha(0f).setDuration(180L).start()
            items.forEach { item ->
                item.container.animate()
                    .alpha(0f)
                    .scaleX(.2f).scaleY(.2f)
                    .translationX(centerX - item.cx)
                    .translationY(centerY - item.cy)
                    .setStartDelay((6 - item.index) * 14L)
                    .setDuration(230L)
                    .setInterpolator(DecelerateInterpolator())
                    .start()
            }
            mainHandler.postDelayed({
                runCatching { windowManager?.removeView(frame) }
                windowManager = null
                params = null
            }, 300L)
        } else {
            runCatching { windowManager?.removeView(frame) }
            windowManager = null
            params = null
        }
    }

    private fun discBackground(active: Boolean): GradientDrawable = GradientDrawable().apply {
        shape = GradientDrawable.OVAL
        setColor(if (active) Color.rgb(31, 65, 61) else Color.argb(245, 18, 29, 42))
        setStroke(dp(if (active) 2 else 1), if (active) Color.rgb(132, 255, 208) else Color.argb(55, 205, 228, 250))
    }

    private fun dp(value: Int): Int = (value * density).roundToInt()
}
