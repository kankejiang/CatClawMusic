package com.catclaw.music.kt

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/** Agent 媒体工具的接线/风险/技能门禁，避免编译通过但模型根本看不到。 */
class MediaAgentToolsTest {

    private val root by lazy {
        var dir: File? = File(".").absoluteFile
        while (dir != null && !File(dir, "data/src/main/kotlin").isDirectory) dir = dir.parentFile
        require(dir != null)
        dir
    }

    private fun source(path: String) = File(root, path).readText()

    @Test
    fun `媒体工具全部接线并标了风险`() {
        val tools = source("app/src/main/kotlin/com/catclaw/music/kt/agent/MediaAgentTools.kt")
        val aiModule = source("app/src/main/kotlin/com/catclaw/music/kt/di/AiModule.kt")
        listOf(
            "get_current_lyrics", "search_lyrics", "match_lyrics", "apply_lyrics",
            "set_lyrics_display", "seek_to_lyric", "search_covers", "apply_cover",
            "get_song_metadata", "search_online_metadata", "prepare_metadata_update",
            "apply_metadata_update",
        ).forEach { name ->
            assertTrue("缺少工具 $name", tools.contains("name = \"$name\""))
        }
        assertTrue("写工具没有 EXTERNAL 风险", tools.contains("AgentToolRisk.EXTERNAL"))
        assertTrue("没有把媒体工具并入 AgentService", aiModule.contains("tools.all + mediaTools.all"))
    }

    @Test
    fun `写工具受 media-metadata 技能门禁`() {
        val agent = source("core/src/main/kotlin/com/catclaw/music/kt/core/ai/AgentService.kt")
        val skills = source("core/src/main/kotlin/com/catclaw/music/kt/core/ai/AgentSkills.kt")
        assertTrue("没有媒体工具组", agent.contains("LYRICS") && agent.contains("COVER") && agent.contains("METADATA"))
        assertTrue("写工具没有技能门禁", agent.contains("\"media-metadata\" in loadedSkills"))
        assertTrue("没有 media-metadata 技能", skills.contains("name = \"media-metadata\""))
    }

    @Test
    fun `候选只通过 id 写回且写前检查权限`() {
        val tools = source("app/src/main/kotlin/com/catclaw/music/kt/agent/MediaAgentTools.kt")
        val store = source("app/src/main/kotlin/com/catclaw/music/kt/agent/AgentCandidateStore.kt")
        assertTrue("没有候选存储", store.contains("lyrics(") && store.contains("cover("))
        assertTrue("写入没按 candidate_id 回查", tools.contains("candidates.lyrics(") && tools.contains("candidates.cover("))
        assertTrue("写文件没检查所有文件权限", tools.contains("Environment.isExternalStorageManager()"))
        assertTrue("元数据没有先 diff 再写", tools.contains("prepare_metadata_update") && tools.contains("apply_metadata_update"))
    }

    @Test
    fun `工具结果能进聊天卡片`() {
        val vm = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatViewModel.kt")
        val screen = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatScreen.kt")
        val cards = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/AgentToolCards.kt")
        assertTrue("ViewModel 没收集工具事件", vm.contains("AgentToolUiEventBus") && vm.contains("agentCards"))
        assertTrue("聊天页没渲染卡片", screen.contains("AgentToolCardStrip("))
        assertTrue("缺少歌词/封面/元数据卡片", cards.contains("LyricsCandidates") && cards.contains("CoverCandidates") && cards.contains("MetadataDiff"))
    }
}
