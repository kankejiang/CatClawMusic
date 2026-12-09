package com.catclaw.music.kt.di

import com.catclaw.music.kt.agent.MediaAgentTools
import com.catclaw.music.kt.agent.MemoryAgentTools
import com.catclaw.music.kt.agent.OnlineAgentTools
import com.catclaw.music.kt.agent.PlaybackAgentTools
import com.catclaw.music.kt.core.ai.AgentService
import com.catclaw.music.kt.core.ai.OpenAiCompatibleClient
import com.catclaw.music.kt.core.ai.YukiWordLibrary
import com.catclaw.music.kt.data.ai.ChatMemoryStore
import com.catclaw.music.kt.data.ai.LlmConfigStore
import com.catclaw.music.kt.data.ai.MusicAgentTools
import com.catclaw.music.kt.data.ai.MusicLibrarySnapshot
import com.catclaw.music.kt.data.ai.OkHttpLlmTransport
import dagger.Module
import dagger.Provides
import dagger.hilt.InstallIn
import dagger.hilt.components.SingletonComponent
import javax.inject.Qualifier
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

@Qualifier
@Retention(AnnotationRetention.BINARY)
annotation class FloatingVoiceAgent

/**
 * 应用外全屏语音悬浮窗用的 Agent。
 *
 * 它不能从 Activity/ViewModel 里拿：悬浮窗是 WindowManager 窗口，没有 ViewModelStore。
 * 这里在 Singleton 里单独建一份 Agent，和聊天页的 Agent 共享配置、音乐工具与记忆，
 * 但不共享会话历史，避免在应用外说的话和聊天页的上下文互相覆盖。
 */
@Module
@InstallIn(SingletonComponent::class)
object FloatingVoiceAgentModule {

    @Provides
    @Singleton
    @FloatingVoiceAgent
    fun client(configStore: LlmConfigStore): OpenAiCompatibleClient = OpenAiCompatibleClient(
        transport = OkHttpLlmTransport(),
        configProvider = configStore::current,
        fallbackProvider = configStore::fallbacks,
        globalReasoningEffort = configStore::reasoningEffort,
    )

    @Provides
    @Singleton
    @FloatingVoiceAgent
    fun agent(
        @FloatingVoiceAgent client: OpenAiCompatibleClient,
        configStore: LlmConfigStore,
        tools: MusicAgentTools,
        words: YukiWordLibrary,
        memory: ChatMemoryStore,
        snapshot: MusicLibrarySnapshot,
        mediaTools: MediaAgentTools,
        playbackTools: PlaybackAgentTools,
        memoryTools: MemoryAgentTools,
        onlineTools: OnlineAgentTools,
    ): AgentService = AgentService(
        chat = { messages, defs, onDelta ->
            withContext(Dispatchers.IO) { client.chat(messages, defs, onDelta) }
        },
        chatWithEffort = { messages, defs, onDelta, effort ->
            withContext(Dispatchers.IO) { client.chat(messages, defs, onDelta, effort) }
        },
        tools = tools.all + mediaTools.all + playbackTools.all + memoryTools.all + onlineTools.all,
        systemPrompt = { AiModule.SYSTEM_PROMPT },
        maxToolRounds = configStore::maxToolRounds,
        contextWindowTokens = { configStore.current().contextWindowTokens },
        maxOutputTokens = {
            val current = configStore.current()
            if (current.maxCompletionTokens > 0) current.maxCompletionTokens else current.maxTokens
        },
        searchSongs = tools::searchCards,
        volumePercent = tools::volumePercent,
        personalityKnowledge = { words.knowledgePrompt() },
        memoryProvider = memory::promptText,
        librarySnapshotProvider = snapshot::text,
    )
}
