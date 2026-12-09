package com.catclaw.music.kt

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/** 第二批 Agent 工具（在线/播放/记忆）的接线、风险和技能门禁。 */
class AgentNextBatchTest {

    private val root by lazy {
        var dir: File? = File(".").absoluteFile
        while (dir != null && !File(dir, "data/src/main/kotlin").isDirectory) dir = dir.parentFile
        require(dir != null)
        dir
    }

    private fun source(path: String) = File(root, path).readText()

    @Test
    fun `播放工具覆盖模式睡眠和队列`() {
        val tools = source("app/src/main/kotlin/com/catclaw/music/kt/agent/PlaybackAgentTools.kt")
        listOf("set_play_mode", "sleep_timer", "queue_remove", "queue_move", "get_queue_state").forEach {
            assertTrue("缺少播放工具 $it", tools.contains("name = \"$it\""))
        }
        assertTrue("没有复用 PlayerController.setMode", tools.contains("player.setMode("))
        assertTrue("没有复用睡眠定时", tools.contains("player.startSleepTimer(") && tools.contains("player.cancelSleepTimer()"))
        assertTrue("没有复用队列删除/移动", tools.contains("player.removeFromQueue(") && tools.contains("player.moveInQueue("))
    }

    @Test
    fun `在线工具只按候选 ID 播放`() {
        val tools = source("app/src/main/kotlin/com/catclaw/music/kt/agent/OnlineAgentTools.kt")
        listOf("search_online_music", "play_online_song").forEach {
            assertTrue("缺少在线工具 $it", tools.contains("name = \"$it\""))
        }
        assertTrue("没有从候选存储回查", tools.contains("candidates.online("))
        assertTrue("没有解析直链", tools.contains("sources.url("))
        assertTrue("没有合成临时 Song", tools.contains("syntheticId(") && tools.contains("SongSource.Cache"))
        assertTrue("在线播放没有标 EXTERNAL", tools.contains("AgentToolRisk.EXTERNAL"))
        assertTrue("在线候选没有卡片事件", tools.contains("MediaAgentEvent.OnlineSongs"))
    }

    @Test
    fun `记忆工具走长期记忆存储`() {
        val tools = source("app/src/main/kotlin/com/catclaw/music/kt/agent/MemoryAgentTools.kt")
        listOf("remember", "forget", "get_preferences").forEach {
            assertTrue("缺少记忆工具 $it", tools.contains("name = \"$it\""))
        }
        assertTrue("没有复用 ChatMemoryStore.add", tools.contains("memory.add("))
        assertTrue("没有复用 ChatMemoryStore.remove", tools.contains("memory.remove("))
        assertTrue("模糊删除没有多条保护", tools.contains("命中多条，未删除"))
    }

    @Test
    fun `第二批工具接入聊天和语音 Agent`() {
        val aiModule = source("app/src/main/kotlin/com/catclaw/music/kt/di/AiModule.kt")
        val voice = source("app/src/main/kotlin/com/catclaw/music/kt/di/FloatingVoiceAgentModule.kt")
        listOf(aiModule, voice).forEach { module ->
            assertTrue("没有接入播放工具", module.contains("playbackTools.all"))
            assertTrue("没有接入记忆工具", module.contains("memoryTools.all"))
            assertTrue("没有接入在线工具", module.contains("onlineTools.all"))
        }
        assertTrue("在线工具没有技能门禁", aiModule.contains("online-music"))
        assertTrue("没有 online-music 技能", source("core/src/main/kotlin/com/catclaw/music/kt/core/ai/AgentSkills.kt").contains("name = \"online-music\""))
        assertTrue("在线结果没有聊天卡片", source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/AgentToolCards.kt").contains("OnlineSongs"))
    }
}
