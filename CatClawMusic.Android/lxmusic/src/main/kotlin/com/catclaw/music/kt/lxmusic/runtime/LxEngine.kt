package com.catclaw.music.kt.lxmusic.runtime

import com.catclaw.music.kt.core.diagnostic.AppLog
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject

/** 一次 JS 调用结果：成功时 [valueJson] 是 `value` 字段的原始 JSON。 */
data class LxInvokeResult(
    val ok: Boolean,
    val valueJson: String? = null,
    val error: String? = null,
)

/**
 * lx-core.js 的 Kotlin 门面。
 *
 * - 懒加载：首次调用时才把 `lx/lx-core.js` 交给 QuickJS（进 LX 页才初始化）；
 * - 串行：所有调用都经 [LxJsEngine] 的单线程执行；
 * - 超时：初始化 30s，普通调用 20s；超时后引擎毒化，需 [close] 后重建。
 */
class LxEngine(
    private val host: LxHostApi,
    private val scriptProvider: () -> String,
) : AutoCloseable {

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    @Volatile
    private var engine = LxJsEngine.create()

    @Volatile
    private var loaded = false

    @Volatile
    var loadMs: Long = 0L
        private set

    @Volatile
    var lastError: String? = null
        private set

    fun load(): Long {
        if (loaded) return loadMs
        val startedAt = System.currentTimeMillis()
        return try {
            engine.bindGlobal("__lxHost", LxHostApi::class.java, host)
            val script = scriptProvider()
            engine.evaluate(script, INIT_TIMEOUT_MS)
            loadMs = System.currentTimeMillis() - startedAt
            loaded = true
            lastError = null
            AppLog.i(TAG, "lx-core loaded in ${loadMs}ms")
            loadMs
        } catch (t: Throwable) {
            lastError = t.message ?: t.javaClass.simpleName
            AppLog.e(TAG, "lx-core load failed: $lastError", t)
            // 初始化超时同样会毒化引擎，这里一并丢弃，下次 load 从新引擎开始
            if (t is IllegalStateException && t.message?.contains("已失效") == true) resetEngine()
            throw t
        }
    }

    /**
     * 调用 `__lxCall(method, paramsJson)`。
     *
     * @param paramsJson 传 `"{}"` 表示无参数；返回的 JSON 由调用方按方法自行解析。
     */
    fun call(method: String, paramsJson: String = "{}", timeoutMs: Long = DEFAULT_TIMEOUT_MS): LxInvokeResult {
        load()
        val expression = "__lxCall(${jsonString(method)}, ${jsonString(paramsJson)})"
        return try {
            val raw = engine.evaluateString(expression, timeoutMs)
                ?: return LxInvokeResult(false, error = "JS 返回非字符串")
            val obj = runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull()
                ?: return LxInvokeResult(false, error = "无法解析调用结果")
            val ok = (obj["ok"] as? JsonPrimitive)?.content?.toBooleanStrictOrNull() ?: false
            if (ok) {
                LxInvokeResult(true, valueJson = obj["value"]?.toString())
            } else {
                val message = (obj["error"] as? JsonPrimitive)?.content ?: "unknown error"
                AppLog.w(TAG, "$method failed: $message")
                LxInvokeResult(false, error = message)
            }
        } catch (t: Throwable) {
            AppLog.e(TAG, "$method 调用异常", t)
            // 超时毒化后引擎不再接受调用：丢掉它，下一次调用会重建并重新加载
            if (t is IllegalStateException && t.message?.contains("已失效") == true) resetEngine()
            LxInvokeResult(false, error = t.message ?: t.javaClass.simpleName)
        }
    }

    /** 回收已毒化的引擎；[loaded] 归零，让下一次 [load] 重新打包进新引擎。 */
    @Synchronized
    private fun resetEngine() {
        runCatching { engine.close() }
        engine = LxJsEngine.create()
        loaded = false
        lastError = "引擎已回收重建"
        AppLog.w(TAG, "lx-core engine reset after timeout")
    }

    private fun jsonString(value: String): String {
        val sb = StringBuilder(value.length + 16)
        sb.append('"')
        value.forEach { c ->
            when (c) {
                '"' -> sb.append("\\\"")
                '\\' -> sb.append("\\\\")
                '\n' -> sb.append("\\n")
                '\r' -> sb.append("\\r")
                '\t' -> sb.append("\\t")
                else -> if (c < ' ') sb.append("\\u%04x".format(c.code)) else sb.append(c)
            }
        }
        sb.append('"')
        return sb.toString()
    }

    override fun close() {
        runCatching { engine.close() }
        loaded = false
    }

    private companion object {
        private const val TAG = "LxEngine"
        private const val INIT_TIMEOUT_MS = 30_000L
        private const val DEFAULT_TIMEOUT_MS = 20_000L
    }
}
