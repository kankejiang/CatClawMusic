package com.catclaw.music.kt.ui.chat.voice

import android.content.Context
import android.media.AudioAttributes
import android.media.MediaPlayer
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.text.SimpleDateFormat
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.TimeZone
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString

/**
 * 微软 Edge「大声朗读」在线 TTS：免费、无需 API Key、中文音色自然。
 *
 * 语音通话的「说」这一半；识别仍用本机 sherpa-onnx ASR。
 * 协议是 Edge 浏览器 Read Aloud 的 WebSocket 通道：
 *   - 握手带 Sec-MS-GEC v2 令牌（见 [EdgeGec]）；
 *   - 先发 speech.config，再发 SSML；
 *   - 服务端以二进制帧分块返回 MP3，Path:turn.end 表示结束；
 *   - 通过 MediaPlayer 播放临时 MP3。
 *
 * 不把合成模型打进 APK，也不依赖系统 TTS 引擎，体积和首句延迟都比离线方案小。
 */
@Singleton
class EdgeTtsEngine @Inject constructor(
    @ApplicationContext private val context: Context,
) : VoiceTts {

    override suspend fun speak(text: String): Result<Unit> =
        speak(text, DEFAULT_VOICE, "+0%")

    private val client = OkHttpClient.Builder()
        .connectTimeout(12, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .build()

    @Volatile
    private var currentPlayer: MediaPlayer? = null

    @Volatile
    private var stopped = false

    suspend fun speak(
        text: String,
        voice: String = DEFAULT_VOICE,
        rate: String = "+0%",
    ): Result<Unit> = withContext(Dispatchers.IO) {
        if (text.isBlank()) return@withContext Result.success(Unit)
        stopped = false
        val chunks = splitForSpeech(text)
        runCatching {
            chunks.forEach { chunk ->
                if (stopped) return@runCatching
                val mp3 = synthesizeWithRetry(chunk, voice, rate)
                if (mp3.isEmpty()) throw IllegalStateException("语音合成返回空音频")
                if (stopped) return@runCatching
                playMp3(mp3)
            }
        }
    }

    override fun stop() {
        stopped = true
        val player = currentPlayer
        currentPlayer = null
        runCatching {
            player?.stop()
            player?.release()
        }
    }

    override fun release() {
        stop()
    }

    private fun synthesizeWithRetry(text: String, voice: String, rate: String): ByteArray {
        var lastError = "语音合成失败"
        repeat(2) { attempt ->
            val result = synthesizeOnce(text, voice, rate)
            if (result.isSuccess) return result.getOrThrow()
            val failure = result.exceptionOrNull()
            lastError = failure?.message ?: lastError
            // 403 通常只是本机时间偏差超过 5 分钟；用服务端 Date 校正后再试一次。
            if (attempt == 0 && failure is EdgeHandshakeException && failure.statusCode == 403) {
                failure.serverDate?.let { date ->
                    val server = runCatching {
                        ZonedDateTime.parse(date, DateTimeFormatter.RFC_1123_DATE_TIME).toEpochSecond()
                    }.getOrNull()
                    if (server != null) {
                        EdgeGec.adjustClockSkew(server - System.currentTimeMillis() / 1000.0)
                    }
                }
            }
        }
        throw IllegalStateException(lastError)
    }

    private fun synthesizeOnce(text: String, voice: String, rate: String): Result<ByteArray> {
        val connectionId = UUID.randomUUID().toString().replace("-", "")
        val token = EdgeGec.generateSecMsGec(System.currentTimeMillis())
        val url = "$WSS_URL?TrustedClientToken=$TRUSTED_CLIENT_TOKEN" +
            "&ConnectionId=$connectionId" +
            "&Sec-MS-GEC=$token" +
            "&Sec-MS-GEC-Version=$SEC_MS_GEC_VERSION"

        val request = Request.Builder()
            .url(url)
            .header("Pragma", "no-cache")
            .header("Cache-Control", "no-cache")
            .header("Origin", ORIGIN)
            .header("User-Agent", USER_AGENT)
            .header("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8")
            .header("Cookie", "muid=${UUID.randomUUID().toString().replace("-", "").uppercase(Locale.US)};")
            .build()

        val audio = ByteArrayOutputStream()
        val latch = CountDownLatch(1)
        var socket: WebSocket? = null
        var error: Throwable? = null
        var handshakeFailure: EdgeHandshakeException? = null

        val listener = object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                webSocket.send(configMessage())
                webSocket.send(ssmlMessage(text, voice, rate))
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                if (text.contains("Path:turn.end")) {
                    latch.countDown()
                } else if (text.contains("Path:error")) {
                    error = IllegalStateException("语音合成服务返回错误")
                    latch.countDown()
                }
            }

            override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                val data = bytes.toByteArray()
                if (data.size < 2) return
                val headerLength = ((data[0].toInt() and 0xff) shl 8) or (data[1].toInt() and 0xff)
                if (headerLength <= 0 || headerLength + 2 > data.size) return
                val header = String(data, 2, headerLength, Charsets.US_ASCII)
                if (!header.contains("Path:audio")) return
                audio.write(data, 2 + headerLength, data.size - 2 - headerLength)
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                val code = response?.code ?: 0
                if (code == 403) {
                    handshakeFailure = EdgeHandshakeException(code, response?.header("Date"))
                } else {
                    error = t
                }
                latch.countDown()
            }
        }

        socket = client.newWebSocket(request, listener)
        val finished = latch.await(30, TimeUnit.SECONDS)
        runCatching { socket?.close(1000, null) }
        if (!finished) return Result.failure(IllegalStateException("语音合成超时"))
        handshakeFailure?.let { return Result.failure(it) }
        error?.let { return Result.failure(it) }
        val bytes = audio.toByteArray()
        if (bytes.isEmpty()) return Result.failure(IllegalStateException("语音合成没有返回音频"))
        return Result.success(bytes)
    }

    private fun configMessage(): String {
        val json = """{"context":{"synthesis":{"audio":{"metadataoptions":{"sentenceBoundaryEnabled":"false","wordBoundaryEnabled":"false"},"outputFormat":"$OUTPUT_FORMAT"}}}}"""
        return "X-Timestamp:${httpDate()}\r\n" +
            "Content-Type:application/json; charset=utf-8\r\n" +
            "Path:speech.config\r\n\r\n" +
            json + "\r\n"
    }

    private fun ssmlMessage(text: String, voice: String, rate: String): String {
        val ssml = "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='zh-CN'>" +
            "<voice name='${escapeXml(voice)}'>" +
            "<prosody rate='${escapeXml(rate)}' pitch='+0Hz' volume='+0%'>" +
            escapeXml(text) +
            "</prosody></voice></speak>"
        return "X-RequestId:${UUID.randomUUID().toString().replace("-", "")}\r\n" +
            "Content-Type:application/ssml+xml\r\n" +
            "X-Timestamp:${httpDate()}\r\n" +
            "Path:ssml\r\n\r\n" +
            ssml
    }

    private fun playMp3(bytes: ByteArray) {
        val file = File(context.cacheDir, "edge-tts-${UUID.randomUUID()}.mp3")
        try {
            FileOutputStream(file).use { it.write(bytes) }
            val player = MediaPlayer()
            currentPlayer = player
            player.setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                    .build(),
            )
            player.setDataSource(file.absolutePath)
            player.prepare()
            player.start()
            // duration 在部分 MP3 上会返回 -1；此时按 isPlaying 等待，最长 120 秒兜底
            val duration = runCatching { player.duration }.getOrDefault(0)
            val waitMs = if (duration in 1..120_000) duration.toLong() else 120_000L
            val deadline = System.currentTimeMillis() + waitMs
            while (!stopped && System.currentTimeMillis() < deadline) {
                val playing = runCatching { player.isPlaying }.getOrDefault(false)
                if (!playing) break
                Thread.sleep(35)
            }
            if (currentPlayer === player) currentPlayer = null
            runCatching {
                player.stop()
                player.release()
            }
        } finally {
            file.delete()
        }
    }

    private fun httpDate(): String = SimpleDateFormat(
        "EEE MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'",
        Locale.US,
    ).apply { timeZone = TimeZone.getTimeZone("UTC") }.format(java.util.Date())

    private fun escapeXml(value: String): String = value
        .replace("&", "&amp;")
        .replace("<", "&lt;")
        .replace(">", "&gt;")
        .replace("\"", "&quot;")
        .replace("'", "&apos;")

    /** Edge 单次 SSML 有长度限制；按句切到约 500 字。 */
    private fun splitForSpeech(text: String): List<String> {
        val trimmed = text.trim()
        if (trimmed.isEmpty()) return emptyList()
        val result = mutableListOf<String>()
        val buffer = StringBuilder()
        for (ch in trimmed) {
            buffer.append(ch)
            if (buffer.length >= 500 || ch == '。' || ch == '！' || ch == '？' || ch == '\n') {
                val part = buffer.toString().trim()
                if (part.isNotEmpty()) result.add(part)
                buffer.clear()
            }
        }
        val tail = buffer.toString().trim()
        if (tail.isNotEmpty()) result.add(tail)
        return result.take(8)
    }

    private class EdgeHandshakeException(
        val statusCode: Int,
        val serverDate: String?,
    ) : IllegalStateException("语音合成握手失败（HTTP $statusCode）")

    private companion object {
        const val TRUSTED_CLIENT_TOKEN = "6A5AA1D4EAFF4E9FB37E23D68491D6F4"
        const val WSS_URL =
            "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1"
        const val CHROMIUM_FULL_VERSION = "143.0.3650.75"
        const val SEC_MS_GEC_VERSION = "2-$CHROMIUM_FULL_VERSION"
        const val OUTPUT_FORMAT = "audio-24khz-48kbitrate-mono-mp3"
        const val DEFAULT_VOICE = "zh-CN-XiaoxiaoNeural"
        const val ORIGIN = "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold"
        const val USER_AGENT =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                "(KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0"
    }
}
