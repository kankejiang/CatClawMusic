package com.catclaw.music.kt.ui

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.view.animation.DecelerateInterpolator
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import androidx.core.content.ContextCompat
import com.catclaw.music.kt.ui.songid.AfpEncoder
import com.catclaw.music.kt.ui.songid.NeteaseAudioMatcher
import com.catclaw.music.kt.ui.songid.RecognizedSong
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 悬浮球「识曲」面板：录音 -> AFP 指纹 -> 网易云 audio/match。
 * 只做一个入口，不显示麦克风/内录选择；当前版本使用麦克风采集。
 */
internal object SongRecognitionOverlay {
    private const val SAMPLE_RATE = 48_000
    private const val CAPTURE_SECONDS = 7
    private const val MATCH_SECONDS = 6

    private var root: FrameLayout? = null
    private var card: LinearLayout? = null
    private var listeningView: LinearLayout? = null
    private var resultView: LinearLayout? = null
    private var wave: RecognitionWaveView? = null
    private var subtitleView: TextView? = null
    private var statusView: TextView? = null
    private var timerView: TextView? = null
    private var hintView: TextView? = null
    private var retryButton: TextView? = null
    private var resultTitle: TextView? = null
    private var resultArtist: TextView? = null
    private var resultAlbum: TextView? = null
    private var windowManager: WindowManager? = null
    private var encoder: AfpEncoder? = null
    private var audioRecord: AudioRecord? = null
    private var scope: CoroutineScope? = null
    private var active = false
    private var onClosed: (() -> Unit)? = null
    private var density = 1f
    private val handler = Handler(Looper.getMainLooper())
    private val matcher = NeteaseAudioMatcher()

    fun show(context: Context, onClosed: () -> Unit) {
        close(immediate = true)
        val app = context.applicationContext
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        val metrics = app.resources.displayMetrics
        density = metrics.density
        this.windowManager = wm
        this.onClosed = onClosed
        active = true
        scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

        val frame = FrameLayout(app).apply {
            setBackgroundColor(Color.argb(150, 2, 6, 11))
            isClickable = true
            setOnClickListener { close() }
        }
        val cardWidth = min(dp(330), metrics.widthPixels - dp(24))
        val card = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(14), dp(16), dp(14))
            background = GradientDrawable().apply {
                cornerRadius = dp(22).toFloat()
                setColor(Color.argb(250, 12, 21, 33))
                setStroke(dp(1), Color.argb(55, 184, 218, 246))
            }
            elevation = dp(18).toFloat()
            alpha = 0f
            scaleX = .94f
            scaleY = .94f
            translationY = dp(12).toFloat()
            setOnClickListener { /* 消费卡片点击，避免关闭 */ }
        }
        frame.addView(
            card,
            FrameLayout.LayoutParams(cardWidth, FrameLayout.LayoutParams.WRAP_CONTENT).apply {
                gravity = Gravity.TOP or Gravity.CENTER_HORIZONTAL
                topMargin = dp(132)
            },
        )

        val header = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val icon = TextView(app).apply {
            text = "识"
            setTextColor(Color.rgb(132, 255, 208))
            textSize = 13f
            typeface = Typeface.DEFAULT_BOLD
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(10).toFloat()
                setColor(Color.argb(22, 132, 255, 208))
                setStroke(dp(1), Color.argb(40, 132, 255, 208))
            }
        }
        header.addView(icon, LinearLayout.LayoutParams(dp(30), dp(30)))
        val titles = LinearLayout(app).apply { orientation = LinearLayout.VERTICAL }
        titles.addView(TextView(app).apply {
            text = "听歌识曲"
            setTextColor(Color.WHITE)
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
        })
        val subtitle = TextView(app).apply {
            text = "正在听附近的声音"
            setTextColor(Color.argb(100, 196, 218, 240))
            textSize = 9f
        }
        titles.addView(subtitle)
        header.addView(
            titles,
            LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).apply {
                marginStart = dp(9)
            },
        )
        val close = TextView(app).apply {
            text = "×"
            setTextColor(Color.argb(180, 219, 235, 251))
            textSize = 18f
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(12).toFloat()
                setColor(Color.argb(18, 255, 255, 255))
            }
            setOnClickListener { close() }
        }
        header.addView(close, LinearLayout.LayoutParams(dp(26), dp(26)))
        card.addView(header)

        val listening = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
        }
        val wave = RecognitionWaveView(app).apply {
            layoutParams = LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                dp(76),
            )
        }
        listening.addView(wave)
        val statusRow = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
        }
        val status = TextView(app).apply {
            text = "正在听…"
            setTextColor(Color.argb(240, 234, 247, 255))
            textSize = 12f
        }
        val timer = TextView(app).apply {
            text = "0:00"
            setTextColor(Color.argb(150, 132, 255, 208))
            textSize = 9f
        }
        statusRow.addView(status)
        statusRow.addView(
            timer,
            LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT,
            ).apply { marginStart = dp(8) },
        )
        listening.addView(statusRow)
        val hint = TextView(app).apply {
            text = "让音乐外放，或靠近音源"
            setTextColor(Color.argb(95, 193, 214, 235))
            textSize = 9f
            gravity = Gravity.CENTER
        }
        listening.addView(
            hint,
            LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT,
            ).apply { topMargin = dp(7) },
        )
        val retry = TextView(app).apply {
            text = "再试一次"
            setTextColor(Color.rgb(6, 28, 20))
            textSize = 10f
            typeface = Typeface.DEFAULT_BOLD
            gravity = Gravity.CENTER
            visibility = View.GONE
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.rgb(132, 255, 208))
            }
            setOnClickListener { startListening() }
        }
        listening.addView(
            retry,
            LinearLayout.LayoutParams(dp(108), dp(31)).apply {
                gravity = Gravity.CENTER_HORIZONTAL
                topMargin = dp(12)
            },
        )
        val cancel = TextView(app).apply {
            text = "取消"
            setTextColor(Color.argb(160, 213, 231, 249))
            textSize = 10f
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.argb(14, 255, 255, 255))
                setStroke(dp(1), Color.argb(26, 184, 218, 246))
            }
            setOnClickListener { close() }
        }
        listening.addView(
            cancel,
            LinearLayout.LayoutParams(dp(108), dp(31)).apply {
                gravity = Gravity.CENTER_HORIZONTAL
                topMargin = dp(8)
            },
        )
        card.addView(listening)

        val result = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        val badge = TextView(app).apply {
            text = "已识别"
            setTextColor(Color.rgb(132, 255, 208))
            textSize = 8f
            background = GradientDrawable().apply {
                cornerRadius = dp(6).toFloat()
                setColor(Color.argb(18, 132, 255, 208))
            }
            setPadding(dp(7), dp(3), dp(7), dp(3))
        }
        result.addView(badge)
        val main = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(9), dp(9), dp(9), dp(9))
            background = GradientDrawable().apply {
                cornerRadius = dp(13).toFloat()
                setColor(Color.argb(20, 255, 255, 255))
                setStroke(dp(1), Color.argb(18, 184, 218, 246))
            }
        }
        val cover = View(app).apply {
            background = GradientDrawable(GradientDrawable.Orientation.TL_BR, intArrayOf(
                Color.rgb(227, 236, 247),
                Color.rgb(154, 171, 194),
                Color.rgb(23, 32, 43),
            )).apply {
                cornerRadius = dp(11).toFloat()
            }
        }
        main.addView(cover, LinearLayout.LayoutParams(dp(50), dp(50)))
        val info = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(10), 0, 0, 0)
        }
        val title = TextView(app).apply {
            setTextColor(Color.WHITE)
            textSize = 13f
            typeface = Typeface.DEFAULT_BOLD
        }
        val artist = TextView(app).apply {
            setTextColor(Color.argb(150, 205, 224, 243))
            textSize = 10f
        }
        val album = TextView(app).apply {
            setTextColor(Color.argb(110, 132, 255, 208))
            textSize = 8f
        }
        info.addView(title)
        info.addView(artist)
        info.addView(album)
        main.addView(info, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        result.addView(
            main,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(10)
            },
        )
        val actions = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val retryResult = TextView(app).apply {
            text = "再识一次"
            setTextColor(Color.argb(180, 207, 227, 246))
            textSize = 10f
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.argb(16, 255, 255, 255))
            }
            setOnClickListener { startListening() }
        }
        val done = TextView(app).apply {
            text = "完成"
            setTextColor(Color.rgb(6, 28, 20))
            textSize = 10f
            typeface = Typeface.DEFAULT_BOLD
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.rgb(132, 255, 208))
            }
            setOnClickListener { close() }
        }
        actions.addView(retryResult, LinearLayout.LayoutParams(0, dp(34), 1f))
        actions.addView(
            done,
            LinearLayout.LayoutParams(0, dp(34), 1f).apply { marginStart = dp(8) },
        )
        result.addView(
            actions,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(11)
            },
        )
        card.addView(result)

        val lp = WindowManager.LayoutParams(
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
                WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.R) {
                fitInsetsTypes = 0
            }
        }
        if (runCatching { wm.addView(frame, lp) }.isFailure) return

        root = frame
        this.card = card
        listeningView = listening
        resultView = result
        this.wave = wave
        subtitleView = subtitle
        statusView = status
        timerView = timer
        hintView = hint
        retryButton = retry
        resultTitle = title
        resultArtist = artist
        resultAlbum = album
        card.animate()
            .alpha(1f).scaleX(1f).scaleY(1f).translationY(0f)
            .setDuration(280L)
            .setInterpolator(DecelerateInterpolator())
            .start()
        FloatingBallFace.happy()
        startListening()
    }

    private fun startListening() {
        if (!active) return
        val context = root?.context ?: return
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            showError("需要麦克风权限，请先在应用里允许录音")
            return
        }
        resultView?.visibility = View.GONE
        listeningView?.visibility = View.VISIBLE
        retryButton?.visibility = View.GONE
        subtitleView?.text = "正在听附近的声音"
        statusView?.text = "正在听…"
        timerView?.text = "0:00"
        hintView?.text = "让音乐外放，或靠近音源"
        resetEncoder()
        wave?.setRunning(true)
        active = true
        scope?.launch {
            var seconds = 0
            while (active && seconds < MATCH_SECONDS) {
                delay(1_000L)
                if (!active) break
                seconds++
                timerView?.text = "0:" + seconds.toString().padStart(2, '0')
            }
        }
        scope?.launch {
            val pcm = withContext(Dispatchers.IO) { recordPcm() }
            if (!active) return@launch
            if (pcm == null || pcm.isEmpty()) {
                showError("录音失败，请检查麦克风权限")
                return@launch
            }
            timerView?.text = "0:00"
            statusView?.text = "正在识别…"
            hintView?.text = "已录到声音，正在比对指纹"
            wave?.setRunning(false)
            encoder?.encode(pcm, MATCH_SECONDS)
        }
    }

    private fun resetEncoder() {
        val frame = root ?: return
        encoder?.release()
        encoder = AfpEncoder(frame.context, frame, ::onEncoded)
    }

    private fun recordPcm(): FloatArray? {
        val minBuffer = AudioRecord.getMinBufferSize(
            SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_FLOAT,
        )
        if (minBuffer <= 0) return null
        val total = SAMPLE_RATE * CAPTURE_SECONDS
        val record = runCatching {
            AudioRecord(
                MediaRecorder.AudioSource.MIC,
                SAMPLE_RATE,
                AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_FLOAT,
                maxOf(minBuffer, SAMPLE_RATE * 2),
            )
        }.getOrNull() ?: return null
        if (record.state != AudioRecord.STATE_INITIALIZED) {
            record.release()
            return null
        }
        audioRecord = record
        val out = FloatArray(total)
        var offset = 0
        return runCatching {
            record.startRecording()
            while (active && offset < total) {
                val read = record.read(
                    out,
                    offset,
                    min(4_096, total - offset),
                    AudioRecord.READ_BLOCKING,
                )
                if (read <= 0) break
                offset += read
            }
            if (offset > 0) out.copyOf(offset) else null
        }.getOrNull().also {
            runCatching { record.stop() }
            runCatching { record.release() }
            audioRecord = null
        }
    }

    private fun onEncoded(result: Result<String>) {
        if (!active) return
        result.onSuccess { raw ->
            statusView?.text = "正在比对…"
            hintView?.text = "正在问网易云"
            scope?.launch {
                matcher.match(raw)
                    .onSuccess { song ->
                        if (!active) return@onSuccess
                        if (song == null) showError("没听清，靠近音源再试")
                        else showResult(song)
                    }
                    .onFailure { showError(it.message ?: "识别失败") }
            }
        }.onFailure { showError(it.message ?: "指纹生成失败") }
    }

    private fun showResult(song: RecognizedSong) {
        listeningView?.visibility = View.GONE
        resultView?.visibility = View.VISIBLE
        subtitleView?.text = "已找到这首歌"
        resultTitle?.text = song.title
        resultArtist?.text = if (song.artists.isBlank()) "未知歌手" else song.artists
        resultAlbum?.text = song.album.ifBlank { "网易云音乐" }
        FloatingBallFace.happy()
    }

    private fun showError(message: String) {
        listeningView?.visibility = View.VISIBLE
        resultView?.visibility = View.GONE
        subtitleView?.text = "识别未完成"
        wave?.setRunning(false)
        statusView?.text = message
        timerView?.text = ""
        hintView?.text = "可以重试，或换到更安静的位置"
        retryButton?.visibility = View.VISIBLE
    }

    fun close(immediate: Boolean = false) {
        if (!active && root == null) return
        active = false
        runCatching { audioRecord?.stop() }
        audioRecord = null
        scope?.cancel()
        scope = null
        encoder?.release()
        encoder = null
        onClosed?.invoke()
        onClosed = null
        val frame = root
        val cardView = card
        val wm = windowManager
        root = null
        this.card = null
        listeningView = null
        subtitleView = null
        resultView = null
        wave = null
        statusView = null
        timerView = null
        hintView = null
        retryButton = null
        resultTitle = null
        resultArtist = null
        resultAlbum = null
        windowManager = null
        if (frame == null) return
        if (immediate) {
            runCatching { wm?.removeView(frame) }
        } else {
            cardView?.animate()?.alpha(0f)?.setDuration(160L)?.start()
            handler.postDelayed({ runCatching { wm?.removeView(frame) } }, 180L)
        }
        FloatingBallFace.randomEmotion()
    }

    private fun dp(value: Int): Int = (value * density).roundToInt()

    private class RecognitionWaveView(context: Context) : View(context) {
        private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.rgb(132, 255, 208)
            strokeCap = Paint.Cap.ROUND
            strokeWidth = 3f * resources.displayMetrics.density
        }
        private var running = false
        private var phase = 0f

        fun setRunning(value: Boolean) {
            running = value
            invalidate()
        }

        override fun onDraw(canvas: Canvas) {
            super.onDraw(canvas)
            val bars = 24
            val gap = width.toFloat() / bars
            phase += .08f
            for (i in 0 until bars) {
                val wave = (kotlin.math.sin(phase + i * .55f) + 1f) / 2f
                val h = if (running) {
                    (height * (.12f + .55f * wave)).coerceAtMost(height.toFloat())
                } else {
                    height * .12f
                }
                val x = gap * i + gap / 2f
                canvas.drawLine(x, height / 2f - h / 2f, x, height / 2f + h / 2f, paint)
            }
            if (running) postInvalidateOnAnimation()
        }
    }
}
