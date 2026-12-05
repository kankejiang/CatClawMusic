package com.catclaw.music.kt.ui.chat.voice

import android.content.Context
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.net.HttpURLConnection
import java.net.URL
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

/**
 * 离线语音识别模型：下载、校验、删除。
 *
 * 抄 DSH Go 的做法（`设置 › 语音 › 语音模型的下载`）：模型**不进 APK**，首次使用时下载；
 * 引擎同样是 sherpa-onnx 的 streaming zipformer（int8，Apache-2.0）。
 *
 * 模型就是 DSH Go 用的那个：**中英双语 streaming zipformer（2023-02-20，int8）**，
 * 见 DSH Go APK 里的 `streaming-asr-model-APACHE-2.0.txt`，int8 合计约 198MB。
 * 之前用过 14M 中文小模型（约 30MB）但不支持英文、识别率也低，这里换回大模型；
 * 旧目录会在 init 里清掉，不会白占 30MB。
 *
 * 下载源用 `hf-mirror.com`（HuggingFace 镜像）：原站 huggingface.co 在当前网络不可达。
 * 支持断点续传（HTTP Range / 206）与重定向（镜像返回 302/307）。
 */
@Singleton
class VoiceModelManager @Inject constructor(
    @ApplicationContext private val context: Context,
) {

    enum class Status { MISSING, DOWNLOADING, READY, FAILED }

    data class State(
        val status: Status = Status.MISSING,
        val progress: Float = 0f,
        val receivedBytes: Long = 0L,
        val totalBytes: Long = TOTAL_BYTES,
        val error: String? = null,
    ) {
        val isReady: Boolean get() = status == Status.READY
        val isDownloading: Boolean get() = status == Status.DOWNLOADING
    }

    data class ModelFile(val name: String, val expectedBytes: Long) {
        fun url(relativeTo: String): String = relativeTo + name
    }

    companion object {
        /** 与 DSH Go 同一条模型线（sherpa-onnx streaming zipformer int8）。 */
        const val MODEL_BASE =
            "https://hf-mirror.com/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/resolve/main/"

        val FILES = listOf(
            ModelFile("encoder-epoch-99-avg-1.int8.onnx", 181_895_032L),
            ModelFile("decoder-epoch-99-avg-1.int8.onnx", 13_091_040L),
            ModelFile("joiner-epoch-99-avg-1.int8.onnx", 3_228_404L),
            ModelFile("tokens.txt", 56_317L),
        )
        val TOTAL_BYTES: Long = FILES.sumOf { it.expectedBytes }
    }

    private val dir = File(context.filesDir, "voice-asr/zh-en-2023-02-20")

    init {
        // 换模型时清掉上一版下载的中文小模型（约 30MB），用户不会看到「模型已就绪」但文件是旧的
        runCatching { File(context.filesDir, "voice-asr/zh-14m").deleteRecursively() }
    }
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var job: Job? = null

    private val _state = MutableStateFlow(readState())
    val state: StateFlow<State> = _state.asStateFlow()

    fun refresh() {
        if (job?.isActive != true) _state.value = readState()
    }

    /** 开始/继续下载。已完整下载的文件会跳过，半截文件按 Range 续传。 */
    fun download() {
        if (job?.isActive == true) return
        job = scope.launch {
            dir.mkdirs()
            try {
                FILES.forEachIndexed { index, file ->
                    val dst = File(dir, file.name)
                    val doneBefore = FILES.take(index).sumOf { f ->
                        minOf(File(dir, f.name).length(), f.expectedBytes)
                    }
                    if (dst.length() == file.expectedBytes) {
                        publishProgress(doneBefore + file.expectedBytes)
                        return@forEachIndexed
                    }
                    downloadFile(file, dst) { written ->
                        publishProgress(doneBefore + written)
                    }
                }
                val complete = FILES.all { File(dir, it.name).length() == it.expectedBytes }
                _state.value = if (complete) {
                    readState()
                } else {
                    State(Status.FAILED, error = "模型文件不完整")
                }
            } catch (e: CancellationException) {
                _state.value = readState()
                throw e
            } catch (t: Throwable) {
                _state.value = State(
                    status = Status.FAILED,
                    progress = readProgress(),
                    receivedBytes = readReceived(),
                    error = t.message ?: "下载失败",
                )
            }
        }
    }

    fun cancelDownload() {
        job?.cancel()
        job = null
        _state.value = readState()
    }

    fun delete() {
        job?.cancel()
        job = null
        dir.deleteRecursively()
        _state.value = State(Status.MISSING, receivedBytes = 0L)
    }

    fun encoderPath(): String = File(dir, FILES[0].name).absolutePath
    fun decoderPath(): String = File(dir, FILES[1].name).absolutePath
    fun joinerPath(): String = File(dir, FILES[2].name).absolutePath
    fun tokensPath(): String = File(dir, FILES[3].name).absolutePath

    private fun publishProgress(received: Long) {
        val clamped = received.coerceIn(0L, TOTAL_BYTES)
        _state.value = State(
            status = Status.DOWNLOADING,
            progress = (clamped.toFloat() / TOTAL_BYTES).coerceIn(0f, 1f),
            receivedBytes = clamped,
            totalBytes = TOTAL_BYTES,
        )
    }

    private fun readReceived(): Long = FILES.sumOf { f ->
        minOf(File(dir, f.name).length(), f.expectedBytes)
    }

    private fun readProgress(): Float =
        (readReceived().toFloat() / TOTAL_BYTES).coerceIn(0f, 1f)

    private fun readState(): State {
        val complete = FILES.all { File(dir, it.name).length() == it.expectedBytes }
        val received = readReceived()
        return if (complete) {
            State(Status.READY, progress = 1f, receivedBytes = TOTAL_BYTES, totalBytes = TOTAL_BYTES)
        } else {
            State(Status.MISSING, progress = readProgress(), receivedBytes = received, totalBytes = TOTAL_BYTES)
        }
    }

    private fun downloadFile(file: ModelFile, dst: File, onProgress: (Long) -> Unit) {
        val tmp = File(dst.parentFile, dst.name + ".part")
        var existing = if (tmp.isFile) tmp.length() else 0L
        if (existing > file.expectedBytes) {
            tmp.delete()
            existing = 0L
        }
        if (existing == file.expectedBytes) {
            if (!tmp.renameTo(dst)) {
                dst.delete()
                if (!tmp.renameTo(dst)) throw IOException("无法写入 ${file.name}")
            }
            return
        }

        var url = URL(file.url(MODEL_BASE))
        var redirects = 0
        val conn: HttpURLConnection
        while (true) {
            val c = url.openConnection() as HttpURLConnection
            c.connectTimeout = 20_000
            c.readTimeout = 30_000
            c.instanceFollowRedirects = false
            c.setRequestProperty("User-Agent", "CatClawMusic-ASR/1.0")
            if (existing > 0L) c.setRequestProperty("Range", "bytes=$existing-")
            val code = c.responseCode
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                val location = c.getHeaderField("Location") ?: throw IOException("下载重定向缺少地址")
                c.disconnect()
                url = URL(url, location)
                redirects++
                if (redirects > 6) throw IOException("下载重定向次数过多")
                continue
            }
            if (code == 416 && existing > 0L) {
                // 续传位置失效：删掉半截文件从头来
                c.disconnect()
                tmp.delete()
                existing = 0L
                continue
            }
            if (code !in 200..299) throw IOException("HTTP $code（${file.name}）")
            conn = c
            break
        }

        val append = existing > 0L && conn.responseCode == 206
        try {
            RandomAccessFile(tmp, "rw").use { raf ->
                if (append) raf.seek(existing) else raf.setLength(0L)
                var written = if (append) existing else 0L
                conn.inputStream.use { input ->
                    val buffer = ByteArray(256 * 1024)
                    while (true) {
                        val n = input.read(buffer)
                        if (n <= 0) break
                        raf.write(buffer, 0, n)
                        written += n
                        onProgress(written)
                    }
                }
                raf.fd.sync()
            }
        } finally {
            conn.disconnect()
        }

        if (tmp.length() != file.expectedBytes) {
            throw IOException("${file.name} 大小不对（${tmp.length()} / ${file.expectedBytes}）")
        }
        if (!tmp.renameTo(dst)) {
            dst.delete()
            if (!tmp.renameTo(dst)) throw IOException("无法写入 ${file.name}")
        }
    }
}
