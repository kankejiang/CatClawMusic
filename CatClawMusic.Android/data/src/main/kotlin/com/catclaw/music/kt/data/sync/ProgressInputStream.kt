package com.catclaw.music.kt.data.sync

import java.io.FilterInputStream
import java.io.InputStream

/**
 * 传输中的字节计数器。
 *
 * 引擎的进度原来只按「文件」跳（大文件会一直 0%），这里按 1 MiB 上报一次，
 * 让单首大文件的进度条也能平滑前进。回调在 IO 线程同步触发，调用方自行节流。
 */
internal class ProgressInputStream(
    input: InputStream,
    private val totalBytes: Long,
    private val onProgress: (Long) -> Unit,
    private val isActive: () -> Boolean = { true },
) : FilterInputStream(input) {

    private var count = 0L
    private var lastReported = 0L

    override fun read(): Int {
        checkActive()
        val value = super.read()
        if (value >= 0) advance(1)
        return value
    }

    override fun read(buffer: ByteArray, offset: Int, length: Int): Int {
        checkActive()
        val read = super.read(buffer, offset, length)
        if (read > 0) advance(read)
        return read
    }

    private fun checkActive() {
        if (!isActive()) throw java.util.concurrent.CancellationException("同步已取消")
    }

    private fun advance(bytes: Int) {
        count += bytes
        val thresholdReached = count - lastReported >= REPORT_STEP
        val finished = totalBytes > 0 && count >= totalBytes
        if (thresholdReached || finished) {
            lastReported = count
            onProgress(count)
        }
    }

    private companion object {
        const val REPORT_STEP = 1L shl 20
    }
}
