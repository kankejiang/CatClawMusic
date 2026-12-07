package com.catclaw.music.kt.ui.chat.voice

/** 通话设置「停顿多久算说完」，与 DSH Go 的 TurnPause 对齐。 */
enum class TurnPause(
    val hangoverMs: Long,
    val labelZh: String,
) {
    QUICK(700, "快速"),
    NORMAL(1_000, "正常"),
    PATIENT(1_600, "耐心"),
}
