package com.catclaw.music.kt.core.ai

/** 一轮 Agent 执行的可观测摘要，供诊断与场景测试使用。 */
data class AgentTrace(
    var rounds: Int = 0,
    var toolCalls: Int = 0,
    var compactions: Int = 0,
    var estimatedTokens: Int = 0,
    var stopReason: String = "",
)
