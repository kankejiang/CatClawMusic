package com.catclaw.music.kt.data.ai

import android.content.Context
import com.catclaw.music.kt.core.ai.AgentPlan
import com.catclaw.music.kt.core.ai.AgentPlanStep
import com.catclaw.music.kt.core.ai.AgentPlanStepStatus
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.jsonObject

/**
 * 当前会话的计划/任务清单。只存一份，随聊天页存在；不进入 Room 消息表，
 * 避免为一条 UI 状态扩聊天协议。重置所有设置时随 `agent_plan` 一起清掉。
 */
@Singleton
class AgentPlanStore @Inject constructor(
    @ApplicationContext context: Context,
) {
    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val _plan = MutableStateFlow(load())
    val plan: StateFlow<AgentPlan?> = _plan.asStateFlow()

    fun update(objective: String, steps: List<AgentPlanStep>) {
        val clean = steps
            .map { it.copy(title = it.title.trim().take(MAX_STEP_CHARS)) }
            .filter { it.title.isNotEmpty() }
            .take(MAX_STEPS)
        if (objective.isBlank() && clean.isEmpty()) return
        save(
            AgentPlan(
                objective = objective.trim().take(MAX_OBJECTIVE_CHARS),
                steps = clean,
                updatedAt = System.currentTimeMillis(),
            ),
        )
    }

    /** 计划模式结束：保存 Markdown 计划，等待聊天页确认 */
    fun review(markdown: String) {
        val current = _plan.value ?: AgentPlan(objective = "当前任务")
        save(
            current.copy(
                reviewMarkdown = markdown.trim().take(MAX_REVIEW_CHARS),
                awaitingApproval = true,
                updatedAt = System.currentTimeMillis(),
            ),
        )
    }

    /** 用户批准后清掉待审标记；步骤仍在，后续可继续更新进度 */
    fun approve(): AgentPlan? {
        val current = _plan.value ?: return null
        val next = current.copy(awaitingApproval = false, reviewMarkdown = null, updatedAt = System.currentTimeMillis())
        save(next)
        return next
    }

    fun clearReview() {
        val current = _plan.value ?: return
        save(current.copy(awaitingApproval = false, reviewMarkdown = null, updatedAt = System.currentTimeMillis()))
    }

    fun clear() {
        _plan.value = null
        prefs.edit().remove(KEY_PLAN).apply()
    }

    private fun save(plan: AgentPlan) {
        _plan.value = plan
        prefs.edit().putString(KEY_PLAN, encode(plan)).apply()
    }

    private fun load(): AgentPlan? = runCatching {
        val text = prefs.getString(KEY_PLAN, null) ?: return null
        val obj = JSON.parseToJsonElement(text) as? JsonObject ?: return null
        val objective = (obj["objective"] as? JsonPrimitive)?.content.orEmpty()
        val steps = (obj["steps"] as? JsonArray).orEmpty().mapNotNull { element ->
            val row = element as? JsonObject ?: return@mapNotNull null
            val title = (row["title"] as? JsonPrimitive)?.content?.trim().orEmpty()
            if (title.isEmpty()) return@mapNotNull null
            val status = (row["status"] as? JsonPrimitive)?.content.orEmpty()
            AgentPlanStep(
                title = title,
                status = AgentPlanStepStatus.entries.firstOrNull { it.name.equals(status, ignoreCase = true) }
                    ?: AgentPlanStepStatus.PENDING,
            )
        }
        AgentPlan(
            objective = objective,
            steps = steps,
            reviewMarkdown = (obj["reviewMarkdown"] as? JsonPrimitive)?.content?.takeIf { it.isNotBlank() },
            awaitingApproval = (obj["awaitingApproval"] as? JsonPrimitive)?.booleanOrNull ?: false,
            updatedAt = (obj["updatedAt"] as? JsonPrimitive)?.longOrNull ?: 0L,
        )
    }.getOrNull()

    private fun encode(plan: AgentPlan): String {
        val obj = buildJsonObject {
            put("objective", JsonPrimitive(plan.objective))
            put("steps", buildJsonArray {
                plan.steps.forEach { step ->
                    add(buildJsonObject {
                        put("title", JsonPrimitive(step.title))
                        put("status", JsonPrimitive(step.status.name))
                    })
                }
            })
            plan.reviewMarkdown?.let { put("reviewMarkdown", JsonPrimitive(it)) }
            put("awaitingApproval", JsonPrimitive(plan.awaitingApproval))
            put("updatedAt", JsonPrimitive(plan.updatedAt))
        }
        return JSON.encodeToString(JsonElement.serializer(), obj)
    }

    companion object {
        const val PREFS = "agent_plan"
        private const val KEY_PLAN = "current_plan"
        private const val MAX_STEPS = 12
        private const val MAX_STEP_CHARS = 120
        private const val MAX_OBJECTIVE_CHARS = 200
        private const val MAX_REVIEW_CHARS = 12_000
        private val JSON = Json { ignoreUnknownKeys = true }
    }
}
