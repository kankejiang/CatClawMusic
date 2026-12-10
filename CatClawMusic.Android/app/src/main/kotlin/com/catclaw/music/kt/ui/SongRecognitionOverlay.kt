package com.catclaw.music.kt.ui

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.net.Uri
import android.graphics.drawable.GradientDrawable
import android.util.LruCache
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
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
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import androidx.core.content.ContextCompat
import dagger.hilt.android.EntryPointAccessors
import com.catclaw.music.kt.data.media.RemoteImages
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.ui.songid.AfpEncoder
import com.catclaw.music.kt.ui.songid.InternalAudioCapture
import com.catclaw.music.kt.service.RecognitionHistory
import com.catclaw.music.kt.service.RecognitionPlayback
import com.catclaw.music.kt.ui.songid.NeteaseAudioMatcher
import com.catclaw.music.kt.ui.songid.RecognizedSong
import com.catclaw.music.kt.ui.songid.isMediaProjectionSupported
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
    private var coverView: ImageView? = null
    private var coverUrl: String? = null
    private var coverJob: Job? = null
    private var playback: RecognitionPlayback? = null
    private var currentSong: RecognizedSong? = null
    private var playButton: TextView? = null
    private var searchButton: TextView? = null
    private var searchView: LinearLayout? = null
    private var searchRows: LinearLayout? = null
    private var favoriteButton: TextView? = null
    private var historyPanel: LinearLayout? = null
    private var historyRows: LinearLayout? = null
    private var windowManager: WindowManager? = null
    private var encoder: AfpEncoder? = null
    private var audioRecord: AudioRecord? = null
    private var timerJob: Job? = null
    private var scope: CoroutineScope? = null
    private var active = false
    private var onClosed: (() -> Unit)? = null
    private var density = 1f
    private val handler = Handler(Looper.getMainLooper())
    private val matcher = NeteaseAudioMatcher()
    private val coverCache = LruCache<String, android.graphics.Bitmap>(8)

    fun show(context: Context, onClosed: () -> Unit) {
        close(immediate = true)
        val app = context.applicationContext
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        val metrics = app.resources.displayMetrics
        density = metrics.density
        this.windowManager = wm
        this.onClosed = onClosed
        playback = runCatching {
            EntryPointAccessors.fromApplication(
                app,
                FloatingBallDeps::class.java,
            ).recognitionPlayback()
        }.getOrNull()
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
        val history = TextView(app).apply {
            text = "历史"
            setTextColor(Color.argb(130, 196, 218, 240))
            textSize = 8.5f
            gravity = Gravity.CENTER
            setPadding(dp(5), 0, dp(5), 0)
            setOnClickListener { showHistory() }
        }
        header.addView(
            history,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(26)).apply {
                marginEnd = dp(4)
            },
        )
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
        val cover = ImageView(app).apply {
            scaleType = ImageView.ScaleType.CENTER_CROP
            clipToOutline = true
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
        val primary = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val play = TextView(app).apply {
            text = "播放"
            setTextColor(Color.rgb(6, 28, 20))
            textSize = 10.5f
            typeface = Typeface.DEFAULT_BOLD
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.rgb(132, 255, 208))
            }
            setOnClickListener { playCurrent() }
        }
        val searchButtonView = TextView(app).apply {
            text = "搜版本"
            setTextColor(Color.argb(190, 207, 227, 246))
            textSize = 10f
            gravity = Gravity.CENTER
            background = GradientDrawable().apply {
                cornerRadius = dp(9).toFloat()
                setColor(Color.argb(16, 255, 255, 255))
                setStroke(dp(1), Color.argb(24, 184, 218, 246))
            }
            setOnClickListener { currentSong?.let(::searchVersions) }
        }
        primary.addView(play, LinearLayout.LayoutParams(0, dp(36), 1f))
        primary.addView(
            searchButtonView,
            LinearLayout.LayoutParams(0, dp(36), 1f).apply { marginStart = dp(8) },
        )
        result.addView(
            primary,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(11)
            },
        )
        val tools = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val favorite = TextView(app).apply {
            text = "收藏"
            setTextColor(Color.argb(180, 207, 227, 246))
            textSize = 9.5f
            gravity = Gravity.CENTER
            setOnClickListener { toggleFavorite() }
        }
        val share = TextView(app).apply {
            text = "分享"
            setTextColor(Color.argb(180, 207, 227, 246))
            textSize = 9.5f
            gravity = Gravity.CENTER
            setOnClickListener { currentSong?.let(::shareSong) }
        }
        val open = TextView(app).apply {
            text = "网易云"
            setTextColor(Color.argb(160, 196, 218, 240))
            textSize = 9.5f
            gravity = Gravity.CENTER
            setOnClickListener { currentSong?.let(::openNetease) }
        }
        tools.addView(favorite, LinearLayout.LayoutParams(0, dp(30), 1f))
        tools.addView(share, LinearLayout.LayoutParams(0, dp(30), 1f))
        tools.addView(open, LinearLayout.LayoutParams(0, dp(30), 1f))
        result.addView(
            tools,
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(8)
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

        val searchPanel = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        searchPanel.addView(TextView(app).apply {
            text = "选择要播放的版本"
            setTextColor(Color.argb(170, 196, 218, 240))
            textSize = 9.5f
        }, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(4) })
        val searchRows = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
        }
        searchPanel.addView(searchRows, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(8) })
        val searchBack = TextView(app).apply {
            text = "返回识别结果"
            setTextColor(Color.argb(160, 207, 227, 246))
            textSize = 9.5f
            gravity = Gravity.CENTER
            setPadding(0, dp(7), 0, dp(7))
            setOnClickListener { currentSong?.let(::showResult) }
        }
        searchPanel.addView(searchBack)
        card.addView(searchPanel)

        val historyPanel = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        val historyHead = LinearLayout(app).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        historyHead.addView(TextView(app).apply {
            text = "最近识别"
            setTextColor(Color.argb(180, 196, 218, 240))
            textSize = 9.5f
        }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        historyHead.addView(TextView(app).apply {
            text = "清空"
            setTextColor(Color.argb(100, 196, 218, 240))
            textSize = 8.5f
            setOnClickListener {
                root?.context?.let(RecognitionHistory::clear)
                showHistory()
            }
        })
        historyPanel.addView(historyHead, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(4) })
        val historyRows = LinearLayout(app).apply {
            orientation = LinearLayout.VERTICAL
        }
        historyPanel.addView(historyRows, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(8) })
        historyPanel.addView(TextView(app).apply {
            text = "返回识别结果"
            setTextColor(Color.argb(150, 207, 227, 246))
            textSize = 9.5f
            gravity = Gravity.CENTER
            setPadding(0, dp(7), 0, dp(7))
            setOnClickListener { currentSong?.let(::showResult) }
        })
        card.addView(historyPanel)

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
        coverView = cover
        playButton = play
        searchButton = searchButtonView
        favoriteButton = favorite
        this.historyPanel = historyPanel
        this.historyRows = historyRows
        this.searchView = searchPanel
        this.searchRows = searchRows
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
        searchView?.visibility = View.GONE
        historyPanel?.visibility = View.GONE
        currentSong = null
        listeningView?.visibility = View.VISIBLE
        retryButton?.visibility = View.GONE
        subtitleView?.text = "正在听附近的声音"
        statusView?.text = "正在听…"
        timerView?.text = "0:00"
        hintView?.text = "让音乐外放，或靠近音源"
        resetEncoder()
        wave?.setRunning(true)
        active = true
        if (isMediaProjectionSupported && shouldUseInternalAudio(context)) {
            startInternalAudio(context)
        } else {
            startMicrophone()
        }
    }

    private fun startMicrophone() {
        subtitleView?.text = "正在用麦克风听"
        statusView?.text = "正在听…"
        hintView?.text = "让音乐外放，或靠近音源"
        startTimer()
        scope?.launch {
            val pcm = withContext(Dispatchers.IO) { recordPcm() }
            if (!active) return@launch
            if (pcm == null || pcm.isEmpty()) {
                showError("录音失败，请检查麦克风权限")
                return@launch
            }
            processPcm(pcm)
        }
    }

    private fun startInternalAudio(context: Context) {
        subtitleView?.text = "正在申请内录权限"
        statusView?.text = "等待授权…"
        hintView?.text = "允许屏幕录制后，会直接采集其他 App 的声音"
        startTimer()
        InternalAudioCapture.capture(context, scope ?: return) { pcm ->
            if (!active) return@capture
            if (pcm == null || pcm.isEmpty()) {
                subtitleView?.text = "内录不可用，已改用麦克风"
                hintView?.text = "如果戴着耳机，麦克风可能听不到声音"
                startMicrophone()
            } else {
                processPcm(pcm)
            }
        }
    }

    private fun processPcm(pcm: FloatArray) {
        if (!active) return
        timerView?.text = "0:00"
        statusView?.text = "正在识别…"
        hintView?.text = "已录到声音，正在比对指纹"
        wave?.setRunning(false)
        encoder?.encode(pcm, MATCH_SECONDS)
    }

    private fun startTimer() {
        timerJob?.cancel()
        timerJob = scope?.launch {
            var seconds = 0
            while (active && seconds < MATCH_SECONDS) {
                delay(1_000L)
                if (!active) break
                seconds++
                timerView?.text = "0:" + seconds.toString().padStart(2, '0')
            }
        }
    }

    private fun shouldUseInternalAudio(context: Context): Boolean {
        val manager = context.getSystemService(AudioManager::class.java) ?: return false
        val headsetTypes = setOf(
            AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
            AudioDeviceInfo.TYPE_WIRED_HEADSET,
            AudioDeviceInfo.TYPE_BLUETOOTH_A2DP,
            AudioDeviceInfo.TYPE_BLUETOOTH_SCO,
            AudioDeviceInfo.TYPE_USB_HEADSET,
            AudioDeviceInfo.TYPE_USB_DEVICE,
            AudioDeviceInfo.TYPE_HEARING_AID,
            AudioDeviceInfo.TYPE_BLE_HEADSET,
        )
        return manager.getDevices(AudioManager.GET_DEVICES_OUTPUTS).any { it.type in headsetTypes }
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

    private fun loadCover(url: String?) {
        coverJob?.cancel()
        coverUrl = url
        coverView?.setImageDrawable(null)
        coverView?.background = GradientDrawable(GradientDrawable.Orientation.TL_BR, intArrayOf(
            Color.rgb(227, 236, 247),
            Color.rgb(154, 171, 194),
            Color.rgb(23, 32, 43),
        )).apply { cornerRadius = dp(11).toFloat() }
        if (url.isNullOrBlank()) return
        val normalized = normalizeCoverUrl(url)
        coverCache.get(normalized)?.let {
            coverView?.setImageBitmap(it)
            return
        }
        coverJob = scope?.launch {
            val bytes = withContext(Dispatchers.IO) { RemoteImages.fetchBytes(normalized) }
            val bitmap = bytes?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }
            if (bitmap != null && coverUrl == url && active) {
                coverCache.put(normalized, bitmap)
                coverView?.setImageBitmap(bitmap)
            }
        }
    }

    private fun normalizeCoverUrl(raw: String): String {
        val https = raw.replaceFirst("http://", "https://")
        return if (https.contains('?')) "$https&param=200y200" else "$https?param=200y200"
    }

    private fun toggleFavorite() {
        val song = currentSong ?: return
        val bridge = playback
        if (bridge == null) {
            toast("收藏服务未就绪")
            return
        }
        scope?.launch {
            bridge.toggleFavorite(song)
                .onSuccess { liked ->
                    favoriteButton?.text = if (liked) "已收藏" else "收藏"
                    favoriteButton?.setTextColor(
                        if (liked) Color.rgb(132, 255, 208) else Color.argb(180, 207, 227, 246),
                    )
                    toast(if (liked) "已收藏到网易云" else "已取消收藏")
                }
                .onFailure { toast(it.message ?: "收藏失败") }
        }
    }

    private fun shareSong(song: RecognizedSong) {
        val context = root?.context ?: return
        val text = "${song.title} - ${song.artists}\nhttps://music.163.com/song?id=${song.id}"
        val intent = Intent(Intent.ACTION_SEND).apply {
            type = "text/plain"
            putExtra(Intent.EXTRA_TEXT, text)
        }
        runCatching {
            context.startActivity(Intent.createChooser(intent, "分享歌曲").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }
    }

    private fun openNetease(song: RecognizedSong) {
        val context = root?.context ?: return
        val intent = Intent(Intent.ACTION_VIEW, Uri.parse("https://music.163.com/song?id=${song.id}")).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        runCatching { context.startActivity(intent) }
    }

    private fun showHistory() {
        val context = root?.context ?: return
        if (listeningView?.visibility == View.VISIBLE) {
            toast("先取消当前识别")
            return
        }
        resultView?.visibility = View.GONE
        listeningView?.visibility = View.GONE
        searchView?.visibility = View.GONE
        historyPanel?.visibility = View.VISIBLE
        subtitleView?.text = "最近识别"
        historyRows?.removeAllViews()
        val entries = RecognitionHistory.list(context).take(6)
        if (entries.isEmpty()) {
            historyRows?.addView(TextView(context).apply {
                text = "还没有识别记录"
                setTextColor(Color.argb(140, 196, 218, 240))
                textSize = 10f
                gravity = Gravity.CENTER
                setPadding(0, dp(18), 0, dp(18))
            })
            return
        }
        entries.forEach { entry ->
            historyRows?.addView(TextView(context).apply {
                text = entry.title + "\n" + entry.artists
                setTextColor(Color.argb(220, 234, 247, 255))
                textSize = 10f
                setPadding(dp(9), dp(7), dp(9), dp(7))
                background = GradientDrawable().apply {
                    cornerRadius = dp(8).toFloat()
                    setColor(Color.argb(14, 255, 255, 255))
                }
                setOnClickListener { showResult(entry.toSong()) }
            }, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                bottomMargin = dp(5)
            })
        }
    }

    private fun playCurrent() {
        val song = currentSong ?: return
        val bridge = playback
        if (bridge == null) {
            toast("播放服务未就绪")
            return
        }
        playButton?.isEnabled = false
        searchButton?.isEnabled = false
        scope?.launch {
            val outcome = bridge.play(song)
            playButton?.isEnabled = true
            searchButton?.isEnabled = true
            if (outcome.started) {
                toast(if (outcome.trial) "正在播放试听片段：${outcome.title}" else "正在播放：${outcome.title}")
                close()
            } else {
                toast(outcome.message ?: "没有可播放版本，帮你搜索")
                searchVersions(song)
            }
        }
    }

    private fun playOnline(online: OnlineSong) {
        val bridge = playback ?: return
        scope?.launch {
            val outcome = bridge.playOnline(online)
            if (outcome.started) {
                toast(if (outcome.trial) "正在播放试听片段：${outcome.title}" else "正在播放：${outcome.title}")
                close()
            } else {
                toast(outcome.message ?: "播放失败")
            }
        }
    }

    private fun searchVersions(song: RecognizedSong) {
        val bridge = playback
        if (bridge == null) {
            toast("搜索服务未就绪")
            return
        }
        currentSong = song
        resultView?.visibility = View.GONE
        listeningView?.visibility = View.GONE
        searchView?.visibility = View.VISIBLE
        searchRows?.removeAllViews()
        subtitleView?.text = "正在搜索可播放版本"
        searchRows?.addView(TextView(root?.context).apply {
            text = "正在搜索…"
            setTextColor(Color.argb(120, 196, 218, 240))
            textSize = 9.5f
            setPadding(0, dp(12), 0, dp(12))
            gravity = Gravity.CENTER
        })
        scope?.launch {
            val songs = bridge.search(song)
            if (!active) return@launch
            searchRows?.removeAllViews()
            if (songs.isEmpty()) {
                searchRows?.addView(TextView(root?.context).apply {
                    text = "没搜到可播放版本"
                    setTextColor(Color.argb(150, 196, 218, 240))
                    textSize = 10f
                    gravity = Gravity.CENTER
                    setPadding(0, dp(14), 0, dp(14))
                })
                return@launch
            }
            songs.forEach { online ->
                searchRows?.addView(TextView(root?.context).apply {
                    text = online.title + "\n" + listOf(online.artist, online.album).filter { it.isNotBlank() }.joinToString(" · ")
                    setTextColor(Color.argb(225, 234, 247, 255))
                    textSize = 10.5f
                    setPadding(dp(10), dp(8), dp(10), dp(8))
                    background = GradientDrawable().apply {
                        cornerRadius = dp(9).toFloat()
                        setColor(Color.argb(16, 255, 255, 255))
                    }
                    setOnClickListener { playOnline(online) }
                }, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                    bottomMargin = dp(6)
                })
            }
        }
    }

    private fun toast(message: String) {
        val context = root?.context ?: return
        runCatching { Toast.makeText(context, message, Toast.LENGTH_SHORT).show() }
    }

    private fun showResult(song: RecognizedSong) {
        currentSong = song
        listeningView?.visibility = View.GONE
        searchView?.visibility = View.GONE
        historyPanel?.visibility = View.GONE
        resultView?.visibility = View.VISIBLE
        root?.context?.let { RecognitionHistory.record(it, song) }
        subtitleView?.text = "已找到这首歌"
        resultTitle?.text = song.title
        resultArtist?.text = if (song.artists.isBlank()) "未知歌手" else song.artists
        resultAlbum?.text = buildList {
            if (song.album.isNotBlank() && song.album != song.title) add(song.album)
            add("网易云音乐")
        }.joinToString(" · ")
        favoriteButton?.text = if (playback?.isLiked(song.id) == true) "已收藏" else "收藏"
        favoriteButton?.setTextColor(
            if (playback?.isLiked(song.id) == true) Color.rgb(132, 255, 208)
            else Color.argb(180, 207, 227, 246),
        )
        loadCover(song.coverUrl)
        FloatingBallFace.happy()
    }

    private fun showError(message: String) {
        listeningView?.visibility = View.VISIBLE
        resultView?.visibility = View.GONE
        searchView?.visibility = View.GONE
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
        InternalAudioCapture.cancel()
        timerJob?.cancel()
        timerJob = null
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
        coverView = null
        coverUrl = null
        coverJob?.cancel()
        coverJob = null
        playButton = null
        searchButton = null
        searchView = null
        searchRows = null
        favoriteButton = null
        historyPanel = null
        historyRows = null
        currentSong = null
        playback = null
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
