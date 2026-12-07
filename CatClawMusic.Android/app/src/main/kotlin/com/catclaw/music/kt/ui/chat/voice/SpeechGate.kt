package com.catclaw.music.kt.ui.chat.voice

import kotlin.math.log10
import kotlin.math.max
import kotlin.math.sqrt

/**
 * 通话模式的语音活动检测，逻辑直接对齐 DSH Go 的 `SpeechGate`：
 * 20ms 一帧、自适应噪声底、迟滞、端点 hangover；播放时提高阈值并忽略 AEC 收敛期。
 *
 * 这比 sherpa 自带的 endpoint 更适合通话：说话前的静音不会把开头吞掉，
 * 用户停顿时由这里统一决定“说完了”。
 */
class SpeechGate(
    private val echoCancelled: Boolean = true,
    var pause: TurnPause = TurnPause.NORMAL,
) {
    enum class Edge { NONE, START, END }

    private var floor = Double.NaN
    private var loud = 0
    private var quietMs = 0L
    private var speaking = false
    private var playingSince = -1L

    val isSpeaking get() = speaking

    fun setPlaying(on: Boolean, nowMs: Long) {
        playingSince = if (on) {
            if (playingSince >= 0) playingSince else nowMs
        } else {
            -1L
        }
        if (!on) loud = 0
    }

    fun reset() {
        loud = 0
        quietMs = 0
        speaking = false
    }

    fun consume(levelDb: Double, nowMs: Long): Edge {
        val playing = playingSince >= 0
        if (floor.isNaN()) floor = levelDb.coerceAtMost(QUIET_FLOOR_DB)
        if (levelDb < floor) floor += (levelDb - floor) * 0.5
        else if (!speaking && !playing) floor += (levelDb - floor) * 0.01
        val start = max(
            floor + if (playing) playMargin() else MARGIN_DB,
            if (playing) PLAY_MIN_DB else MIN_DB,
        )
        if (!speaking) {
            if (playing && nowMs - playingSince < SETTLE_MS) {
                loud = 0
                return Edge.NONE
            }
            loud = if (levelDb >= start) loud + 1 else 0
            if (loud >= if (playing) PLAY_START_FRAMES else START_FRAMES) {
                speaking = true
                loud = 0
                quietMs = 0
                return Edge.START
            }
            return Edge.NONE
        }
        if (levelDb < start - HYSTERESIS_DB) {
            quietMs += FRAME_MS
            if (quietMs >= pause.hangoverMs) {
                speaking = false
                quietMs = 0
                return Edge.END
            }
        } else {
            quietMs = 0
        }
        return Edge.NONE
    }

    private fun playMargin() = if (echoCancelled) PLAY_MARGIN_DB else PLAY_MARGIN_NO_AEC_DB

    companion object {
        const val FRAME_MS = 20L
        const val MARGIN_DB = 15.0
        const val PLAY_MARGIN_DB = 24.0
        const val PLAY_MARGIN_NO_AEC_DB = 30.0
        const val MIN_DB = -50.0
        const val PLAY_MIN_DB = -40.0
        const val QUIET_FLOOR_DB = -60.0
        const val HYSTERESIS_DB = 6.0
        const val START_FRAMES = 6
        const val PLAY_START_FRAMES = 10
        const val SETTLE_MS = 400L

        fun levelOf(samples: ShortArray, count: Int): Double {
            if (count <= 0) return -100.0
            var sum = 0.0
            for (i in 0 until count) {
                val s = samples[i].toDouble()
                sum += s * s
            }
            val rms = sqrt(sum / count) / 32768.0
            return if (rms <= 1e-5) -100.0 else 20 * log10(rms)
        }
    }
}
