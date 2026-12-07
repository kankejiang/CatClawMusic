package com.catclaw.music.kt.core.ai

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject

/**
 * 工具结果的头尾裁剪（对齐 DSH compaction-tool-result-pruner 的思路）：
 * 超出阈值时保留开头与结尾，中间明确标记，而不是只留开头。
 *
 * 工具结果大多是 JSON；能识别对象时只截断长字符串字段并保留结构，
 * 避免模型收到一个被砍断、无法解析的 JSON。无法解析时退回纯文本头尾裁剪。
 * 原始结果不在这里持久化；需要更多信息应重新调用工具并缩小参数。
 */
object ToolResultPruner {

    const val THRESHOLD_CHARS = 8_192
    const val HEAD_CHARS = 4_096
    const val TAIL_CHARS = 1_024

    private const val JSON_FIELD_LIMIT = 2_048
    private val JSON = Json { ignoreUnknownKeys = true }

    fun prune(value: String): String {
        if (value.length <= THRESHOLD_CHARS) return value
        val parsed = runCatching { JSON.parseToJsonElement(value) }.getOrNull()
        if (parsed is JsonObject) {
            val objectResult = runCatching { truncateObject(parsed, value.length) }.getOrNull()
            if (objectResult != null && objectResult.length <= THRESHOLD_CHARS) return objectResult
        }
        return textHeadTail(value)
    }

    private fun truncateObject(obj: JsonObject, originalLength: Int): String {
        val out = buildJsonObject {
            obj.forEach { (key, element) ->
                when {
                    element is JsonPrimitive && element.isString && element.content.length > JSON_FIELD_LIMIT ->
                        put(key, JsonPrimitive(clipMiddle(element.content, JSON_FIELD_LIMIT)))
                    else -> put(key, element)
                }
            }
            put("_truncated", JsonPrimitive(true))
            put("_originalChars", JsonPrimitive(originalLength))
        }
        return JSON.encodeToString(JsonElement.serializer(), out)
    }

    private fun textHeadTail(value: String): String {
        val head = value.take(HEAD_CHARS)
        val tail = value.takeLast(TAIL_CHARS)
        return buildString {
            append(head)
            append("\n…[结果已裁剪，原 ")
            append(value.length)
            append(" 字符，仅保留开头与结尾]…\n")
            append(tail)
        }
    }

    private fun clipMiddle(value: String, limit: Int): String {
        val head = limit * 2 / 3
        val tail = limit - head
        if (value.length <= limit) return value
        return value.take(head) + "…[已裁剪]…" + value.takeLast(tail)
    }
}
