package com.catclaw.music.kt.core.ai

import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** M1：长历史压缩、当前 user 保留、context overflow 重试与 trace。 */
class AgentServiceCompactionTest {

    private class Script(private val throwOverflowOnce: Boolean = false) {
        val requests = mutableListOf<List<ChatMessage>>()
        private var calls = 0

        fun chat(
            messages: List<ChatMessage>,
            tools: List<ToolDefinition>?,
            onDelta: ((LlmStreamDelta) -> Unit)?,
        ): LlmResponse {
            requests += messages
            calls++
            if (throwOverflowOnce && calls == 1) {
                throw RuntimeException("maximum context length exceeded")
            }
            return LlmResponse(content = "answer-$calls", finishReason = "stop")
        }
    }

    private fun service(
        script: Script,
        contextWindow: Int = 8_192,
        summaries: MutableList<String> = mutableListOf(),
    ) = AgentService(
        chat = script::chat,
        tools = emptyList(),
        systemPrompt = { "SYS" },
        contextWindowTokens = { contextWindow },
        maxOutputTokens = { 1_024 },
        summarizer = { transcript ->
            summaries += transcript
            "SUMMARY: 用户想要夜曲，已确认播放"
        },
    )

    @Test
    fun longHistoryIsSummarizedAndCurrentUserIsKept() = runTest {
        val script = Script()
        val summaries = mutableListOf<String>()
        val agent = service(script, summaries = summaries)

        agent.history.add(ChatMessage("system", "SYS"))
        agent.history.add(ChatMessage("user", "老问题"))
        agent.history.add(ChatMessage("assistant", "老回答"))
        repeat(30) {
            agent.history.add(ChatMessage("user", "旧消息 $it " + "x".repeat(2_000)))
            agent.history.add(ChatMessage("assistant", "旧回答 $it " + "y".repeat(2_000)))
        }
        agent.history.add(ChatMessage("user", "当前问题"))
        // prepareRequest 由 sendMessage 触发；直接调用私有入口不可行，这里发送一条新消息，
        // 让当前 user 之前的历史成为待压缩范围。
        agent.sendMessage("当前问题")

        assertTrue("应触发摘要", summaries.isNotEmpty())
        val lastRequest = script.requests.last()
        assertTrue("摘要应进入请求", lastRequest.any { it.role == "system" && it.content.contains("SUMMARY") })
        assertEquals("当前问题", lastRequest.last { it.role == "user" }.content)
        assertEquals("assistant", agent.lastTrace?.stopReason)
    }

    @Test
    fun contextOverflowRetriesOnceAfterCompaction() = runTest {
        val script = Script(throwOverflowOnce = true)
        val agent = service(script)

        val reply = agent.sendMessage("播放夜曲")

        assertEquals("answer-2", reply.content)
        assertEquals(2, script.requests.size)
        assertEquals("assistant", agent.lastTrace?.stopReason)
    }

    @Test
    fun toolResultsArePrunedToAValidJsonEnvelope() = runTest {
        val content = "z".repeat(20_000)
        val tool = object : AgentTool {
            override val name = "big"
            override val description = "big"
            override val properties: Map<String, ToolParamSchema> = emptyMap()
            override val required: List<String> = emptyList()
            override val isReadOnly = true
            override suspend fun execute(argumentsJson: String): String =
                """{"ok":true,"content":"$content"}"""
        }
        val script = Script()
        // 先用 tool call，再返回文本；Script 目前固定文本，改用两段响应的小脚本。
        val responses = ArrayDeque(
            listOf(
                LlmResponse(toolCalls = listOf(ToolCall(id = "c", name = "big", arguments = "{}"))),
                LlmResponse(content = "done"),
            ),
        )
        val agent = AgentService(
            chat = { _, _, _ -> responses.removeFirst() },
            tools = listOf(tool),
            systemPrompt = { "SYS" },
            contextWindowTokens = { 8_192 },
            maxOutputTokens = { 1_024 },
        )
        agent.sendMessage("go")

        val toolMessage = agent.history.first { it.role == "tool" }
        val json = Json.parseToJsonElement(toolMessage.content) as JsonObject
        assertEquals(true, json["_truncated"]?.jsonPrimitive?.content?.toBoolean())
        assertTrue(toolMessage.content.length <= ToolResultPruner.THRESHOLD_CHARS)
    }
}
