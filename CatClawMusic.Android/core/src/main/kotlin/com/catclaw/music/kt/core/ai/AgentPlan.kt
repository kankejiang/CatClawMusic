package com.catclaw.music.kt.core.ai

enum class AgentPlanStepStatus {
    PENDING,
    IN_PROGRESS,
    COMPLETED,
}

data class AgentPlanStep(
    val title: String,
    val status: AgentPlanStepStatus = AgentPlanStepStatus.PENDING,
)

/**
 * Yuki 在聊天里维护的计划。状态由 [AgentPlanStore] 持久化；
 * [awaitingApproval] 只表示计划模式下的“等待用户确认”，不是写权限本身。
 */
data class AgentPlan(
    val objective: String,
    val steps: List<AgentPlanStep> = emptyList(),
    val reviewMarkdown: String? = null,
    val awaitingApproval: Boolean = false,
    val updatedAt: Long = 0L,
) {
    val completed: Int get() = steps.count { it.status == AgentPlanStepStatus.COMPLETED }
    val inProgress: AgentPlanStep? get() = steps.firstOrNull { it.status == AgentPlanStepStatus.IN_PROGRESS }
}
