package com.catclaw.music.kt.core.ai

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AgentToolPolicyTest {

    private class Fake(
        override val name: String,
        override val isReadOnly: Boolean,
        override val group: AgentToolGroup = AgentToolGroup.CORE,
        override val risk: AgentToolRisk = if (isReadOnly) AgentToolRisk.READ else AgentToolRisk.WRITE,
    ) : AgentTool {
        override val description: String = name
        override val properties: Map<String, ToolParamSchema> = emptyMap()
        override val required: List<String> = emptyList()
        override suspend fun execute(argumentsJson: String): String = """{"success":true}"""
    }

    @Test
    fun permissionDerivesFromRiskNotToolName() {
        val read = Fake("some_read", true)
        val write = Fake("some_write", false)
        val external = Fake("some_external", true, risk = AgentToolRisk.EXTERNAL)

        assertTrue(AgentRunPolicy(AgentPermission.FULL).allows(external))
        assertFalse(AgentRunPolicy(AgentPermission.LIBRARY).allows(external))
        assertTrue(AgentRunPolicy(AgentPermission.LIBRARY).allows(write))
        assertFalse(AgentRunPolicy(AgentPermission.READ_ONLY).allows(write))
        assertTrue(AgentRunPolicy(AgentPermission.READ_ONLY).allows(read))
        assertFalse(AgentRunPolicy(AgentPermission.FULL, planMode = true).allows(write))
        assertTrue(AgentRunPolicy(AgentPermission.FULL, planMode = true).allows(read))
    }

    @Test
    fun downloadAndSourceToolsAppearOnlyAfterSkillLoad() = runTest {
        val offered = mutableListOf<List<ToolDefinition>>()
        var call = 0
        val loadSkill = object : AgentTool {
            override val name = "load_skill"
            override val description = "load"
            override val properties: Map<String, ToolParamSchema> = emptyMap()
            override val required: List<String> = emptyList()
            override val isReadOnly = true
            override val group = AgentToolGroup.SKILL
            override suspend fun execute(argumentsJson: String): String = """{"success":true}"""
        }
        val download = Fake("download_file", false, AgentToolGroup.DOWNLOAD, AgentToolRisk.EXTERNAL)
        val source = Fake("update_music_source", false, AgentToolGroup.SOURCE, AgentToolRisk.EXTERNAL)
        val service = AgentService(
            chat = { _, tools, _ ->
                offered += tools.orEmpty()
                call++
                if (call == 1) {
                    LlmResponse(toolCalls = listOf(ToolCall(id = "s", name = "load_skill", arguments = """{"name":"download-workflow"}""")))
                } else {
                    LlmResponse(content = "ok")
                }
            },
            tools = listOf(loadSkill, download, source),
            systemPrompt = { "SYS" },
        )

        service.sendMessage("download a song")

        assertTrue(offered.size >= 2)
        assertTrue(offered.first().none { it.name == "download_file" })
        assertTrue(offered.first().none { it.name == "update_music_source" })
        assertTrue(offered.last().any { it.name == "download_file" })
        assertTrue(offered.last().none { it.name == "update_music_source" })
    }
}
