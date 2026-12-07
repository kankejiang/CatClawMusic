package com.catclaw.music.kt.core.ai

/**
 * 语音通话专用的单轮选项。只影响本次请求的 system prompt 与推理力度，
 * 不写进持久历史；退出通话后普通聊天仍走原配置。
 */
data class AgentVoiceOptions(
    /** 用户自定义的语音通话补充提示词；为空时只使用内置的通话风格约束。 */
    val extraPrompt: String = "",
    /** false 时给模型传 reasoning_effort=disabled，优先首句速度。 */
    val thinkingEnabled: Boolean = false,
)
