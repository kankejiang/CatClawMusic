package com.catclaw.music.kt.data.sync

import java.io.File
import kotlin.math.max
import kotlin.math.min

/**
 * 同步传输的自适应并发窗口。
 *
 * 目标不是「并发越大越好」，而是在当前网络/服务器/手机能承受的范围内找到吞吐拐点：
 * - 吞吐仍在上升：加窗口（先加 2，接近上限后加 1）；
 * - 吞吐明显下降：砍 1/3，避免高并发把服务器或手机 CPU 拖慢；
 * - 连续稳定：每 3 个采样周期探一次 +1，没收益就回退并冷却，避免长期卡在低窗口；
 * - CPU 负载高：窗口不超过核心数；CPU/内存特别紧张时进一步压低；
 * - 出现错误/超时：立即降窗口，稳定后再慢慢加回来。
 *
 * 采样由 [sample] 驱动，字节数由 [onBytes] 累计，全部在锁内完成，可从多个传输
 * worker 并发调用。
 */
internal class AdaptiveConcurrencyController(
    private val minLimit: Int = 1,
    private val maxLimit: Int = 16,
    initialLimit: Int = 4,
    private val cores: Int = Runtime.getRuntime().availableProcessors().coerceAtLeast(1),
    private val clockMs: () -> Long = { System.nanoTime() / 1_000_000 },
    private val cpuLoad: () -> Double = ::readCpuLoad,
) {
    private val lock = Any()
    private var limit = initialLimit.coerceIn(minLimit, maxLimit)
    private var pendingBytes = 0L
    private var errors = 0
    private var lastSampleAt = clockMs()
    private var bestThroughput = 0.0
    private var stableSamples = 0
    private var zeroSamples = 0
    private var cooldown = 0
    private var probeFrom = 0
    private var probeBest = 0.0
    private var probing = false

    val currentLimit: Int
        get() = synchronized(lock) { limit }

    fun onBytes(bytes: Long) {
        if (bytes <= 0L) return
        synchronized(lock) { pendingBytes += bytes }
    }

    fun onError() {
        synchronized(lock) { errors++ }
    }

    /**
     * 采样一次并返回新的并发窗口。调用方按返回值调整信号量许可。
     *
     * [nowMs] 可注入，单元测试不用真的等待。
     */
    fun sample(nowMs: Long = clockMs()): Int = synchronized(lock) {
        val elapsed = (nowMs - lastSampleAt).coerceAtLeast(1L)
        val bytes = pendingBytes
        pendingBytes = 0L
        lastSampleAt = nowMs

        // 长时间没有字节流动，可能是服务器卡住或文件很少；降一档，避免空占并发。
        if (bytes == 0L) {
            zeroSamples++
            if (zeroSamples >= 3) limit = decrease(limit)
            return limit
        }
        zeroSamples = 0

        val mbps = bytes * 1000.0 / elapsed / 1_000_000.0
        val load = cpuLoad().coerceIn(0.0, 10.0)
        val cpuCap = when {
            // CPU 已经忙了，再堆并发只会互相抢 CPU。
            load >= 0.90 -> max(minLimit, cores)
            load >= 0.70 -> max(minLimit, cores * 2)
            else -> max(minLimit, cores * 4)
        }.coerceAtMost(maxLimit)
        val memoryCap = when {
            Runtime.getRuntime().maxMemory() < 128L * 1024 * 1024 -> 4
            Runtime.getRuntime().maxMemory() < 256L * 1024 * 1024 -> 8
            else -> maxLimit
        }
        val cap = min(cpuCap, memoryCap).coerceAtLeast(minLimit)

        if (errors > 0) {
            errors = 0
            limit = decrease(limit)
            probing = false
            cooldown = 2
            limit = limit.coerceIn(minLimit, cap)
            return limit
        }

        // 上一次 +1 探测没带来吞吐提升，回退到探测前的窗口并冷却。
        if (probing) {
            if (mbps <= probeBest * 1.02) {
                limit = min(limit, probeFrom)
                cooldown = 5
                stableSamples = 0
            }
            probing = false
        }

        if (bestThroughput <= 0.0) {
            bestThroughput = mbps
            limit = min(limit, cap)
            return limit
        }

        val improving = mbps > bestThroughput * 1.05
        val regressing = mbps < bestThroughput * 0.90
        when {
            improving -> {
                bestThroughput = max(bestThroughput, mbps)
                stableSamples = 0
                if (limit < cap) limit = min(cap, limit + if (limit < 8) 2 else 1)
            }

            regressing -> {
                // 吞吐掉得明显：先砍 1/3，再慢慢观察；不要因为一次抖动就把窗口归零。
                limit = decrease(limit)
                bestThroughput = max(mbps, bestThroughput * 0.98)
                stableSamples = 0
                cooldown = 2
            }

            else -> {
                stableSamples++
                if (cooldown > 0) cooldown--
                // 长期稳定时探一次 +1；没有收益会在下一次 sample 回退。
                if (stableSamples >= 3 && cooldown == 0 && load < 0.65 && limit < cap) {
                    probeFrom = limit
                    probeBest = bestThroughput
                    limit = min(cap, limit + 1)
                    probing = true
                    stableSamples = 0
                }
            }
        }

        limit = limit.coerceIn(minLimit, cap)
        return limit
    }

    /** 每次至少降 1，窗口大时降 1/3，避免在拐点附近来回震荡。 */
    private fun decrease(current: Int): Int {
        val target = when {
            current <= 2 -> 1
            current <= 4 -> current - 1
            else -> (current * 2 / 3).coerceAtLeast(2)
        }
        return target.coerceIn(minLimit, maxLimit)
    }

    companion object {
        internal fun readCpuLoad(): Double = runCatching {
            val fields = File("/proc/loadavg").readText().trim().split(Regex("\\s+"))
            fields.first().toDouble()
        }.getOrDefault(0.0)
    }
}
