package com.catclaw.music.kt.ui.chat.voice

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.audiofx.AcousticEchoCanceler
import android.media.audiofx.AudioEffect
import android.media.audiofx.NoiseSuppressor
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import com.k2fsa.sherpa.onnx.FeatureConfig
import com.k2fsa.sherpa.onnx.OnlineModelConfig
import com.k2fsa.sherpa.onnx.OnlineRecognizer
import com.k2fsa.sherpa.onnx.OnlineRecognizerConfig
import com.k2fsa.sherpa.onnx.OnlineStream
import com.k2fsa.sherpa.onnx.OnlineTransducerModelConfig
import java.util.ArrayDeque
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 通话麦克风：直接按 DSH Go 的 `CallCapture` 思路实现。
 *
 * 和普通听写的区别：
 *  - 全程只开一次 AudioRecord，不做「每轮 start/stop」，所以轮次之间没有开麦空窗；
 *  - 用 VOICE_COMMUNICATION + AcousticEchoCanceler/NoiseSuppressor，通话时能压掉自己的回声；
 *  - SpeechGate 做端点，保留说话前 300ms 预录，第一句不会被吞；
 *  - 说的时候把预录和当前帧喂给 sherpa，实时字幕；停在 hangover 后整段收尾；
 *  - 播放 TTS 时 gate 自动提高阈值，用户插话会被识别成 overPlayback。
 */
internal class CallSpeechCapture(
    private val modelManager: VoiceModelManager,
) {
    interface Listener {
        fun onSpeechStart(overPlayback: Boolean)
        fun onPartial(text: String)
        fun onLevel(level: Float)
        fun onUtterance(text: String, durationMs: Int)
        fun onError(message: String)
    }

    private val main = Handler(Looper.getMainLooper())

    @Volatile
    private var recognizer: OnlineRecognizer? = null

    @Volatile
    private var record: AudioRecord? = null

    @Volatile
    private var thread: Thread? = null

    @Volatile
    private var running = false

    @Volatile
    private var playing = false

    @Volatile
    private var gate: SpeechGate? = null

    @Volatile
    var bargeIn: Boolean = true

    @Volatile
    var pause: TurnPause = TurnPause.NORMAL
        set(value) {
            field = value
            gate?.let { synchronized(it) { it.pause = value } }
        }

    private var effects = mutableListOf<AudioEffect>()
    private var session = 0

    var echoCancelled = false
        private set

    suspend fun prepare(): Result<Unit> = withContext(Dispatchers.IO) {
        if (recognizer != null) return@withContext Result.success(Unit)
        if (!modelManager.state.value.isReady) {
            return@withContext Result.failure(IllegalStateException("语音模型未下载"))
        }
        runCatching {
            val config = OnlineRecognizerConfig(
                featConfig = FeatureConfig(sampleRate = RATE, featureDim = 80),
                modelConfig = OnlineModelConfig(
                    transducer = OnlineTransducerModelConfig(
                        encoder = modelManager.encoderPath(),
                        decoder = modelManager.decoderPath(),
                        joiner = modelManager.joinerPath(),
                    ),
                    tokens = modelManager.tokensPath(),
                    numThreads = 2,
                    provider = "cpu",
                ),
                // 端点交给 SpeechGate；sherpa 自己再 endpoint 会提前截断一句话。
                enableEndpoint = false,
                decodingMethod = "greedy_search",
                maxActivePaths = 4,
            )
            recognizer = OnlineRecognizer(null, config)
        }
    }

    @SuppressLint("MissingPermission") // 调用方已经拿到 RECORD_AUDIO
    fun start(listener: Listener): Boolean {
        stop()
        val r = runCatching {
            AudioRecord(
                MediaRecorder.AudioSource.VOICE_COMMUNICATION,
                RATE,
                AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_16BIT,
                maxOf(
                    AudioRecord.getMinBufferSize(RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT),
                    RATE / 5 * 2,
                ),
            )
        }.getOrNull() ?: return false
        if (r.state != AudioRecord.STATE_INITIALIZED) {
            runCatching { r.release() }
            return false
        }
        echoCancelled = false
        if (runCatching { AcousticEchoCanceler.isAvailable() }.getOrDefault(false)) {
            runCatching { AcousticEchoCanceler.create(r.audioSessionId) }.getOrNull()?.let { effect ->
                effects += effect
                echoCancelled = runCatching {
                    effect.setEnabled(true) == AudioEffect.SUCCESS && effect.enabled
                }.getOrDefault(false)
            }
        }
        if (runCatching { NoiseSuppressor.isAvailable() }.getOrDefault(false)) {
            runCatching { NoiseSuppressor.create(r.audioSessionId) }.getOrNull()?.let { effect ->
                effects += effect
                runCatching { effect.setEnabled(true) }
            }
        }
        val g = SpeechGate(echoCancelled, pause)
        if (playing) g.setPlaying(true, SystemClock.elapsedRealtime())
        val started = runCatching { r.startRecording() }.isSuccess &&
            r.recordingState == AudioRecord.RECORDSTATE_RECORDING
        if (!started) {
            releaseEffects()
            runCatching { r.release() }
            return false
        }
        record = r
        gate = g
        running = true
        val mine = ++session
        thread = Thread({ capture(r, g, mine, listener) }, "catclaw-call-capture").also { it.start() }
        return true
    }

    /** TTS 开始/结束；播放期间 gate 更严，减少把自己的声音当成用户。 */
    fun setPlaying(on: Boolean) {
        playing = on
        val g = gate ?: return
        synchronized(g) { g.setPlaying(on, SystemClock.elapsedRealtime()) }
    }

    private fun capture(
        r: AudioRecord,
        g: SpeechGate,
        mine: Int,
        listener: Listener,
    ) {
        val frame = ShortArray((RATE * SpeechGate.FRAME_MS / 1000).toInt())
        val floats = FloatArray(frame.size)
        val preroll = ArrayDeque<ShortArray>()
        var filled = 0
        var stream: OnlineStream? = null
        var utteranceFrames = 0
        var lastPartial = ""
        var lastLevelAt = 0L

        fun post(block: () -> Unit) {
            main.post { if (mine == session && running) block() }
        }

        fun feed(target: OnlineStream, samples: ShortArray) {
            for (i in samples.indices) floats[i] = samples[i] / 32768f
            target.acceptWaveform(floats, RATE)
            val engine = recognizer ?: return
            while (engine.isReady(target)) engine.decode(target)
        }

        try {
            while (running) {
                val n = r.read(frame, filled, frame.size - filled)
                if (!running) break
                if (n < 0) {
                    post { listener.onError("麦克风读取失败") }
                    break
                }
                filled += n
                if (filled < frame.size) continue
                filled = 0

                val now = SystemClock.elapsedRealtime()
                val level = SpeechGate.levelOf(frame, frame.size)
                val over = playing
                val edge = synchronized(g) { g.consume(level, now) }
                if (now - lastLevelAt >= 60) {
                    lastLevelAt = now
                    val shown = ((level + 60.0) / 50.0).coerceIn(0.0, 1.0).toFloat()
                    post { listener.onLevel(shown) }
                }

                when {
                    edge == SpeechGate.Edge.START && (!over || bargeIn) -> {
                        stream?.release()
                        stream = recognizer?.createStream("") ?: break
                        utteranceFrames = 0
                        for (old in preroll) {
                            feed(stream, old)
                            utteranceFrames++
                        }
                        feed(stream, frame)
                        utteranceFrames++
                        lastPartial = ""
                        post { listener.onSpeechStart(over) }
                    }
                    stream != null -> {
                        feed(stream, frame)
                        utteranceFrames++
                        val text = recognizer?.getResult(stream)?.text.orEmpty()
                        if (text != lastPartial && text.isNotBlank()) {
                            lastPartial = text
                            post { listener.onPartial(text) }
                        }
                        if (edge == SpeechGate.Edge.END || utteranceFrames * SpeechGate.FRAME_MS >= MAX_MS) {
                            stream.inputFinished()
                            val engine = recognizer
                            if (engine != null) while (engine.isReady(stream)) engine.decode(stream)
                            val finalText = engine?.getResult(stream)?.text.orEmpty()
                                .ifBlank { lastPartial }
                                .trim()
                            runCatching { stream.release() }
                            stream = null
                            val ms = (utteranceFrames * SpeechGate.FRAME_MS).toInt()
                            post { listener.onUtterance(finalText, ms) }
                        }
                    }
                }

                if (stream == null) {
                    val slot = if (preroll.size == PREROLL_FRAMES) preroll.removeFirst() else ShortArray(frame.size)
                    frame.copyInto(slot)
                    preroll.addLast(slot)
                }
            }
        } catch (_: Throwable) {
            post { listener.onError("麦克风异常") }
        } finally {
            runCatching { stream?.release() }
            frame.fill(0)
            preroll.clear()
        }
    }

    fun stop() {
        session++
        running = false
        val r = record ?: return
        record = null
        gate = null
        runCatching { r.stop() }
        val t = thread
        thread = null
        runCatching { t?.join(JOIN_MS) }
        releaseEffects()
        runCatching { r.release() }
    }

    fun release() {
        stop()
        runCatching { recognizer?.release() }
        recognizer = null
    }

    private fun releaseEffects() {
        for (effect in effects) runCatching { effect.release() }
        effects = mutableListOf()
    }

    private companion object {
        const val RATE = 16_000
        const val JOIN_MS = 500L
        const val PREROLL_FRAMES = 15 // 300 ms
        const val MAX_MS = 110_000
    }
}
