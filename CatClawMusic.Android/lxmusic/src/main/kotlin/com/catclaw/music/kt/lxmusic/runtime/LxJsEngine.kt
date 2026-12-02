package com.catclaw.music.kt.lxmusic.runtime

import com.hippo.quickjs.android.JSBoolean
import com.hippo.quickjs.android.JSContext
import com.hippo.quickjs.android.JSNumber
import com.hippo.quickjs.android.JSString
import com.hippo.quickjs.android.JSValue
import com.hippo.quickjs.android.JSRuntime
import com.hippo.quickjs.android.QuickJS
import java.lang.reflect.InvocationTargetException
import java.lang.reflect.Method
import java.util.concurrent.Callable
import java.util.concurrent.ExecutionException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/**
 * LX 的 JS 执行环境（`com.github.seven332:quickjs-android`）。
 *
 * 和 `:lyrico` 那套 app.cash 绑定的关键差别：这里能显式 `executePendingJob()`。
 * 内置源 bundle 被 esbuild 降级成同步 Promise，不需要它；
 * 但**用户音源脚本是原样加载的**，`await lx.request(...)` 的续体全是 QuickJS 内部微任务，
 * 宿主不主动泵就永远拿不到直链（app.cash 版的 `evaluate` 不泵队列，已实测核实）。
 * 因此这里每次 `evaluate` / 事件投递之后都会把待执行 job 跑干净。
 *
 * 线程模型与以前一致：QuickJS 非线程安全，runtime/context 的创建与所有执行都在同一个
 * 8MB 栈的单线程上；超时用 JSRuntime 的中断回调配合 Future 超时双重兜底。
 */
class LxJsEngine private constructor() : AutoCloseable {

    private val lock = ReentrantLock()

    // QuickJS 解析/执行对原生栈要求较高，Android 默认 1MB 不够
    private val executor = Executors.newSingleThreadExecutor { r ->
        Thread(null, r, "lx-js", JS_THREAD_STACK_BYTES).apply { isDaemon = true }
    }

    /** 只在 JS 线程内访问 */
    private var quickJs: QuickJS? = null
    private var runtime: JSRuntime? = null
    private var context: JSContext? = null

    @Volatile
    private var closed = false

    /**
     * 上次执行超时且没能真正中断（JS 卡在阻塞调用里时 Future.cancel 打不断）。
     * 一旦置位就不再接受新调用，等上层销毁重建。
     */
    @Volatile
    private var poisoned = false

    /** 中断截止时间（System.nanoTime），0 表示不设限；由 JSRuntime 每 1 万条指令回调一次 */
    @Volatile
    private var interruptAt: Long = 0

    private fun contextOnJsThread(): JSContext = context ?: run {
        val q = quickJs ?: QuickJS.Builder().build().also { quickJs = it }
        val rt = runtime ?: q.createJSRuntime().apply {
            setMallocLimit(MEMORY_LIMIT_BYTES)
            setInterruptHandler {
                val at = interruptAt
                at != 0L && System.nanoTime() >= at
            }
        }.also { runtime = it }
        val ctx = rt.createJSContext().also { context = it }
        ctx
    }

    /** 执行一段不关心返回值的脚本（preload / 用户脚本 / 事件投递），执行完把微任务泵干净。 */
    fun evaluate(script: String, timeoutMs: Long = DEFAULT_TIMEOUT_MS) {
        submit(timeoutMs) {
            val ctx = contextOnJsThread()
            ctx.evaluate(script, SCRIPT_NAME)
            pumpJobs(ctx)
        }
    }

    /** 执行一个返回字符串的表达式（lx-core.js 的门面统一回 JSON 字符串）。 */
    fun evaluateString(expression: String, timeoutMs: Long = DEFAULT_TIMEOUT_MS): String? = submit(timeoutMs) {
        val ctx = contextOnJsThread()
        val result = ctx.evaluate(expression, SCRIPT_NAME, String::class.java)
        pumpJobs(ctx)
        result
    }

    /**
     * 把 Kotlin 接口实例暴露成 JS 全局对象（`globalThis.__lxHost` / `__lxNative`）。
     * 参数与返回值只支持 String / Int / Boolean / Double，其余类型直接拒绝。
     */
    fun <T : Any> bindGlobal(name: String, type: Class<T>, impl: T, timeoutMs: Long = DEFAULT_TIMEOUT_MS) {
        submit<Unit>(timeoutMs) {
            val ctx = contextOnJsThread()
            val obj = ctx.createJSObject()
            type.methods
                .filter { !it.isDefault && !it.isSynthetic }
                .forEach { method ->
                    val fn = ctx.createJSFunction { c, args -> invoke(c, method, impl, args) }
                    obj.setProperty(method.name, fn)
                }
            ctx.getGlobalObject().setProperty(name, obj)
        }
    }

    private fun invoke(ctx: JSContext, method: Method, impl: Any, args: Array<JSValue>): JSValue {
        val values = arrayOfNulls<Any?>(method.parameterCount)
        method.parameterTypes.forEachIndexed { index, type ->
            val value = args.getOrNull(index)
            values[index] = when (type) {
                String::class.java -> (value as? JSString)?.getString() ?: ""
                Int::class.javaPrimitiveType, Integer::class.java -> (value as? JSNumber)?.getInt() ?: 0
                Long::class.javaPrimitiveType, java.lang.Long::class.java -> (value as? JSNumber)?.getLong() ?: 0L
                Double::class.javaPrimitiveType, java.lang.Double::class.java -> (value as? JSNumber)?.getDouble() ?: 0.0
                Float::class.javaPrimitiveType, java.lang.Float::class.java -> (value as? JSNumber)?.getFloat() ?: 0f
                Boolean::class.javaPrimitiveType, java.lang.Boolean::class.java -> (value as? JSBoolean)?.getBoolean() ?: false
                else -> error("LX 宿主桥不支持参数类型 ${type.name}（${method.name}）")
            }
        }
        val result = try {
            method.invoke(impl, *values)
        } catch (e: InvocationTargetException) {
            throw e.targetException ?: e
        }
        return when (result) {
            null, Unit -> ctx.createJSUndefined()
            is String -> ctx.createJSString(result)
            is Int -> ctx.createJSNumber(result)
            is Long -> ctx.createJSNumber(result.toDouble())
            is Double -> ctx.createJSNumber(result)
            is Float -> ctx.createJSNumber(result.toDouble())
            is Boolean -> ctx.createJSBoolean(result)
            else -> ctx.createJSString(result.toString())
        }
    }

    /** 把 QuickJS 微任务队列跑到空；脚本无限续期时由中断回调兜住。 */
    private fun pumpJobs(ctx: JSContext) {
        var jobs = 0
        while (ctx.executePendingJob()) {
            if (++jobs > MAX_PENDING_JOBS) {
                throw IllegalStateException("JS 微任务超过 $MAX_PENDING_JOBS 个，疑似死循环")
            }
        }
    }

    private fun <R> submit(timeoutMs: Long, block: () -> R): R {
        check(!closed) { "LxJsEngine 已关闭" }
        check(!poisoned) { "LxJsEngine 已失效：上次执行超时未能中断" }
        val future = executor.submit(Callable {
            lock.withLock {
                interruptAt = if (timeoutMs > 0) System.nanoTime() + timeoutMs * 1_000_000 else 0L
                try {
                    block()
                } finally {
                    interruptAt = 0L
                }
            }
        })
        return try {
            future.get(timeoutMs, TimeUnit.MILLISECONDS)
        } catch (e: TimeoutException) {
            // 先让中断回调把 JS 打断（下次执行到 1 万条指令时抛异常），给一点收尾时间
            interruptAt = 1L
            runCatching { future.get(INTERRUPT_GRACE_MS, TimeUnit.MILLISECONDS) }
            poisoned = true
            throw IllegalStateException("JS 执行超时（${timeoutMs}ms），引擎已失效", e)
        } catch (e: ExecutionException) {
            throw (e.cause ?: e)
        }
    }

    override fun close() {
        if (closed) return
        closed = true
        runCatching {
            val f = executor.submit(Callable<Unit> {
                runCatching { context?.close() }
                runCatching { runtime?.close() }
                Unit
            })
            f.get(3, TimeUnit.SECONDS)
        }
        runCatching { executor.shutdownNow() }
        context = null
        runtime = null
        quickJs = null
    }

    companion object {
        private const val TAG = "LxJsEngine"
        private const val SCRIPT_NAME = "lx.js"
        private const val DEFAULT_TIMEOUT_MS = 20_000L
        private const val JS_THREAD_STACK_BYTES = 8L * 1024 * 1024
        private const val INTERRUPT_GRACE_MS = 2_000L
        private const val MEMORY_LIMIT_BYTES = 64 * 1024 * 1024
        private const val MAX_PENDING_JOBS = 20_000

        fun create(): LxJsEngine = LxJsEngine()
    }
}
