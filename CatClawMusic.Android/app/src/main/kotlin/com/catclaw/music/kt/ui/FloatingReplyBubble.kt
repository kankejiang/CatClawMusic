package com.catclaw.music.kt.ui

import android.content.Context
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.view.animation.DecelerateInterpolator
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import com.catclaw.music.kt.ui.chat.voice.VoiceTts
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.math.roundToInt

/**
 * 悬浮球发送语音后的轻量回复气泡。
 *
 * 球不关闭；回复文本显示在球左上/右上方，TTS 读完立即自动收起。
 * 这个窗口只负责显示，不接收触摸，避免和悬浮球/菜单抢触摸。
 */
internal object FloatingReplyBubble {
    private const val WIDTH_DP = 296
    private const val MAX_WAIT_MS = 25_000L

    private var root: FrameLayout? = null
    private var card: LinearLayout? = null
    private var replyView: TextView? = null
    private var statusView: TextView? = null
    private var readingRow: LinearLayout? = null
    private var windowManager: WindowManager? = null
    private var tts: VoiceTts? = null
    private var scope: CoroutineScope? = null
    private var onClosed: (() -> Unit)? = null
    private var closed = false
    private val handler = Handler(Looper.getMainLooper())
    private var timeoutRunnable: Runnable? = null
    private var density = 1f

    fun show(
        context: Context,
        anchorX: Int,
        anchorY: Int,
        ballOnLeft: Boolean,
        userText: String,
        ttsEngine: VoiceTts,
        onClosed: () -> Unit,
    ) {
        close(immediate = true)
        val app = context.applicationContext
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        val metrics = app.resources.displayMetrics
        density = metrics.density
        this.tts = ttsEngine
        this.onClosed = onClosed
        closed = false

        val cardWidth = (WIDTH_DP * density).roundToInt()
        val frame = FrameLayout(app).apply {
            setBackgroundColor(Color.TRANSPARENT)
            isClickable = false
            isFocusable = false
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        val card = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(12), dp(14), dp(12))
            background = GradientDrawable().apply {
                cornerRadius = dp(18).toFloat()
                setColor(Color.argb(248, 12, 21, 33))
                setStroke(dp(1), Color.argb(55, 184, 218, 246))
            }
            elevation = dp(14).toFloat()
            alpha = 0f
            scaleX = .86f
            scaleY = .86f
            translationY = dp(10).toFloat()
        }

        val header = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val name = TextView(app).apply {
            text = "Yuki"
            setTextColor(Color.WHITE)
            textSize = 12.5f
            typeface = Typeface.DEFAULT_BOLD
        }
        val subtitle = TextView(app).apply {
            text = "  语音回复"
            setTextColor(Color.argb(120, 196, 218, 240))
            textSize = 9.5f
        }
        val status = TextView(app).apply {
            text = "正在回复"
            setTextColor(Color.argb(190, 132, 255, 208))
            textSize = 9f
            gravity = Gravity.END
        }
        header.addView(name)
        header.addView(subtitle)
        header.addView(
            status,
            LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).apply {
                gravity = Gravity.END
            },
        )
        card.addView(header)

        val user = TextView(app).apply {
            text = "你：$userText"
            setTextColor(Color.argb(180, 218, 234, 250))
            textSize = 10.5f
            maxLines = 2
            setPadding(dp(9), dp(7), dp(9), dp(7))
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.argb(28, 255, 255, 255))
            }
        }
        card.addView(
            user,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(10)
            },
        )

        val reply = TextView(app).apply {
            text = "正在想…"
            setTextColor(Color.argb(240, 234, 246, 255))
            textSize = 13f
            maxLines = 6
            setLineSpacing(dp(3).toFloat(), 1f)
        }
        card.addView(
            reply,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(9)
            },
        )

        val reading = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            visibility = View.GONE
        }
        val progress = ProgressBar(app, null, android.R.attr.progressBarStyleHorizontal).apply {
            isIndeterminate = true
            progressTintList = android.content.res.ColorStateList.valueOf(Color.rgb(132, 255, 208))
        }
        val readingText = TextView(app).apply {
            text = "正在朗读"
            setTextColor(Color.argb(140, 132, 255, 208))
            textSize = 9f
        }
        reading.addView(
            progress,
            LinearLayout.LayoutParams(0, dp(2), 1f),
        )
        reading.addView(
            readingText,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                marginStart = dp(8)
            },
        )
        card.addView(
            reading,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(10)
            },
        )

        val left = if (ballOnLeft) {
            anchorX - dp(20)
        } else {
            anchorX - cardWidth + dp(20)
        }.coerceIn(dp(12), (metrics.widthPixels - cardWidth - dp(12)).coerceAtLeast(dp(12)))
        val bottom = (metrics.heightPixels - anchorY + dp(38)).coerceAtLeast(dp(40))

        frame.addView(
            card,
            FrameLayout.LayoutParams(cardWidth, FrameLayout.LayoutParams.WRAP_CONTENT).apply {
                gravity = Gravity.BOTTOM or Gravity.START
                leftMargin = left
                bottomMargin = bottom
            },
        )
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
            if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.R) {
                fitInsetsTypes = 0
            }
        }
        val added = runCatching { wm.addView(frame, lp) }.isSuccess
        if (!added) return
        root = frame
        this.card = card
        replyView = reply
        statusView = status
        readingRow = reading
        windowManager = wm
        card.animate()
            .alpha(1f).scaleX(1f).scaleY(1f).translationY(0f)
            .setDuration(280L)
            .setInterpolator(DecelerateInterpolator())
            .start()

        val wait = Runnable {
            if (!closed) {
                reply.text = "我在，刚才没等到回复。"
                status.text = "已结束"
                reading.visibility = View.GONE
                handler.postDelayed({ close() }, 1_600L)
            }
        }
        timeoutRunnable = wait
        handler.postDelayed(wait, MAX_WAIT_MS)
    }

    fun showReply(text: String) {
        if (closed) return
        timeoutRunnable?.let { handler.removeCallbacks(it) }
        timeoutRunnable = null
        val reply = replyView ?: return
        val status = statusView ?: return
        val reading = readingRow ?: return
        val value = text.trim().ifBlank { "我在听。" }
        reply.text = value
        status.text = "正在朗读"
        reading.visibility = View.VISIBLE
        val engine = tts
        val jobScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        scope = jobScope
        jobScope.launch {
            val result = if (engine == null) {
                null
            } else {
                withTimeoutOrNull(60_000L) { engine.speak(value) }
            }
            if (!closed) {
                if (result == null || result.isFailure) {
                    status.text = "语音播放结束"
                    reading.visibility = View.GONE
                    delay(1_200L)
                }
                close()
            }
        }
    }

    fun close(immediate: Boolean = false) {
        if (closed) return
        closed = true
        timeoutRunnable?.let { handler.removeCallbacks(it) }
        timeoutRunnable = null
        scope?.cancel()
        scope = null
        val engine = tts
        tts = null
        runCatching { engine?.stop() }
        runCatching { engine?.release() }
        val frame = root
        val card = card
        val wm = windowManager
        root = null
        this.card = null
        replyView = null
        statusView = null
        readingRow = null
        windowManager = null
        if (frame == null) {
            onClosed?.invoke()
            onClosed = null
            return
        }
        if (immediate) {
            runCatching { wm?.removeView(frame) }
            onClosed?.invoke()
            onClosed = null
            return
        }
        card?.animate()
            ?.alpha(0f)?.scaleX(.9f)?.scaleY(.9f)?.translationY(dp(8).toFloat())
            ?.setDuration(200L)
            ?.start()
        handler.postDelayed({
            runCatching { wm?.removeView(frame) }
            onClosed?.invoke()
            onClosed = null
        }, 220L)
    }

    private fun dp(value: Int): Int = (value * density).roundToInt()
}
