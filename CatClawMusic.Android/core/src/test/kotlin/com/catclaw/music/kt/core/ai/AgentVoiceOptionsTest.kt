package com.catclaw.music.kt.core.ai

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AgentVoiceOptionsTest {

    @Test
    fun voicePromptAndDisabledThinkingApplyOnlyToTheRequest() = runTest {
        val requests = mutableListOf<List<ChatMessage>>()
        val efforts = mutableListOf<String?>()
        val agent = AgentService(
            chat = { _, _, _ -> error("普通通道不应被调用") },
            chatWithEffort = { messages, _, _, effort ->
                requests += messages
                efforts += effort
                LlmResponse(content = "好呀")
            },
            tools = emptyList(),
            systemPrompt = { "SYS" },
        )

        agent.sendMessage(
            "你好",
            emptyList(),
            voice = AgentVoiceOptions(extraPrompt = "叫我老板", thinkingEnabled = false),
        )

        val request = requests.single()
        assertTrue(request.any { it.role == "system" && it.content.contains("语音通话") })
        assertTrue(request.any { it.role == "system" && it.content.contains("叫我老板") })
        assertEquals("disabled", efforts.single())
        assertFalse(agent.history.any { it.role == "system" && it.content.contains("语音通话") })

        agent.clearConversation()
        agent.sendMessage(
            "复杂问题",
            emptyList(),
            voice = AgentVoiceOptions(thinkingEnabled = true),
        )
        assertNull(efforts.last())
    }
}
