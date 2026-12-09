package com.catclaw.music.kt.agent

import com.catclaw.music.kt.core.ai.AgentTool
import com.catclaw.music.kt.core.ai.AgentToolGroup
import com.catclaw.music.kt.core.ai.AgentToolRisk
import com.catclaw.music.kt.core.ai.ChatMemoryRules
import com.catclaw.music.kt.core.ai.ToolParamSchema
import com.catclaw.music.kt.data.ai.ChatMemoryStore
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/** 显式长期记忆：记住 / 忘掉 / 查看。写入走工具审批。 */
@Singleton
class MemoryAgentTools @Inject constructor(
    private val memory: ChatMemoryStore,
) {

    val all: List<AgentTool> = listOf(Remember(), Forget(), GetPreferences())

    private inner class Remember : AgentTool {
        override val name = "remember"
        override val description = "明确记住一条长期偏好或用户信息，例如“我不喜欢电音”“称呼我小名”。"
        override val properties = mapOf(
            "content" to ToolParamSchema("string", "要记住的内容"),
            "category" to ToolParamSchema(
                "string",
                "分类：preference/user_profile/personal/habit，默认 preference",
                listOf("preference", "user_profile", "personal", "habit"),
            ),
            "importance" to ToolParamSchema("integer", "重要度 1-10，默认 5"),
        )
        override val required = listOf("content")
        override val isReadOnly = false
        override val group = AgentToolGroup.MEMORY
        override val risk = AgentToolRisk.WRITE

        override suspend fun execute(argumentsJson: String): String {
            val content = argString(argumentsJson, "content").trim()
            if (content.isEmpty()) return error("请提供要记住的内容")
            val category = argString(argumentsJson, "category").trim()
                .takeIf { it in CATEGORIES }
                ?: ChatMemoryRules.CATEGORY_PREFERENCE
            val importance = (argInt(argumentsJson, "importance") ?: ChatMemoryRules.DEFAULT_IMPORTANCE)
                .coerceIn(1, 10)
            val added = memory.add(content, category, importance)
            return buildJsonObject {
                put("success", added)
                put("message", if (added) "已记住这条偏好" else "这句话不值得写入长期记忆")
            }.toString()
        }
    }

    private inner class Forget : AgentTool {
        override val name = "forget"
        override val description = "忘掉一条长期记忆。优先用 memory_id；用 query 模糊匹配时若命中多条，只返回候选不删除。"
        override val properties = mapOf(
            "memory_id" to ToolParamSchema("string", "要删除的记忆 ID"),
            "query" to ToolParamSchema("string", "按内容片段查找；多条命中时返回候选"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = false
        override val group = AgentToolGroup.MEMORY
        override val risk = AgentToolRisk.WRITE

        override suspend fun execute(argumentsJson: String): String {
            val id = argString(argumentsJson, "memory_id").trim()
            val query = argString(argumentsJson, "query").trim()
            if (id.isEmpty() && query.isEmpty()) return error("请提供 memory_id 或 query")
            val items = memory.items.value
            if (id.isNotEmpty()) {
                val target = items.firstOrNull { it.id == id } ?: return error("没有找到这条记忆")
                memory.remove(target.id)
                return buildJsonObject {
                    put("success", true)
                    put("removed", target.content)
                }.toString()
            }
            val hits = items.filter { it.content.contains(query, ignoreCase = true) }
            if (hits.isEmpty()) return error("没有找到匹配的记忆")
            if (hits.size > 1) {
                return buildJsonObject {
                    put("success", false)
                    put("message", "命中多条，未删除；请指定 memory_id")
                    put("candidates", buildJsonArray {
                        hits.take(8).forEach { item ->
                            add(buildJsonObject {
                                put("memory_id", item.id)
                                put("content", item.content)
                            })
                        }
                    })
                }.toString()
            }
            memory.remove(hits.first().id)
            return buildJsonObject {
                put("success", true)
                put("removed", hits.first().content)
            }.toString()
        }
    }

    private inner class GetPreferences : AgentTool {
        override val name = "get_preferences"
        override val description = "查看当前长期记忆（用户偏好、个人信息、习惯）。"
        override val properties = mapOf(
            "category" to ToolParamSchema("string", "可选：只查看某个分类"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.MEMORY

        override suspend fun execute(argumentsJson: String): String {
            val category = argString(argumentsJson, "category").trim()
            val items = memory.items.value
                .filter { category.isBlank() || it.category == category }
                .sortedByDescending { it.importance }
                .take(20)
            return buildJsonObject {
                put("success", true)
                put("items", buildJsonArray {
                    items.forEach { item ->
                        add(buildJsonObject {
                            put("memory_id", item.id)
                            put("category", item.category)
                            put("content", item.content)
                            put("importance", item.importance)
                        })
                    }
                })
            }.toString()
        }
    }

    private fun parse(json: String): JsonObject? = runCatching {
        Json.parseToJsonElement(json) as? JsonObject
    }.getOrNull()

    private fun argString(json: String, key: String): String =
        parse(json)?.get(key)?.jsonPrimitive?.contentOrNull.orEmpty()

    private fun argInt(json: String, key: String): Int? = argString(json, key).toIntOrNull()

    private fun error(message: String) = buildJsonObject {
        put("success", false)
        put("error", message)
    }.toString()

    private companion object {
        val CATEGORIES = setOf(
            ChatMemoryRules.CATEGORY_PREFERENCE,
            ChatMemoryRules.CATEGORY_USER_PROFILE,
            ChatMemoryRules.CATEGORY_PERSONAL,
            ChatMemoryRules.CATEGORY_HABIT,
        )
    }
}
