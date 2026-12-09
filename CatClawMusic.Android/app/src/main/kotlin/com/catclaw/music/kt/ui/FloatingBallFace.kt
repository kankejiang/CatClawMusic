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

/** 全局球可显示的全部 EVA 表情；资源只有这一处映射。 */
internal enum class EvaFace(val res: Int) {
    IDLE_LEFT(R.drawable.eva_idle_left),
    IDLE_RIGHT(R.drawable.eva_idle_right),
    MUSIC(R.drawable.eva_music),
    THINKING(R.drawable.eva_connecting),
    HAPPY(R.drawable.eva_happy),
    ANNOUNCE(R.drawable.eva_announce),
    GREET_LEFT(R.drawable.eva_greet_right),
    GREET_RIGHT(R.drawable.eva_greet_left),
    LISTEN_LEFT(R.drawable.eva_listen_right),
    LISTEN_RIGHT(R.drawable.eva_listen_left),
}

/**
 * 悬浮球表情总线。
 *
 * 聊天/语音/播放各自只报告“现在是什么状态”，由 [FloatingBallOverlay] 决定最终画面；
 * 临时表情到时会自动回到待机，不会卡在思考/开心。
 */
internal object FloatingBallFace {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val _face = MutableStateFlow<EvaFace?>(null)
    val face: StateFlow<EvaFace?> = _face.asStateFlow()

    private var clearJob: Job? = null

    fun show(face: EvaFace, durationMs: Long = 0) {
        clearJob?.cancel()
        _face.value = face
        if (durationMs > 0) {
            clearJob = scope.launch {
                delay(durationMs)
                if (_face.value == face) _face.value = null
            }
        }
    }

    fun thinking() = show(EvaFace.THINKING)
    fun happy() = show(EvaFace.HAPPY, 1_600)
    fun announce() = show(EvaFace.ANNOUNCE, 1_800)
    fun greet(left: Boolean) = show(if (left) EvaFace.GREET_LEFT else EvaFace.GREET_RIGHT, 320)
    fun listen(left: Boolean) = show(if (left) EvaFace.LISTEN_LEFT else EvaFace.LISTEN_RIGHT, 900)
    fun connecting() = show(EvaFace.THINKING, 800)

    fun clear() {
        clearJob?.cancel()
        clearJob = null
        _face.value = null
    }
}
