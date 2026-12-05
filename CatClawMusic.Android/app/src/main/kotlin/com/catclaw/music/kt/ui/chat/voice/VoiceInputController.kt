package com.catclaw.music.kt.ui.chat.voice

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Handler
import android.os.Looper
import com.k2fsa.sherpa.onnx.FeatureConfig
import com.k2fsa.sherpa.onnx.OnlineModelConfig
import com.k2fsa.sherpa.onnx.OnlineRecognizer
import com.k2fsa.sherpa.onnx.OnlineRecognizerConfig
import com.k2fsa.sherpa.onnx.OnlineTransducerModelConfig
import kotlin.math.sqrt
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 语音听写：麦克风 → sherpa-onnx 流式识别 → 文字回填输入框。
 *
 * 交互抄 DSH Go（`输入框为空时发送键变麦克风，点它说话，文字填进输入框，检查后再发送`）：
 *  - 用户点麦克风才开始，点停止/静音自动结束，不会后台偷录；
 *  - 部分结果实时回填，用户在输入框里确认后自己按发送；
 *  - 音频只在本机内存里过一遍，不上传。
 *
 * 线程模型：识别在独立线程跑（AudioRecord 阻塞读），回调统一 post 到主线程，
 * 组合侧只管把文字塞进 state，不直接碰识别器。
 */
class VoiceInputController(
    private val modelManager: VoiceModelManager,
) {

    private val main = Handler(Looper.getMainLooper())

    @Volatile
    private var recognizer: OnlineRecognizer? = null

    @Volatile
    private var worker: Thread? = null

    @Volatile
    private var stopRequested = false

    @Volatile
    private var cancelRequested = false

    var isListening: Boolean = false
        private set

    val isModelLoaded: Boolean get() = recognizer != null

    /** 加载识别器。模型 30MB / 4 个文件，首次加载约 1 秒，放 IO 线程。 */
    suspend fun prepare(): Result<Unit> = withContext(Dispatchers.IO) {
        if (recognizer != null) return@withContext Result.success(Unit)
        if (!modelManager.state.value.isReady) {
            return@withContext Result.failure(IllegalStateException("语音模型未下载"))
        }
        runCatching {
            val config = OnlineRecognizerConfig(
                featConfig = FeatureConfig(sampleRate = SAMPLE_RATE, featureDim = 80),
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
                // 说完停一下自动收尾（和 DSH Go 的「说完再检查发送」一致）
                enableEndpoint = true,
                decodingMethod = "greedy_search",
                maxActivePaths = 4,
            )
            // 传 null AssetManager = 用 newFromFile 走绝对路径（模型是运行时下载到 filesDir 的）
            recognizer = OnlineRecognizer(null, config)
        }
    }

    /** 开始一次听写。回调都在主线程。 */
    fun start(
        onPartial: (String) -> Unit,
        onVolume: (Float) -> Unit,
        onFinished: (String) -> Unit,
        onError: (String) -> Unit,
    ) {
        val engine = recognizer
        if (engine == null) {
            onError("语音模型未加载")
            return
        }
        if (isListening) return
        isListening = true
        stopRequested = false
        cancelRequested = false

        worker = Thread({
            var record: AudioRecord? = null
            var stream: com.k2fsa.sherpa.onnx.OnlineStream? = null
            var lastPartial = ""
            try {
                @SuppressLint("MissingPermission") // 调用方已申请 RECORD_AUDIO
                val recorder = AudioRecord(
                    MediaRecorder.AudioSource.VOICE_RECOGNITION,
                    SAMPLE_RATE,
                    AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT,
                    // 100ms 一帧：够小，部分结果够快；够大，不会频繁唤醒
                    SAMPLE_RATE / 10 * 2 * 4,
                )
                record = recorder
                if (recorder.state != AudioRecord.STATE_INITIALIZED) {
                    throw IllegalStateException("麦克风不可用")
                }
                stream = engine.createStream("")
                recorder.startRecording()

                val samples = ShortArray(SAMPLE_RATE / 10)
                val floats = FloatArray(samples.size)
                while (!stopRequested) {
                    val n = recorder.read(samples, 0, samples.size)
                    if (n <= 0) {
                        if (n == AudioRecord.ERROR_INVALID_OPERATION ||
                            n == AudioRecord.ERROR_BAD_VALUE
                        ) {
                            break
                        }
                        continue
                    }
                    var energy = 0.0
                    for (i in 0 until n) {
                        val f = samples[i] / 32768f
                        floats[i] = f
                        energy += (f * f).toDouble()
                    }
                    val rms = sqrt(energy / n).toFloat()
                    main.post { onVolume(rms.coerceIn(0f, 1f)) }

                    stream.acceptWaveform(floats, SAMPLE_RATE)
                    while (engine.isReady(stream)) engine.decode(stream)
                    val partial = engine.getResult(stream).text
                    if (partial != lastPartial) {
                        lastPartial = partial
                        main.post { onPartial(partial) }
                    }
                    if (engine.isEndpoint(stream)) {
                        // 静音到端点：自动收尾（用户也可以提前点停止）
                        stopRequested = true
                    }
                }

                runCatching { recorder.stop() }
                stream.inputFinished()
                while (engine.isReady(stream)) engine.decode(stream)
                val finalText = engine.getResult(stream).text
                stream.release()
                stream = null
                val result = finalText.ifBlank { lastPartial }
                if (!cancelRequested) {
                    main.post { onFinished(result.trim()) }
                }
            } catch (t: Throwable) {
                if (!cancelRequested) {
                    main.post { onError(t.message ?: "录音失败") }
                }
            } finally {
                isListening = false
                runCatching { record?.stop() }
                runCatching { record?.release() }
                runCatching { stream?.release() }
            }
        }, "voice-dictation").apply {
            isDaemon = true
            start()
        }
    }

    /** 用户点停止：读到最后一点音频再返回最终文本 */
    fun stop() {
        stopRequested = true
    }

    /** 取消（返回键/关聊天/切走）：丢弃这一次识别，不回调最终文本 */
    fun cancel() {
        cancelRequested = true
        stopRequested = true
    }

    fun release() {
        cancel()
        runCatching { worker?.join(600) }
        worker = null
        runCatching { recognizer?.release() }
        recognizer = null
    }

    private companion object {
        const val SAMPLE_RATE = 16000
    }
}
