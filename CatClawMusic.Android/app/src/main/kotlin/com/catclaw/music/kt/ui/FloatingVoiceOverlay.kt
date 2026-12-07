package com.catclaw.music.kt.ui

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.AnimatedImageDrawable
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.Space
import android.widget.TextView
import android.widget.Toast
import androidx.core.content.ContextCompat
import com.catclaw.music.kt.MainActivity
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.ai.AgentService
import com.catclaw.music.kt.di.FloatingVoiceAgent
import com.catclaw.music.kt.ui.chat.voice.EdgeTtsEngine
import com.catclaw.music.kt.ui.chat.voice.SystemTtsEngine
import com.catclaw.music.kt.ui.chat.voice.TtsEngineKind
import com.catclaw.music.kt.ui.chat.voice.TtsSettingsStore
import com.catclaw.music.kt.ui.chat.voice.VoiceInputController
import com.catclaw.music.kt.ui.chat.voice.VoiceModelManager
import com.catclaw.music.kt.ui.chat.voice.VoiceTts
import dagger.hilt.EntryPoint
import dagger.hilt.InstallIn
import dagger.hilt.android.EntryPointAccessors
import dagger.hilt.components.SingletonComponent
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

@EntryPoint
@InstallIn(SingletonComponent::class)
internal interface FloatingVoiceDeps {
    fun voiceModelManager(): VoiceModelManager
    @FloatingVoiceAgent
    fun agentService(): AgentService
    fun ttsSettingsStore(): TtsSettingsStore
}

/**
 * 应用外长按后铺满屏幕的语音悬浮窗。
 *
 * 不是 Activity：TYPE_APPLICATION_OVERLAY 全屏窗口，半透明底，下面的其他 App 仍然可见。
 * 录音、识别、Agent、TTS 全部在这层窗口里完成，不跳回猫爪音乐。
 */
internal object FloatingVoiceOverlay {
    private const val PANEL_ALPHA = 0xE6

    private val handler = Handler(Looper.getMainLooper())
    private var context: Context? = null
    private var windowManager: WindowManager? = null
    private var params: WindowManager.LayoutParams? = null
    private var root: FrameLayout? = null
    private var statusText: TextView? = null
    private var titleText: TextView? = null
    private var bodyText: TextView? = null
    private var sticker: ImageView? = null
    private var primary: TextView? = null
    private var secondary: TextView? = null
    private var hint: TextView? = null

    private var controller: VoiceInputController? = null
    private var tts: VoiceTts? = null
    private var scope: CoroutineScope? = null
    private var deps: FloatingVoiceDeps? = null
    private var listening = false
    private var busy = false

    fun show(context: Context) {
        if (root != null) return
        val app = context.applicationContext
        this.context = app
        // 麦克风前台服务应在前台开启；这里再做一次 best-effort（后台启动失败会被系统拒绝，不崩）。
        FloatingBallOverlayService.startForVoice(app)
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return
        windowManager = wm
        val deps = EntryPointAccessors.fromApplication(app, FloatingVoiceDeps::class.java)
        this.deps = deps
        scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val panel = buildPanel(app)
        root = panel
        val lp = WindowManager.LayoutParams(
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
                WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            if (android.os.Build.VERSION.SDK_INT >= 31) {
                layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
            }
        }
        params = lp
        val added = runCatching { wm.addView(panel, lp) }.isSuccess
        if (!added) {
            root = null
            return
        }
        FloatingBallOverlay.hide()
        panel.isFocusableInTouchMode = true
        panel.requestFocus()
        panel.setOnKeyListener { _, keyCode, event ->
            if (keyCode == KeyEvent.KEYCODE_BACK && event.action == KeyEvent.ACTION_UP) {
                close()
                true
            } else {
                false
            }
        }
        prepareAndListen()
    }

    private fun buildPanel(context: Context): FrameLayout {
        val density = context.resources.displayMetrics.density
        fun dp(value: Int): Int = (value * density).roundToInt()
        val root = FrameLayout(context).apply {
            // 半透明窗：下面 App 依然能透出来，但正文保持可读。
            background = GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                intArrayOf(
                    Color.argb(PANEL_ALPHA, 8, 13, 21),
                    Color.argb(0xD9, 5, 9, 15),
                ),
            )
        }
        val column = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(24), dp(64), dp(24), dp(28))
        }
        root.addView(
            column,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT,
            ),
        )

        val statusRow = LinearLayout(context).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val dot = View(context).apply {
            background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(Color.rgb(70, 214, 135))
            }
        }
        statusRow.addView(dot, LinearLayout.LayoutParams(dp(6), dp(6)).apply { marginEnd = dp(7) })
        statusText = TextView(context).apply {
            text = "正在准备…"
            setTextColor(Color.argb(0xC0, 225, 235, 244))
            textSize = 11.5f
        }
        statusRow.addView(statusText)
        column.addView(statusRow, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        column.addView(Space(context), LinearLayout.LayoutParams(1, dp(28)))

        titleText = TextView(context).apply {
            text = "正在听你说…"
            setTextColor(Color.WHITE)
            textSize = 26f
            typeface = Typeface.DEFAULT_BOLD
            includeFontPadding = false
        }
        column.addView(titleText)
        column.addView(Space(context), LinearLayout.LayoutParams(1, dp(10)))

        bodyText = TextView(context).apply {
            text = "把想说的说完，点一下结束并发送"
            setTextColor(Color.argb(0xA8, 218, 228, 238))
            textSize = 12.5f
            maxLines = 4
            ellipsize = android.text.TextUtils.TruncateAt.END
        }
        column.addView(bodyText)

        column.addView(Space(context), LinearLayout.LayoutParams(1, 0, 1f))

        sticker = ImageView(context).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            setBackgroundColor(Color.TRANSPARENT)
        }
        column.addView(
            sticker,
            LinearLayout.LayoutParams(dp(286), dp(286)).apply { gravity = Gravity.CENTER_HORIZONTAL },
        )

        column.addView(Space(context), LinearLayout.LayoutParams(1, 0, 1f))

        val buttons = LinearLayout(context).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
        }
        secondary = overlayButton(context, "取消", primary = false).also {
            it.setOnClickListener {
                if (listening) controller?.cancel()
                close()
            }
            buttons.addView(it, LinearLayout.LayoutParams(0, dp(52), 1f).apply { marginEnd = dp(10) })
        }
        primary = overlayButton(context, "结束并发送", primary = true).also {
            it.setOnClickListener {
                if (busy) return@setOnClickListener
                if (listening) {
                    statusText?.text = "正在结束…"
                    controller?.stop()
                } else {
                    prepareAndListen()
                }
            }
            buttons.addView(it, LinearLayout.LayoutParams(0, dp(52), 1f))
        }
        column.addView(buttons, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))

        hint = TextView(context).apply {
            text = "半透明悬浮窗 · 不离开当前应用"
            setTextColor(Color.argb(0x70, 220, 230, 240))
            textSize = 9.5f
            gravity = Gravity.CENTER
        }
        column.addView(hint, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(12)
        })
        return root
    }

    private fun overlayButton(context: Context, label: String, primary: Boolean): TextView {
        val density = context.resources.displayMetrics.density
        val shape = GradientDrawable().apply {
            cornerRadius = 26f * density
            setColor(if (primary) Color.argb(0x2E, 255, 255, 255) else Color.argb(0x18, 255, 255, 255))
            setStroke((1f * density).roundToInt(), Color.argb(0x2A, 255, 255, 255))
        }
        return TextView(context).apply {
            text = label
            gravity = Gravity.CENTER
            setTextColor(Color.argb(0xF0, 240, 246, 252))
            textSize = 13.5f
            background = shape
            isClickable = true
            isFocusable = true
        }
    }

    private fun prepareAndListen() {
        if (root == null || busy) return
        val app = context ?: return
        val manager = deps?.voiceModelManager() ?: return
        if (ContextCompat.checkSelfPermission(app, Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            renderGate(
                title = "需要麦克风权限",
                body = "请先在猫爪音乐中允许录音，再回来长按悬浮球。",
                action = "打开应用授权",
            )
            return
        }
        if (!manager.state.value.isReady) {
            renderGate(
                title = "语音模型未下载",
                body = "请先在猫爪音乐 AI 设置里下载本地语音模型，再回来长按。",
                action = "打开应用下载",
            )
            return
        }
        val c = controller ?: VoiceInputController(manager).also { controller = it }
        val s = scope ?: return
        listening = false
        busy = false
        renderListening("正在准备…", "正在准备语音识别…")
        s.launch {
            val prepared = c.prepare()
            if (root == null) return@launch
            if (prepared.isFailure) {
                renderError(prepared.exceptionOrNull()?.message.orEmpty().ifBlank { "语音识别不可用" })
                return@launch
            }
            listening = true
            renderListening("正在听你说…", "把想说的说完，点一下结束并发送")
            c.start(
                onPartial = { text ->
                    handler.post {
                        if (root != null) {
                            bodyText?.text = text.ifBlank { "正在听你说…" }
                        }
                    }
                },
                onVolume = {},
                onFinished = { finalText ->
                    handler.post {
                        if (root == null) return@post
                        listening = false
                        val text = finalText.trim()
                        if (text.isEmpty()) {
                            renderError("没有听清，再说一次吧")
                        } else {
                            askAi(text)
                        }
                    }
                },
                onError = { message ->
                    handler.post {
                        if (root != null) {
                            listening = false
                            renderError(message)
                        }
                    }
                },
            )
        }
    }

    private fun askAi(text: String) {
        val agent = deps?.agentService() ?: return
        val s = scope ?: return
        busy = true
        renderThinking(text)
        s.launch {
            val reply = runCatching {
                agent.tryLocalCommand(text)?.content
                    ?: agent.sendMessage(text).content
            }.getOrElse { "连接失败：${it.message.orEmpty()}" }
            if (root == null) return@launch
            busy = false
            renderReply(reply)
            speak(reply)
        }
    }

    private fun speak(text: String) {
        if (text.isBlank()) return
        val app = context ?: return
        val store = deps?.ttsSettingsStore() ?: return
        val engine = tts ?: run {
            val e = if (store.engine.value == TtsEngineKind.SYSTEM) SystemTtsEngine(app) else EdgeTtsEngine(app)
            tts = e
            e
        }
        scope?.launch { runCatching { engine.speak(text) } }
    }

    private fun renderListening(title: String, body: String) {
        statusText?.text = "正在听 · 点一下结束发送"
        titleText?.text = title
        bodyText?.text = body
        primary?.text = "结束并发送"
        secondary?.text = "取消"
        loadSticker(if (FloatingBallPreferences.systemEnabled.value) R.drawable.eva_listen_left else R.drawable.eva_listen_right)
    }

    private fun renderThinking(text: String) {
        statusText?.text = "已收到 · 正在想"
        titleText?.text = "Yuki 正在想…"
        bodyText?.text = "“$text”"
        primary?.text = "请稍候"
        secondary?.text = "取消"
        loadSticker(R.drawable.eva_connecting)
    }

    private fun renderReply(text: String) {
        statusText?.text = "Yuki · 点一下继续"
        titleText?.text = "Yuki"
        bodyText?.text = text
        primary?.text = "继续"
        secondary?.text = "关闭"
        loadSticker(R.drawable.eva_happy)
    }

    private fun renderError(message: String) {
        busy = false
        statusText?.text = "出了点问题"
        titleText?.text = "没听清"
        bodyText?.text = message
        primary?.text = "重试"
        secondary?.text = "关闭"
        loadSticker(R.drawable.eva_connecting)
    }

    private fun renderGate(title: String, body: String, action: String) {
        busy = true
        statusText?.text = "需要先准备一下"
        titleText?.text = title
        bodyText?.text = body
        primary?.text = action
        secondary?.text = "关闭"
        loadSticker(R.drawable.eva_connecting)
        primary?.setOnClickListener {
            openAppForSetup()
            close()
        }
    }

    private fun loadSticker(res: Int) {
        val app = context ?: return
        val image = sticker ?: return
        runCatching {
            (image.drawable as? AnimatedImageDrawable)?.stop()
            val drawable = ImageDecoder.decodeDrawable(ImageDecoder.createSource(app.resources, res))
            (drawable as? AnimatedImageDrawable)?.apply {
                repeatCount = AnimatedImageDrawable.REPEAT_INFINITE
                start()
            }
            image.setImageDrawable(drawable)
        }
    }

    private fun close() {
        if (root == null) return
        scope?.cancel()
        scope = null
        controller?.release()
        controller = null
        tts?.release()
        tts = null
        runCatching {
            (sticker?.drawable as? AnimatedImageDrawable)?.stop()
            windowManager?.removeView(root)
        }
        root = null
        params = null
        listening = false
        busy = false
        val app = context
        context = null
        deps = null
        if (app != null) {
            FloatingBallOverlay.refresh(app)
            FloatingBallOverlayService.sync(app)
        }
    }

    private fun openAppForSetup() {
        val app = context ?: return
        val intent = Intent(app, MainActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            putExtra(MainActivity.EXTRA_OPEN_CHAT, true)
            putExtra(MainActivity.EXTRA_START_VOICE, true)
        }
        runCatching { app.startActivity(intent) }
    }
}
