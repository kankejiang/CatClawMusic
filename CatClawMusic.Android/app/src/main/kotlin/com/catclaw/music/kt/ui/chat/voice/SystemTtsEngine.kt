package com.catclaw.music.kt.ui.chat.voice

import android.content.Context
import android.content.Intent
import android.os.Handler
import android.os.Looper
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import dagger.hilt.android.qualifiers.ApplicationContext
import java.util.Locale
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * Android 系统 TTS：不在 APK 里带模型，直接使用设备已安装的语音引擎。
 *
 * 兼容性处理（真机上「系统语音合成不可用」的常见来源）：
 *  - 默认引擎没初始化成功：依次尝试系统里其他引擎，而不是一次失败就判死；
 *  - 首次冷启动慢：默认引擎给 10s，其他引擎各给 5s；
 *  - 只有英文数据：明确提示安装中文语音包，而不是笼统说没有引擎；
 *  - Android 11+ 包可见性：Manifest 声明 TTS_SERVICE 查询，getEngines 才拿得到列表。
 *
 * 创建 TextToSpeech 统一投到主线程，初始化等待仍在 IO 线程，不阻塞 UI。
 */
@Singleton
class SystemTtsEngine @Inject constructor(
    @ApplicationContext private val context: Context,
) : VoiceTts {

    private val lock = Any()

    @Volatile
    private var tts: TextToSpeech? = null

    @Volatile
    private var stopped = false

    @Volatile
    private var currentLatch: CountDownLatch? = null

    @Volatile
    private var lastError: String? = null

    override suspend fun speak(text: String): Result<Unit> = withContext(Dispatchers.IO) {
        if (text.isBlank()) return@withContext Result.success(Unit)
        stopped = false
        val engine = ensureEngine()
            ?: return@withContext Result.failure(
                IllegalStateException(lastError ?: "系统语音合成不可用，请检查系统 TTS 设置"),
            )

        val latch = CountDownLatch(1)
        currentLatch = latch
        var error: String? = null
        engine.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
            override fun onStart(utteranceId: String?) = Unit

            override fun onDone(utteranceId: String?) {
                latch.countDown()
            }

            @Deprecated("Deprecated in Java")
            override fun onError(utteranceId: String?) {
                error = "系统语音合成失败"
                latch.countDown()
            }

            override fun onError(utteranceId: String?, errorCode: Int) {
                error = "系统语音合成失败（$errorCode）"
                latch.countDown()
            }

            override fun onStop(utteranceId: String?, interrupted: Boolean) {
                error = "系统语音合成已停止"
                latch.countDown()
            }
        })

        val requestId = UUID.randomUUID().toString()
        val queued = engine.speak(text, TextToSpeech.QUEUE_FLUSH, null, requestId)
        if (queued != TextToSpeech.SUCCESS) {
            currentLatch = null
            return@withContext Result.failure(IllegalStateException("系统语音合成无法开始"))
        }
        val finished = latch.await(120, TimeUnit.SECONDS)
        currentLatch = null
        if (!finished) return@withContext Result.failure(IllegalStateException("系统语音合成超时"))
        if (stopped) return@withContext Result.failure(IllegalStateException("系统语音合成已停止"))
        error?.let { return@withContext Result.failure(IllegalStateException(it)) }
        Result.success(Unit)
    }

    private fun ensureEngine(): TextToSpeech? {
        tts?.let { return it }
        synchronized(lock) {
            tts?.let { return it }
            lastError = null
            @Suppress("DEPRECATION")
            val engines = runCatching {
                context.packageManager.queryIntentServices(
                    Intent("android.intent.action.TTS_SERVICE"),
                    0,
                ).mapNotNull { it.serviceInfo?.packageName }
            }.getOrNull().orEmpty().distinct()
            // null = 系统默认引擎；再逐个尝试列表里的其他引擎，避免默认引擎损坏时直接失败。
            val candidates = buildList<String?> {
                add(null)
                addAll(engines)
            }.distinct()

            var sawMissingChinese = false
            for (candidate in candidates) {
                val engine = initEngine(candidate) ?: continue
                val language = setChineseLanguage(engine)
                if (language == null) {
                    sawMissingChinese = true
                    runCatching { engine.shutdown() }
                    continue
                }
                tts = engine
                return engine
            }

            lastError = when {
                engines.isEmpty() && candidates.size == 1 ->
                    "系统没有安装 TTS 引擎；请安装/启用系统语音引擎，或在 AI 设置里切回 Edge 在线语音"
                sawMissingChinese ->
                    "系统语音引擎缺少中文语音数据；请安装中文语音包，或在 AI 设置里切回 Edge 在线语音"
                else ->
                    "系统语音引擎初始化失败；请检查系统 TTS 默认引擎，或在 AI 设置里切回 Edge 在线语音"
            }
            return null
        }
    }

    private fun initEngine(engineName: String?): TextToSpeech? {
        val ready = CountDownLatch(1)
        val created = CountDownLatch(1)
        var status = TextToSpeech.ERROR
        var engine: TextToSpeech? = null

        // 部分 ROM 的引擎要求 TextToSpeech 在主线程创建；初始化等待仍在调用线程。
        Handler(Looper.getMainLooper()).post {
            engine = runCatching {
                if (engineName == null) {
                    TextToSpeech(context) { s ->
                        status = s
                        ready.countDown()
                    }
                } else {
                    TextToSpeech(context, { s ->
                        status = s
                        ready.countDown()
                    }, engineName)
                }
            }.getOrNull()
            created.countDown()
        }

        if (!created.await(5, TimeUnit.SECONDS)) return null
        val instance = engine ?: return null
        val timeout = if (engineName == null) 10L else 5L
        val initialized = ready.await(timeout, TimeUnit.SECONDS)
        if (!initialized || status != TextToSpeech.SUCCESS) {
            runCatching { instance.shutdown() }
            return null
        }
        return instance
    }

    /** 返回 null 表示引擎没有可用的中文；兼容返回 LANG_AVAILABLE / LANG_COUNTRY_* 的引擎。 */
    private fun setChineseLanguage(engine: TextToSpeech): Int? {
        val locales = listOf(Locale.SIMPLIFIED_CHINESE, Locale.CHINA, Locale.CHINESE)
        for (locale in locales) {
            val result = runCatching { engine.setLanguage(locale) }.getOrDefault(TextToSpeech.LANG_NOT_SUPPORTED)
            if (result >= TextToSpeech.LANG_AVAILABLE) {
                runCatching { engine.setSpeechRate(1.0f) }
                return result
            }
        }
        return null
    }

    override fun stop() {
        stopped = true
        currentLatch?.countDown()
        runCatching { tts?.stop() }
    }

    override fun release() {
        stop()
        synchronized(lock) {
            runCatching { tts?.shutdown() }
            tts = null
            lastError = null
        }
    }
}
