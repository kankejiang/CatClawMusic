package com.catclaw.music.kt.core.ai

/**
 * 最近一轮 Agent 的诊断快照。只用于设置页诊断，不参与聊天协议；
 * 进程重启后为空是预期行为。
 */
object AgentTraceLog {
    @Volatile
    var last: AgentTrace? = null
        private set

    fun record(trace: AgentTrace?) {
        last = trace
    }
}
