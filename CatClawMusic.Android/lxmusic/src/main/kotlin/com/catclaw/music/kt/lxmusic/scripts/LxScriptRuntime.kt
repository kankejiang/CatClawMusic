package com.catclaw.music.kt.lxmusic.scripts

import android.os.SystemClock
import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.lxmusic.runtime.LxHostApi
import com.catclaw.music.kt.lxmusic.runtime.LxJsEngine
import com.catclaw.music.kt.lxmusic.runtime.LxRsa
import java.util.PriorityQueue
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/**
 * 单个用户音源脚本的运行时。
 *
 * 结构对齐 lx 的 `QuickJS.java + user-api-preload.js`：
 * preload 建出 `lx.*` 沙箱，脚本通过 `__lxNative.nativeCall` 上报 init/request/response，
 * 宿主通过 `__lx_native__(key, action, json)` 把 `request` 事件送进脚本。
 *
 * 事件循环：脚本里的 `lx.request` 是同步回调到宿主的，此时把 HTTP 放进队列；
 * [pump] 在当前 evaluate 返回后逐条执行（宿主 HTTP 同步阻塞），再把 `response`
 * 注入脚本。用户脚本是**原样加载**的，`await` 续体是 QuickJS 内部微任务，
 * 所以每次投递后都由 [LxJsEngine] 显式泵任务队列（`executePendingJob`），
 * 整条「脚本 await 网络」的链才能在一次调用内推进完。
 */
class LxScriptRuntime(
    val info: LxScriptInfo,
    private val host: LxHostApi,
    private val preloadScript: String,
) : AutoCloseable {

    private val engine = LxJsEngine.create()
    private val key = "lx_${info.id}_${System.currentTimeMillis()}"
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val requestCounter = AtomicInteger(0)

    private val httpQueue = ConcurrentLinkedQueue<ScriptHttpRequest>()
    private val timers = PriorityQueue(compareBy<ScriptTimer> { it.dueAtMs })
    private val timerLock = Any()

    @Volatile
    private var initJson: String? = null

    @Volatile
    private var responseJson: String? = null

    @Volatile
    private var lastLog: String? = null

    @Volatile
    private var updateAlertJson: String? = null

    /** 脚本 `showUpdateAlert` 上报的内容（通常是「有新版本」文本） */
    val updateAlert: String? get() = updateAlertJson

    @Volatile
    private var loadError: String? = null

    /** 脚本运行日志（console + 加载结果），管理页「日志」看的就是它；最多保留 300 行。 */
    private val logLines = java.util.ArrayDeque<String>()
    private val logLock = Any()

    private fun appendLog(line: String) {
        synchronized(logLock) {
            logLines.addLast(line)
            while (logLines.size > LOG_MAX_LINES) logLines.removeFirst()
        }
    }

    fun logSnapshot(): List<String> = synchronized(logLock) { logLines.toList() }

    var initInfo: LxScriptInitInfo? = null
        private set

    val error: String? get() = loadError

    fun load(): Boolean {
        return try {
            engine.bindGlobal("__lxNative", LxNativeBridge::class.java, Bridge())
            // 必须先有 console：preload 在 lx_setup 末尾会打日志，用户脚本也常用它调试
            engine.evaluate(consoleShim(), PRELOAD_TIMEOUT_MS)
            engine.evaluate(preloadScript, PRELOAD_TIMEOUT_MS)
            engine.evaluate(
                "lx_setup(${jsString(key)}, ${jsString(info.id)}, ${jsString(info.name)}, " +
                    "${jsString(info.description)}, ${jsString(info.version)}, ${jsString(info.author)}, " +
                    "${jsString(info.homepage)}, ${jsString(info.script)})",
                SETUP_TIMEOUT_MS,
            )
            try {
                engine.evaluate(info.script, SCRIPT_TIMEOUT_MS)
            } catch (t: Throwable) {
                // 脚本能抛出、但已经 send(inited) 的也算成功（与 lx 一致）
                loadError = t.message ?: t.javaClass.simpleName
            }
            pump(INIT_PUMP_MS)
            parseInitInfo()
            initInfo?.success == true
        } catch (t: Throwable) {
            loadError = t.message ?: t.javaClass.simpleName
            appendLog("[load] failed: $loadError")
            AppLog.w(TAG, "script '${info.name}' load failed: $loadError")
            false
        }
    }

    /** 取一条播放直链；脚本不支持/失败都返回 null。 */
    fun musicUrl(source: String, musicInfoJson: String, quality: String): String? {
        val init = initInfo ?: return null
        if (!init.supports(source, ACTION_MUSIC_URL)) return null
        val requestKey = "request__${requestCounter.incrementAndGet()}"
        responseJson = null
        val params = buildJsonObject {
            put("requestKey", requestKey)
            put("data", buildJsonObject {
                put("source", source)
                put("action", ACTION_MUSIC_URL)
                put("info", buildJsonObject {
                    put("type", quality)
                    put("musicInfo", runCatching { json.parseToJsonElement(musicInfoJson) }.getOrDefault(JsonPrimitive("")))
                })
            })
        }
        return try {
            engine.evaluate(
                "__lx_native__(${jsString(key)}, ${jsString("request")}, ${jsString(params.toString())})",
                CALL_TIMEOUT_MS,
            )
            pump(CALL_PUMP_MS)
            val captured = responseJson ?: return null
            val obj = json.parseToJsonElement(captured).jsonObject
            if (obj.str("status") != "true") {
                AppLog.w(TAG, "script '${info.name}' musicUrl failed: ${obj.str("errorMessage")}")
                return null
            }
            val url = obj["result"]?.jsonObject?.get("data")?.jsonObject?.get("url")?.jsonPrimitive?.contentOrNull
            url?.takeIf { it.startsWith("http") }
        } catch (t: Throwable) {
            AppLog.w(TAG, "script '${info.name}' musicUrl error: ${t.message}")
            null
        }
    }

    /**
     * 推进脚本事件循环：处理它发起的 HTTP 与到期定时器，直到拿到本条请求的响应。
     */
    private fun pump(budgetMs: Long) {
        val deadline = SystemClock.elapsedRealtime() + budgetMs
        while (true) {
            if (responseJson != null) return
            val req = httpQueue.poll()
            if (req != null) {
                val raw = runCatching { host.httpRequest(req.hostRequestJson) }
                    .getOrElse { buildJsonObject { put("error", it.message ?: "http failed") }.toString() }
                deliver("response", buildScriptResponse(req, raw))
                continue
            }
            val timer = pollDueTimer()
            if (timer != null) {
                deliver("__set_timeout__", timer.id.toString())
                continue
            }
            val nextDue = peekTimerDue()
            val now = SystemClock.elapsedRealtime()
            if (nextDue == null || nextDue > deadline) {
                if (now >= deadline) return
                // 没有可推进的事件：脚本可能在等一个更晚的定时器，本次调用到此为止
                if (nextDue == null) return
                Thread.sleep(minOf(nextDue - now, 20L).coerceAtLeast(1L))
            } else {
                Thread.sleep(minOf(nextDue - now, 20L).coerceAtLeast(1L))
            }
        }
    }

    /** 宿主响应 -> 脚本 `lx.request` 回调期望的 `{statusCode,statusMessage,headers,body}`。 */
    private fun buildScriptResponse(req: ScriptHttpRequest, raw: String): String {
        val hostObj = runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull()
            ?: return buildJsonObject {
                put("requestKey", req.requestKey)
                put("error", "invalid host response")
                put("response", kotlinx.serialization.json.JsonNull)
            }.toString()
        val error = hostObj.str("error")
        if (error != null) {
            return buildJsonObject {
                put("requestKey", req.requestKey)
                put("error", error)
                put("response", kotlinx.serialization.json.JsonNull)
            }.toString()
        }
        val code = hostObj.str("code")?.toIntOrNull() ?: 0
        val statusText = hostObj.str("statusText").orEmpty()
        val url = hostObj.str("url").orEmpty()
        val headers = buildJsonObject {
            (hostObj["headers"] as? JsonObject)?.forEach { (name, value) ->
                val joined = when (value) {
                    is JsonArray -> value.joinToString(", ") { (it as? JsonPrimitive)?.contentOrNull.orEmpty() }
                    else -> (value as? JsonPrimitive)?.contentOrNull.orEmpty()
                }
                put(name.lowercase(), joined)
            }
        }
        val body: JsonElement = if (req.binary) {
            val bytesJson = host.base64DecodeBytes(hostObj.str("bodyBase64").orEmpty())
            runCatching { json.parseToJsonElement(bytesJson) }.getOrDefault(JsonArray(emptyList()))
        } else {
            val text = hostObj.str("bodyText").orEmpty()
            runCatching { json.parseToJsonElement(text) }.getOrDefault(JsonPrimitive(text))
        }
        return buildJsonObject {
            put("requestKey", req.requestKey)
            put("error", kotlinx.serialization.json.JsonNull)
            put("response", buildJsonObject {
                put("statusCode", code)
                put("statusMessage", statusText)
                put("url", url)
                put("headers", headers)
                put("body", body)
            })
        }.toString()
    }

    private fun deliver(action: String, dataJson: String) {        runCatching {
            engine.evaluate(
                "__lx_native__(${jsString(key)}, ${jsString(action)}, ${jsString(dataJson)})",
                CALL_TIMEOUT_MS,
            )
        }.onFailure { AppLog.w(TAG, "script '${info.name}' deliver $action failed: ${it.message}") }
    }

    private fun pollDueTimer(): ScriptTimer? = synchronized(timerLock) {
        val now = SystemClock.elapsedRealtime()
        val head = timers.peek() ?: return null
        if (head.dueAtMs <= now) timers.poll() else null
    }

    private fun peekTimerDue(): Long? = synchronized(timerLock) { timers.peek()?.dueAtMs }

    private fun parseInitInfo() {
        val raw = initJson ?: run {
            initInfo = LxScriptInitInfo(false, loadError ?: "脚本未初始化", emptyMap())
            return
        }
        val obj = runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull()
            ?: run {
                initInfo = LxScriptInitInfo(false, "init 数据无法解析", emptyMap())
                return
            }
        val status = obj.str("status") == "true"
        if (!status) {
            initInfo = LxScriptInitInfo(false, obj.str("errorMessage") ?: "初始化失败", emptyMap())
            return
        }
        val sources = LinkedHashMap<String, List<String>>()
        val qualities = LinkedHashMap<String, List<String>>()
        obj["info"]?.jsonObject?.get("sources")?.jsonObject?.forEach { (source, element) ->
            val actions = element.jsonObject["actions"]?.jsonArray
                ?.mapNotNull { (it as? JsonPrimitive)?.contentOrNull }
                .orEmpty()
            if (actions.isNotEmpty()) sources[source] = actions
            val qualitys = element.jsonObject["qualitys"]?.jsonArray
                ?.mapNotNull { (it as? JsonPrimitive)?.contentOrNull }
                .orEmpty()
            if (qualitys.isNotEmpty()) qualities[source] = qualitys
        }
        initInfo = LxScriptInitInfo(true, null, sources, qualities)
    }

    override fun close() {
        runCatching { engine.close() }
    }

    private inner class Bridge : LxNativeBridge {
        override fun nativeCall(key: String, action: String, data: String): String {
            if (key != this@LxScriptRuntime.key) return ""
            when (action) {
                "init" -> initJson = data
                "request" -> enqueueRequest(data)
                "response" -> responseJson = data
                "showUpdateAlert" -> updateAlertJson = data
                "log" -> {
                    lastLog = data
                    appendLog(data)
                    AppLog.d(TAG, "console ${info.name}: $data")
                }
                "cancelRequest" -> Unit
            }
            return ""
        }

        override fun setTimeout(id: Int, timeoutMs: Int) {
            synchronized(timerLock) {
                timers.add(ScriptTimer(id, SystemClock.elapsedRealtime() + timeoutMs.coerceAtLeast(0)))
            }
        }

        override fun utilsStr2B64(text: String): String = host.base64EncodeUtf8(text)

        override fun utilsB642Buf(base64: String): String = host.base64DecodeBytes(base64)

        override fun utilsStr2Md5(text: String): String = host.md5(text)

        override fun utilsAesEncrypt(
            textBase64: String,
            keyBase64: String,
            ivBase64: String,
            mode: String,
        ): String = host.aesEncrypt(textBase64, keyBase64, ivBase64, mode)

        override fun utilsRsaEncrypt(textBase64: String, keyBase64: String, padding: String): String =
            LxRsa.encrypt(textBase64, keyBase64, padding)
    }

    private fun enqueueRequest(data: String) {
        val obj = runCatching { json.parseToJsonElement(data).jsonObject }.getOrNull() ?: return
        val requestKey = obj.str("requestKey") ?: return
        val url = obj.str("url") ?: return
        val options = obj["options"] as? JsonObject ?: JsonObject(emptyMap())
        httpQueue.add(ScriptHttpRequest(requestKey, toHostRequest(url, options), options.str("binary") == "true"))
    }

    /** lx.request 的 options -> 宿主 httpRequest 的入参。 */
    private fun toHostRequest(url: String, options: JsonObject): String {
        val method = (options.str("method") ?: "get").uppercase()
        val headers = LinkedHashMap<String, String>()
        (options["headers"] as? JsonObject)?.forEach { (name, value) ->
            (value as? JsonPrimitive)?.contentOrNull?.let { headers[name] = it }
        }
        if (headers.keys.none { it.equals("User-Agent", ignoreCase = true) }) {
            headers["User-Agent"] = DEFAULT_UA
        }
        var bodyType = "none"
        var body = ""
        val form = options["form"] as? JsonObject
        val formData = options["formData"] as? JsonObject
        val rawBody = options["body"]
        when {
            formData != null -> {
                // lx.request 的 multipart 上传：编码成字节，宿主按 bodyType=base64 原样发送
                val multipart = LxMultipart.build(formData)
                headers.putIfAbsent("Content-Type", multipart.contentType)
                body = multipart.base64()
                bodyType = "base64"
            }
            form != null -> {
                headers.putIfAbsent("Content-Type", "application/x-www-form-urlencoded")
                body = form.entries.joinToString("&") { (k, v) ->
                    "${encode(k)}=${encode((v as? JsonPrimitive)?.contentOrNull.orEmpty())}"
                }
                bodyType = "text"
            }
            rawBody != null && rawBody !is kotlinx.serialization.json.JsonNull -> {
                headers.putIfAbsent("Content-Type", "application/json")
                body = if (rawBody is JsonPrimitive) rawBody.content else rawBody.toString()
                bodyType = "text"
            }
        }
        val timeout = options.str("timeout")?.toLongOrNull()?.coerceIn(1_000L, 60_000L) ?: 20_000L
        val binary = options.str("binary") == "true"
        return buildJsonObject {
            put("method", method)
            put("url", url)
            put("headers", buildJsonObject { headers.forEach { (k, v) -> put(k, v) } })
            put("bodyType", bodyType)
            put("body", body)
            put("binary", binary)
            put("timeoutMs", timeout)
            put("followRedirects", true)
        }.toString()
    }

    private fun encode(value: String): String =
        java.net.URLEncoder.encode(value, "UTF-8")

    /**
     * 用户脚本沙箱没有原生 `console`（lx 的 worker 环境里由浏览器提供）。
     * `user-api-preload.js` 在 `lx_setup` 末尾会 `console.log('Preload finished.')`，
     * 用户脚本本身也常用 console 调试；不注入就会在 lx_setup 阶段抛
     * `ReferenceError: console is not defined`，**所有**用户脚本都加载失败。
     *
     * 这里把 console 接到宿主的脚本日志通道
     * （`__lxNative.nativeCall(key, 'log', …)` → [Bridge] → [AppLog]）。
     */
    private fun consoleShim(): String = """
        (function () {
          var key = ${jsString(key)}
          var format = function (args) {
            var parts = []
            for (var i = 0; i < args.length; i++) {
              var arg = args[i]
              try {
                parts.push(typeof arg === 'string' ? arg : JSON.stringify(arg))
              } catch (e) {
                parts.push(String(arg))
              }
            }
            return parts.join(' ')
          }
          var make = function (level) {
            return function () {
              try {
                globalThis.__lxNative.nativeCall(key, 'log', '[' + level + '] ' + format(arguments))
              } catch (e) {}
            }
          }
          globalThis.console = {
            log: make('log'),
            info: make('info'),
            warn: make('warn'),
            error: make('error'),
            debug: make('debug'),
          }
        })()
    """.trimIndent()

    private fun jsString(value: String): String {
        val sb = StringBuilder(value.length + 16)
        sb.append('"')
        value.forEach { c ->
            when (c) {
                '"' -> sb.append("\\\"")
                '\\' -> sb.append("\\\\")
                '\n' -> sb.append("\\n")
                '\r' -> sb.append("\\r")
                '\t' -> sb.append("\\t")
                '\u2028' -> sb.append("\\u2028")
                '\u2029' -> sb.append("\\u2029")
                else -> if (c < ' ') sb.append("\\u%04x".format(c.code)) else sb.append(c)
            }
        }
        sb.append('"')
        return sb.toString()
    }

    private fun JsonObject.str(key: String): String? =
        runCatching { this[key]?.jsonPrimitive?.contentOrNull }.getOrNull()

    private data class ScriptHttpRequest(
        val requestKey: String,
        val hostRequestJson: String,
        val binary: Boolean,
    )
    private data class ScriptTimer(val id: Int, val dueAtMs: Long)

    private companion object {
        const val TAG = "LxScript"
        const val ACTION_MUSIC_URL = "musicUrl"
        const val LOG_MAX_LINES = 300
        const val DEFAULT_UA =
            "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/69.0.3497.100 Safari/537.36"
        const val PRELOAD_TIMEOUT_MS = 10_000L
        const val SETUP_TIMEOUT_MS = 5_000L
        const val SCRIPT_TIMEOUT_MS = 20_000L
        const val INIT_PUMP_MS = 5_000L
        const val CALL_TIMEOUT_MS = 20_000L
        const val CALL_PUMP_MS = 18_000L
    }
}
