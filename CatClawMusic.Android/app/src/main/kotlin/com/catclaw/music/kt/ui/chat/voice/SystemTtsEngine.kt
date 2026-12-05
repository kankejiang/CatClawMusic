package com.catclaw.music.kt.ui.chat.voice

import android.content.Context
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
 * Android 系统 TTS：不在 APK 里带模型，也不需要额外下载，直接使用设备已安装的语音引擎。
 *
 * 与 Edge 的区别：
 *  - 完全离线、不花流量，但音色取决于用户装了什么引擎（讯飞语记、VoxEngine、小米语音等）；
 *  - 部分 ROM 没有 TTS 引擎或没有中文数据，这时会在通话里返回明确的失败原因。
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

    override suspend fun speak(text: String): Result<Unit> = withContext(Dispatchers.IO) {
        if (text.isBlank()) return@withContext Result.success(Unit)
        stopped = false
        val engine = ensureEngine()
            ?: return@withContext Result.failure(IllegalStateException("系统语音合成不可用，请安装 TTS 引擎"))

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
            val ready = CountDownLatch(1)
            var status = TextToSpeech.ERROR
            val engine = TextToSpeech(context) { s ->
                status = s
                ready.countDown()
            }
            val initialized = ready.await(8, TimeUnit.SECONDS)
            if (!initialized || status != TextToSpeech.SUCCESS) {
                runCatching { engine.shutdown() }
                return null
            }
            val lang = engine.setLanguage(Locale.SIMPLIFIED_CHINESE)
            if (lang == TextToSpeech.LANG_MISSING_DATA || lang == TextToSpeech.LANG_NOT_SUPPORTED) {
                runCatching { engine.shutdown() }
                return null
            }
            tts = engine
            return engine
        }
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
        }
    }
}
