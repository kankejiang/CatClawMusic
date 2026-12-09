package com.catclaw.music.kt.ui

import com.catclaw.music.kt.R
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

/** 全局球的表情语义；每种表情都有左右两份资源，球在哪一侧就用哪一份。 */
internal enum class EvaMood(
    val leftRes: Int,
    val rightRes: Int,
) {
    IDLE(R.drawable.eva_idle_left, R.drawable.eva_idle_right),
    MUSIC(R.drawable.eva_music_left, R.drawable.eva_music_right),
    THINKING(R.drawable.eva_connecting_left, R.drawable.eva_connecting_right),
    HAPPY(R.drawable.eva_happy_left, R.drawable.eva_happy_right),
    ANNOUNCE(R.drawable.eva_announce_left, R.drawable.eva_announce_right),
    GREET(R.drawable.eva_greet_left, R.drawable.eva_greet_right),
    LISTEN(R.drawable.eva_listen_left, R.drawable.eva_listen_right),
}

internal object FloatingBallFace {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val _mood = MutableStateFlow<EvaMood?>(null)
    val mood: StateFlow<EvaMood?> = _mood.asStateFlow()

    private var clearJob: Job? = null

    fun show(mood: EvaMood, durationMs: Long = 0) {
        clearJob?.cancel()
        _mood.value = mood
        if (durationMs > 0) {
            clearJob = scope.launch {
                delay(durationMs)
                if (_mood.value == mood) _mood.value = null
            }
        }
    }

    fun thinking() = show(EvaMood.THINKING)
    fun happy() = show(EvaMood.HAPPY, 1_600)
    fun announce() = show(EvaMood.ANNOUNCE, 1_800)
    fun greet() = show(EvaMood.GREET, 320)
    fun listen() = show(EvaMood.LISTEN, 900)
    fun connecting() = show(EvaMood.THINKING, 800)

    fun clear() {
        clearJob?.cancel()
        clearJob = null
        _mood.value = null
    }
}
