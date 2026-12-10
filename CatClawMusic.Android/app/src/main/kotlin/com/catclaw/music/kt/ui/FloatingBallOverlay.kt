package com.catclaw.music.kt.ui

import android.Manifest
import android.animation.ValueAnimator
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.PixelFormat
import android.graphics.drawable.AnimatedImageDrawable
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowManager
import android.view.animation.DecelerateInterpolator
import android.widget.ImageView
import android.widget.Toast
import com.catclaw.music.kt.MainActivity
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.repository.library.LibraryRepository
import com.catclaw.music.kt.data.lyrics.OverlayPermission
import com.catclaw.music.kt.ui.chat.voice.EdgeTtsEngine
import com.catclaw.music.kt.ui.chat.voice.SystemTtsEngine
import com.catclaw.music.kt.ui.chat.voice.TtsEngineKind
import com.catclaw.music.kt.ui.chat.voice.TtsSettingsStore
import com.catclaw.music.kt.ui.chat.voice.VoiceInputController
import com.catclaw.music.kt.ui.chat.voice.VoiceModelManager
import com.catclaw.music.kt.ui.chat.voice.VoiceTts
import com.catclaw.music.kt.service.RecognitionPlayback
import dagger.hilt.EntryPoint
import dagger.hilt.InstallIn
import dagger.hilt.android.EntryPointAccessors
import dagger.hilt.components.SingletonComponent
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.roundToInt
import kotlin.math.hypot

@EntryPoint
@InstallIn(SingletonComponent::class)
internal interface FloatingBallDeps {
    fun playerController(): PlayerController
    fun voiceModelManager(): VoiceModelManager
    fun libraryRepository(): LibraryRepository
    fun ttsSettingsStore(): TtsSettingsStore
    fun recognitionPlayback(): RecognitionPlayback
}

/**
 * 全局悬浮球（SYSTEM_ALERT_WINDOW）。
 *
 * 应用内不再另挂一颗 Compose 球；前台/后台都由这一个窗口承载，
 * 只用经典 View + AnimatedImageDrawable，避免 ComposeView 在无 Activity 的
 * WindowManager 里依赖 ViewTreeLifecycleOwner 带来的启动崩溃。
 */
internal object FloatingBallOverlay {
    private const val SIZE_DP = 46
    private const val MARGIN_DP = 6

    private var view: ImageView? = null
    private var params: WindowManager.LayoutParams? = null
    private var windowManager: WindowManager? = null
    private var appContext: Context? = null
    private var faceRes = 0
    private var faceOnLeft: Boolean? = null
    private var touching = false
    private var scope: CoroutineScope? = null
    private var player: PlayerController? = null
    private var snapAnimator: ValueAnimator? = null
    private val handler = Handler(Looper.getMainLooper())
    private var longPressRunnable: Runnable? = null
    private var voiceController: VoiceInputController? = null
    private var vcPrepared = false
    private var menuOpen = false
    private var editing = false
    private var latestVoiceText = ""
    private var pendingSend = false
    private var replyTts: VoiceTts? = null

    fun attach(context: Context) {
        appContext = context.applicationContext
        FloatingBallPreferences.attach(context)
    }

    /** 全局球进入前台也保持显示。 */
    fun onAppForeground() {
        val context = appContext ?: return
        FloatingBallPreferences.attach(context)
        if (FloatingBallPreferences.enabled.value && OverlayPermission.granted(context)) {
            safeShow(context)
            if (view != null) FloatingBallFace.cute()
        }
    }

    fun onAppBackground() {
        val context = appContext ?: return
        FloatingBallPreferences.attach(context)
        if (FloatingBallPreferences.enabled.value && OverlayPermission.granted(context)) {
            safeShow(context)
        }
    }

    /** 设置开关或权限回执后调用；只受开关和权限控制。 */
    fun refresh(context: Context) {
        val app = context.applicationContext
        appContext = app
        FloatingBallPreferences.attach(app)
        if (FloatingBallPreferences.enabled.value && OverlayPermission.granted(app)) {
            safeShow(app)
        } else {
            hide()
        }
    }

    /** 悬浮球是附加能力；任何窗口异常都不能把 App 启动链路带崩。 */
    private fun safeShow(context: Context) {
        runCatching { show(context) }
            .onFailure {
                com.catclaw.music.kt.core.diagnostic.AppLog.w("FloatingBall", "show failed", it)
                hide()
            }
    }

    fun hide() {
        SongRecognitionOverlay.close(immediate = true)
        FloatingReplyBubble.close(immediate = true)
        replyTts = null
        FloatingAssistantLauncher.setVoiceReplyListener(null)
        if (menuOpen) {
            menuOpen = false
            pendingSend = false
                voiceController?.cancel()
            FloatingVoiceRadialMenu.close()
            view?.alpha = 1f
        }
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
        runCatching {
            (current.drawable as? AnimatedImageDrawable)?.stop()
            windowManager?.removeView(current)
        }
        scope?.cancel()
        scope = null
        player = null
        view = null
        params = null
        faceOnLeft = null
    }

    private fun show(context: Context) {
        if (view != null) return
        if (!OverlayPermission.granted(context)) return
        val app = context.applicationContext
        appContext = app
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        val density = app.resources.displayMetrics.density
        val size = (SIZE_DP * density).roundToInt()
        val margin = (MARGIN_DP * density).roundToInt()
        val screenW = app.resources.displayMetrics.widthPixels
        val screenH = app.resources.displayMetrics.heightPixels
        val image = ImageView(app).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            setBackgroundColor(Color.TRANSPARENT)
            contentDescription = "Yuki 悬浮球，单击随机表情，长按语音"
        }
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
                ?: (screenH * 0.66f).roundToInt().coerceIn(margin, maxY)
        }
        attachTouch(image, lp, app, size, margin)
        val added = runCatching { wm.addView(image, lp) }.isSuccess
        if (!added) return
        windowManager = wm
        view = image
        params = lp
        val playerApi = runCatching {
            EntryPointAccessors.fromApplication(app, FloatingBallDeps::class.java).playerController()
        }.getOrNull()
        player = playerApi
        if (playerApi != null) {
            scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate).also { jobScope ->
                jobScope.launch {
                    combine(playerApi.state, FloatingBallFace.mood) { state, explicit ->
                        explicit ?: if (state.isPlaying) EvaMoods.MUSIC else null
                    }.collect { refreshFace(app, image, lp) }
                }
                jobScope.launch {
                    while (isActive) {
                        delay(12_000)
                        if (!touching && FloatingBallFace.mood.value == null && !playerApi.state.value.isPlaying) {
                            FloatingBallFace.randomVariation()
                        }
                    }
                }
            }
        }
        val deps = runCatching {
            EntryPointAccessors.fromApplication(app, FloatingBallDeps::class.java)
        }.getOrNull()
        if (deps != null) {
            val vc = VoiceInputController(deps.voiceModelManager())
            voiceController = vc
            scope?.launch {
                vcPrepared = vc.prepare().isSuccess
            }
        }
        FloatingBallFace.connecting()
        handler.postDelayed({ FloatingBallFace.cute() }, 700L)
        refreshFace(app, image, lp)
    }

    private fun attachTouch(
        image: ImageView,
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
        var pressed = false
        fun cancelLongPress() {
            longPressRunnable?.let { handler.removeCallbacks(it) }
            longPressRunnable = null
        }
        image.setOnTouchListener { _, event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    downRawX = event.rawX
                    downRawY = event.rawY
                    startX = lp.x
                    startY = lp.y
                    moved = false
                    longPressed = false
                    pressed = true
                    touching = true
                    cancelLongPress()
                    val runnable = Runnable {
                        if (pressed && !moved) {
                            longPressed = true
                            image.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                            startVoiceMenu(context, lp, size)
                        }
                    }
                    longPressRunnable = runnable
                    handler.postDelayed(runnable, 480L)
                    true
                }

                MotionEvent.ACTION_MOVE -> {
                    if (menuOpen) {
                        FloatingVoiceRadialMenu.updateSelection(event.rawX, event.rawY)
                        return@setOnTouchListener true
                    }
                    val dx = event.rawX - downRawX
                    val dy = event.rawY - downRawY
                    if (!moved && (abs(dx) > slop || abs(dy) > slop)) {
                        moved = true
                        cancelLongPress()
                    }
                    if (moved && !longPressed) {
                        val metrics = context.resources.displayMetrics
                        lp.x = (startX + dx.roundToInt())
                            .coerceIn(margin, (metrics.widthPixels - size - margin).coerceAtLeast(margin))
                        lp.y = (startY + dy.roundToInt())
                            .coerceIn(margin, (metrics.heightPixels - size - margin).coerceAtLeast(margin))
                        runCatching { windowManager?.updateViewLayout(image, lp) }
                        refreshFace(context, image, lp)
                    }
                    true
                }

                MotionEvent.ACTION_UP -> {
                    pressed = false
                    touching = false
                    cancelLongPress()
                    if (menuOpen) {
                        finishVoiceMenu()
                        longPressed = false
                        return@setOnTouchListener true
                    }
                    if (!longPressed) {
                        if (moved) {
                            snapToEdge(image, lp, context, size, margin)
                        } else {
                            FloatingBallFace.randomEmotion()
                        }
                    }
                    longPressed = false
                    true
                }

                MotionEvent.ACTION_CANCEL -> {
                    pressed = false
                    touching = false
                    cancelLongPress()
                    if (menuOpen) {
                        menuOpen = false
                        pendingSend = false
                        view?.alpha = 1f
                        voiceController?.cancel()
                        FloatingVoiceRadialMenu.close()
                    }
                    longPressed = false
                    true
                }

                else -> false
            }
        }
    }

    private fun startVoiceMenu(context: Context, lp: WindowManager.LayoutParams, size: Int) {
        val metrics = context.resources.displayMetrics
        val anchorX = lp.x + size / 2
        val anchorY = lp.y + size / 2
        val onLeft = ballOnLeft(lp, metrics.widthPixels)
        menuOpen = true
        latestVoiceText = ""
        pendingSend = false
        SongRecognitionOverlay.close(immediate = true)
        FloatingReplyBubble.close(immediate = true)
        FloatingAssistantLauncher.setVoiceReplyListener(null)
        view?.alpha = 0f
        FloatingBallFace.listen()
        FloatingVoiceRadialMenu.show(context, anchorX, anchorY, onLeft)
        player?.state?.value?.isPlaying?.let { FloatingVoiceRadialMenu.setPlaying(it) }

        if (ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            FloatingVoiceRadialMenu.setTranscript("需要麦克风权限：请先在应用里允许录音")
            return
        }
        val vc = voiceController
        if (vc == null) {
            FloatingVoiceRadialMenu.setTranscript("语音引擎还没准备好")
            return
        }
        if (vc.isModelLoaded) {
            startVoiceListening(vc)
        } else {
            FloatingVoiceRadialMenu.setTranscript("正在准备语音…")
            scope?.launch {
                val ok = vc.prepare().isSuccess
                if (!ok) {
                    FloatingVoiceRadialMenu.setTranscript("语音模型未下载，请到设置 › 语音里下载")
                } else if (menuOpen) {
                    startVoiceListening(vc)
                }
            }
        }
    }

    private fun startVoiceListening(vc: VoiceInputController) {
        if (!menuOpen || vc.isListening) return
        appContext?.let { FloatingBallOverlayService.startForVoice(it) }
        latestVoiceText = ""
        FloatingVoiceRadialMenu.setTranscript("正在听…")
        vc.start(
            onPartial = { partial ->
                if (menuOpen) {
                    FloatingVoiceRadialMenu.setTranscript(partial.ifBlank { "正在听…" })
                }
            },
            onVolume = { },
            onFinished = { text ->
                latestVoiceText = text
                if (menuOpen) {
                    FloatingVoiceRadialMenu.setTranscript(text.ifBlank { "没听清，松开取消" })
                }
                if (pendingSend) {
                    pendingSend = false
                    if (text.isNotBlank()) sendVoiceText(text) else toast("没听清，再说一次")
                }
            },
            onError = { message ->
                latestVoiceText = ""
                if (menuOpen) {
                    FloatingVoiceRadialMenu.setTranscript("语音不可用：$message")
                }
            },
        )
    }

    private fun finishVoiceMenu() {
        if (!menuOpen) return
        val action = FloatingVoiceRadialMenu.selectedAction()
        val currentText = latestVoiceText
        menuOpen = false
        view?.alpha = 1f
        FloatingVoiceRadialMenu.close()
        appContext?.let { FloatingBallOverlayService.sync(it) }
        FloatingBallFace.randomEmotion()
        when (action) {
            null -> {
                if (currentText.isNotBlank()) {
                    sendVoiceText(currentText)
                } else {
                    pendingSend = true
                    val vc = voiceController
                    if (vc?.isListening == true) {
                        vc.stop()
                    } else {
                        pendingSend = false
                        toast("没听清，再说一次")
                    }
                }
            }
            RadialAction.CANCEL -> {
                voiceController?.cancel()
                appContext?.let { FloatingBallOverlayService.sync(it) }
                toast("已取消")
            }
            RadialAction.EDIT -> {
                voiceController?.cancel()
                appContext?.let { FloatingBallOverlayService.sync(it) }
                showVoiceEditor(currentText)
            }
            RadialAction.PREVIOUS -> {
                voiceController?.cancel()
                player?.previous()
            }
            RadialAction.PLAY_PAUSE -> {
                voiceController?.cancel()
                player?.togglePlayPause()
            }
            RadialAction.NEXT -> {
                voiceController?.cancel()
                player?.next()
            }
            RadialAction.FAVORITE -> {
                voiceController?.cancel()
                toggleFavorite()
            }
            RadialAction.RECOGNIZE -> {
                voiceController?.cancel()
                openSongRecognition()
            }
        }
    }

    private fun sendVoiceText(text: String) {
        val context = appContext ?: return
        // 球保持显示；先在球旁边挂一个等待气泡，再把话送进聊天。
        showReplyBubble(context, text)
        FloatingAssistantLauncher.setVoiceReplyListener { reply ->
            handler.post {
                if (reply.isBlank()) {
                    FloatingReplyBubble.showReply("我在，刚才没生成回复。")
                } else {
                    FloatingReplyBubble.showReply(reply)
                }
            }
        }
        FloatingAssistantLauncher.sendVoiceText(text)
        FloatingBallOverlayService.sync(context)
    }

    private fun showReplyBubble(context: Context, userText: String) {
        val lp = params ?: return
        val size = view?.width ?: (46 * context.resources.displayMetrics.density).roundToInt()
        val onLeft = ballOnLeft(lp, context.resources.displayMetrics.widthPixels)
        val tts = runCatching {
            val deps = EntryPointAccessors.fromApplication(context.applicationContext, FloatingBallDeps::class.java)
            val store = deps.ttsSettingsStore()
            if (store.engine.value == TtsEngineKind.SYSTEM) SystemTtsEngine(context.applicationContext)
            else EdgeTtsEngine(context.applicationContext)
        }.getOrNull()
        if (tts == null) {
            FloatingBallFace.happy()
            return
        }
        replyTts = tts
        FloatingBallFace.happy()
        FloatingReplyBubble.show(
            context = context,
            anchorX = lp.x + size / 2,
            anchorY = lp.y + size / 2,
            ballOnLeft = onLeft,
            userText = userText,
            ttsEngine = tts,
            onClosed = {
                replyTts = null
                FloatingAssistantLauncher.setVoiceReplyListener(null)
                FloatingBallFace.randomEmotion()
            },
        )
    }

    /** 「编辑」直接在当前悬浮层弹输入框，不打开聊天页。 */
    private fun showVoiceEditor(initial: String) {
        val context = appContext ?: return
        editing = true
        view?.alpha = 0f
        FloatingVoiceRadialMenu.showEditor(
            context = context,
            initial = initial,
            onSend = { text ->
                editing = false
                view?.alpha = 1f
                sendVoiceText(text)
            },
            onCancel = {
                editing = false
                view?.alpha = 1f
                FloatingBallOverlayService.sync(context)
            },
        )
    }

    private fun toggleFavorite() {
        val context = appContext ?: return
        val songId = player?.state?.value?.currentSong?.id ?: run {
            toast("当前没有播放歌曲")
            return
        }
        val repo = runCatching {
            EntryPointAccessors.fromApplication(context, FloatingBallDeps::class.java).libraryRepository()
        }.getOrNull() ?: return
        scope?.launch {
            runCatching { repo.toggleFavorite(songId) }
                .onSuccess { toast("收藏状态已切换") }
                .onFailure { toast("收藏失败") }
        }
    }

    private fun openSongRecognition() {
        val context = appContext ?: return
        FloatingReplyBubble.close(immediate = true)
        SongRecognitionOverlay.show(context) {
            handler.post { FloatingBallFace.randomEmotion() }
        }
    }

    private fun toast(text: String) {
        val context = appContext ?: return
        runCatching { Toast.makeText(context, text, Toast.LENGTH_SHORT).show() }
    }

    private fun snapToEdge(image: ImageView, lp: WindowManager.LayoutParams, context: Context, size: Int, margin: Int) {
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
                refreshFace(context, image, lp)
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

    private fun ballOnLeft(lp: WindowManager.LayoutParams, screenW: Int): Boolean = lp.x + lp.width / 2 < screenW / 2

    /** 临时表情 > 播放中音乐表情 > 按左右位置待机。 */
    private fun refreshFace(context: Context, image: ImageView, lp: WindowManager.LayoutParams) {
        val explicit = FloatingBallFace.mood.value
        val playing = player?.state?.value?.isPlaying == true
        val onLeft = ballOnLeft(lp, context.resources.displayMetrics.widthPixels)
        val mood = explicit ?: if (playing) EvaMoods.MUSIC else EvaMoods.IDLE
        loadFace(context, image, mood, onLeft)
    }

    private fun loadFace(context: Context, image: ImageView, mood: EvaMood, onLeft: Boolean) {
        val res = mood.res
        val targetScale = if (onLeft) 1f else -1f
        image.scaleX = targetScale
        if (res == faceRes && faceOnLeft == onLeft && image.drawable != null) return
        faceRes = res
        faceOnLeft = onLeft
        runCatching {
            (image.drawable as? AnimatedImageDrawable)?.stop()
            val drawable = ImageDecoder.decodeDrawable(ImageDecoder.createSource(context.resources, res))
            (drawable as? AnimatedImageDrawable)?.apply {
                repeatCount = AnimatedImageDrawable.REPEAT_INFINITE
                start()
            }
            image.setImageDrawable(drawable)
        }
    }

    private fun openChat(context: Context, startVoice: Boolean) {
        val intent = Intent(context, MainActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            putExtra(MainActivity.EXTRA_OPEN_CHAT, true)
            if (startVoice) putExtra(MainActivity.EXTRA_START_VOICE, true)
        }
        runCatching { context.startActivity(intent) }
    }
}