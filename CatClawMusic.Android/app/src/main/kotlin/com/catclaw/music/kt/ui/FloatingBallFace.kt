package com.catclaw.music.kt.ui

import com.catclaw.music.kt.R
import kotlin.random.Random
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

/** 一张表情资源；左右方向由窗口渲染时镜像，不重复打包两份。 */
internal data class EvaMood(val res: Int)

internal object EvaMoods {
    val IDLE = EvaMood(R.drawable.eva_idle_left)
    val MUSIC = EvaMood(R.drawable.eva_music)
    val THINKING = EvaMood(R.drawable.eva_look_left_right)
    val HAPPY = EvaMood(R.drawable.eva_happy)
    val ANNOUNCE = EvaMood(R.drawable.eva_announce)
    val GREET = EvaMood(R.drawable.eva_greet_left)
    val LISTEN = EvaMood(R.drawable.eva_listen_left)
    val CUTE = EvaMood(R.drawable.eva_cute)
    val CONNECTING = EvaMood(R.drawable.eva_connecting)

    /** eva-36 全套 35 张（去掉重复的左右副本）。 */
    val ALL: List<EvaMood> = listOf(
        EvaMood(R.drawable.eva_idle_left),
        EvaMood(R.drawable.eva_announce),
        EvaMood(R.drawable.eva_beads),
        EvaMood(R.drawable.eva_birthday),
        EvaMood(R.drawable.eva_blue_lens),
        EvaMood(R.drawable.eva_connecting),
        EvaMood(R.drawable.eva_cute),
        EvaMood(R.drawable.eva_dance),
        EvaMood(R.drawable.eva_dragon_boat),
        EvaMood(R.drawable.eva_drums),
        EvaMood(R.drawable.eva_game),
        EvaMood(R.drawable.eva_gold_sparkle),
        EvaMood(R.drawable.eva_greet_left),
        EvaMood(R.drawable.eva_hands_stars),
        EvaMood(R.drawable.eva_happy),
        EvaMood(R.drawable.eva_heart),
        EvaMood(R.drawable.eva_listen_left),
        EvaMood(R.drawable.eva_look_down),
        EvaMood(R.drawable.eva_look_left_right),
        EvaMood(R.drawable.eva_look_up),
        EvaMood(R.drawable.eva_mid_autumn),
        EvaMood(R.drawable.eva_moon),
        EvaMood(R.drawable.eva_morning),
        EvaMood(R.drawable.eva_music),
        EvaMood(R.drawable.eva_new_year),
        EvaMood(R.drawable.eva_point),
        EvaMood(R.drawable.eva_rainbow),
        EvaMood(R.drawable.eva_sad),
        EvaMood(R.drawable.eva_sax),
        EvaMood(R.drawable.eva_search),
        EvaMood(R.drawable.eva_shy),
        EvaMood(R.drawable.eva_sing),
        EvaMood(R.drawable.eva_sleep),
        EvaMood(R.drawable.eva_star_orbit),
        EvaMood(R.drawable.eva_wooden_fish),
    )

    /** 待机随机池：避开“连接中”和喇叭，这两种只在真正连接/播报时出现。 */
    val VARIETY: List<EvaMood> = ALL.filterNot { it == CONNECTING || it == ANNOUNCE }

    /** 单击时只从情绪类里抽，避免抽到生日/节日/木鱼这种场景表情。 */
    val EMOTIONS: List<EvaMood> = listOf(
        CUTE,
        HAPPY,
        EvaMood(R.drawable.eva_heart),
        EvaMood(R.drawable.eva_shy),
        EvaMood(R.drawable.eva_sad),
        EvaMood(R.drawable.eva_sleep),
        EvaMood(R.drawable.eva_beads),
        EvaMood(R.drawable.eva_gold_sparkle),
        EvaMood(R.drawable.eva_star_orbit),
        EvaMood(R.drawable.eva_morning),
        EvaMood(R.drawable.eva_rainbow),
        EvaMood(R.drawable.eva_hands_stars),
    )
}

/**
 * 悬浮球表情总线。
 *
 * 聊天/语音/播放只报告“现在是什么状态”，由 [FloatingBallOverlay] 决定最终画面。
 * 临时表情到时会自动回到待机；待机时会从 35 张里随机换表情。
 */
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

    fun thinking() = show(EvaMoods.THINKING)
    fun happy() = show(EvaMoods.HAPPY, 1_600)
    fun announce() = show(EvaMoods.ANNOUNCE, 1_800)
    fun greet() = show(EvaMoods.GREET, 320)
    fun listen() = show(EvaMoods.LISTEN, 900)
    fun cute() = show(EvaMoods.CUTE, 1_400)
    fun connecting() = show(EvaMoods.CONNECTING, 800)

    fun randomVariation() {
        show(EvaMoods.VARIETY[Random.nextInt(EvaMoods.VARIETY.size)], 1_600)
    }

    /** 单击：随机换一个情绪表情，不打开聊天。 */
    fun randomEmotion() {
        show(EvaMoods.EMOTIONS[Random.nextInt(EvaMoods.EMOTIONS.size)], 1_600)
    }

    fun clear() {
        clearJob?.cancel()
        clearJob = null
        _mood.value = null
    }
}
