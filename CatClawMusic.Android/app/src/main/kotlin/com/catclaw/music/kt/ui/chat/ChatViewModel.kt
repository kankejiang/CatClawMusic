package com.catclaw.music.kt.ui.chat

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.ai.AgentPermission
import com.catclaw.music.kt.core.ai.AgentConfirmation
import com.catclaw.music.kt.core.ai.AgentRunPolicy
import com.catclaw.music.kt.core.ai.AgentService
import com.catclaw.music.kt.core.ai.ChatAttachment
import com.catclaw.music.kt.core.ai.ChatMessage
import com.catclaw.music.kt.core.ai.ChatSession
import com.catclaw.music.kt.core.ai.StoredMessage
import com.catclaw.music.kt.core.ai.ToolApprovalRequest
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.agent.AgentToolUiEventBus
import com.catclaw.music.kt.agent.MediaAgentEvent
import com.catclaw.music.kt.data.ai.AgentPlanStore
import com.catclaw.music.kt.core.ai.AgentVoiceOptions
import com.catclaw.music.kt.data.ai.ChatMemoryStore
import com.catclaw.music.kt.ui.FloatingBallFace
import com.catclaw.music.kt.ui.chat.voice.TtsSettingsStore
import com.catclaw.music.kt.data.ai.LlmConfigStore
import com.catclaw.music.kt.data.db.ChatDao
import com.catclaw.music.kt.data.db.entity.ChatMessageEntity
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/**
 * Yuki 聊天页的宿主，对应 MAUI `SearchViewModel` 的聊天域分部。
 * 会话逻辑本身在 `:core` 的 [ChatSession]（可 JVM 测），这里只做依赖装配与协程生命周期。
 */
@HiltViewModel
class ChatViewModel @Inject constructor(
    @ApplicationContext context: Context,
    private val agent: AgentService,
    private val chatDao: ChatDao,
    private val configStore: LlmConfigStore,
    private val player: PlayerController,
    private val session: PlaybackSessionStarter,
    private val words: com.catclaw.music.kt.core.ai.YukiWordLibrary,
    private val memory: ChatMemoryStore,
    private val planStore: AgentPlanStore,
    private val ttsStore: TtsSettingsStore,
    private val toolEvents: AgentToolUiEventBus,
) : ViewModel() {

    private val _agentCards = MutableStateFlow<List<MediaAgentEvent>>(emptyList())
    private val _draft = MutableStateFlow<String?>(null)
    val draft: StateFlow<String?> = _draft.asStateFlow()

    fun setDraft(text: String) {
        _draft.value = text
    }

    fun consumeDraft() {
        _draft.value = null
    }

    val agentCards: StateFlow<List<MediaAgentEvent>> = _agentCards.asStateFlow()

    init {
        viewModelScope.launch {
            toolEvents.events.collect { event ->
                _agentCards.value = (listOf(event) + _agentCards.value)
                    .distinctBy { it.id }
                    .take(3)
            }
        }
    }

    fun dismissAgentCard(id: String) {
        _agentCards.value = _agentCards.value.filterNot { it.id == id }
    }

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    val chat = ChatSession(
        agentSend = { text, onPartial -> agent.sendMessage(text, onPartial) },
        agentSendAttachments = { text, attachments, onPartial ->
            agent.sendMessage(text, attachments, onPartial)
        },
        agentSendVoice = { text, onPartial ->
            agent.sendMessage(
                text,
                emptyList(),
                onPartial = onPartial,
                voice = AgentVoiceOptions(
                    extraPrompt = ttsStore.voicePrompt.value,
                    thinkingEnabled = ttsStore.voiceThinking.value,
                ),
            )
        },
        localCommand = { text ->
            // 顺序照 MAUI：基础播放指令 → 人格词库回复 → 都没有才落到"未配置"提示
            agent.tryLocalCommand(text) ?: words.reply(text)?.let {
                ChatMessage(role = "assistant", content = it)
            }
        },
        isConfigured = configStore::isConfigured,
        persist = { role, content ->
            chatDao.insert(ChatMessageEntity(role = role, content = content, timestamp = System.currentTimeMillis()))
            // 与 MAUI 同一取舍：每存一条顺手查一次总量，超 1000 才裁
            if (chatDao.count() > CHAT_TRIM_KEEP) chatDao.trimKeepingNewest(CHAT_TRIM_KEEP)
            // 存消息的这条缝同时是"喂长期记忆"的唯一入口：用户和 Yuki 说的每句话都经过这里。
            // 攒够一批就后台问一次模型"有什么值得记的"；没配置模型时不问，但把缓冲丢掉 ——
            // 留着的话，用户哪天配好模型会突然被翻旧账。
            if (memory.record(role, content)) {
                if (configStore.isConfigured()) {
                    viewModelScope.launch { memory.extractWith(agent::quickAsk) }
                } else {
                    memory.dropPending()
                }
            }
        },
        loadRecent = { limit -> chatDao.recent(limit).map { StoredMessage(it.id, it.role, it.content) } },
        loadOlder = { beforeId, limit ->
            chatDao.olderThan(beforeId, limit).map { StoredMessage(it.id, it.role, it.content) }
        },
    )

    val messages = chat.messages
    val thinking = chat.thinking

    private var wasThinking = false

    init {
        viewModelScope.launch {
            chat.thinking.collect { thinking ->
                if (thinking) {
                    wasThinking = true
                    FloatingBallFace.thinking()
                } else if (wasThinking) {
                    wasThinking = false
                    FloatingBallFace.happy()
                }
            }
        }
    }
    val completedTurns = chat.completedTurns
    val agentPlan = planStore.plan

    /** 顶栏标题：当前生效的模型配置名（MAUI 的 `AgentName` 同源） */
    val title = configStore.currentName

    private val _policy = MutableStateFlow(loadPolicy())
    val policy: StateFlow<AgentRunPolicy> = _policy.asStateFlow()

    private val _approval = MutableStateFlow<ToolApprovalRequest?>(null)
    val approval: StateFlow<ToolApprovalRequest?> = _approval.asStateFlow()
    private var approvalResult: CompletableDeferred<Boolean>? = null

    private var sendJob: Job? = null

    init {
        agent.runPolicy = _policy.value
        agent.approvalHandler = { request ->
            val result = CompletableDeferred<Boolean>()
            approvalResult = result
            _approval.value = request
            try {
                result.await()
            } finally {
                if (_approval.value === request) _approval.value = null
                if (approvalResult === result) approvalResult = null
            }
        }
    }

    fun open() {
        viewModelScope.launch {
            chat.open()
            // UI 历史与模型上下文必须来自同一批消息；否则重启后看起来能接着聊，模型其实什么都不记得。
            agent.restoreConversation(
                // 只恢复真正落库的消息；空历史时那条本地问候不是用户对话，不应进模型上下文。
                chat.messages.value.asReversed()
                    .filter { it.id > 0 }
                    .map { ChatMessage(role = it.role, content = it.content) },
            )
        }
    }

    /** 同一时刻只允许一条在途请求；[stop] 通过取消这个 Job 生效 */
    fun send(text: String, attachments: List<ChatAttachment> = emptyList()) {
        if (sendJob?.isActive == true) return
        sendJob = viewModelScope.launch { chat.send(text, attachments) }
    }

    /** 语音通话用：等这一轮完整结束后返回最新回复文本。 */
    suspend fun sendAndAwait(text: String): String = sendAndStream(text) {}

    /**
     * 语音通话的流式入口：正文增量实时回调，聊天气泡/持久化仍走 [ChatSession]。
     * 调用方负责在结束前把剩余文本 flush 给 TTS。
     */
    suspend fun sendAndStream(text: String, onDelta: (String) -> Unit): String {
        if (sendJob?.isActive == true) return ""
        chat.send(text, emptyList(), onDelta, voiceMode = true)
        // ChatSession 的消息列表是最新在前（append 用 listOf(bubble) + it），
        // 所以最新回复是 firstOrNull，不是 lastOrNull；后者会永远拿到最早的历史问候。
        return chat.messages.value.firstOrNull { it.role == "assistant" }?.content.orEmpty()
    }

    fun stop() {
        sendJob?.cancel()
    }

    fun loadMore() {
        viewModelScope.launch { chat.loadMore() }
    }

    /** 点气泡里的歌曲卡片：把这一组卡片设为队列，从点的那首开始播 */
    fun play(card: Song, cards: List<Song>) {
        if (cards.isEmpty()) return
        session.ensure()
        player.playSongs(cards, startIndex = cards.indexOf(card).coerceAtLeast(0))
    }

    fun setPermission(permission: AgentPermission) = updatePolicy(_policy.value.copy(permission = permission))

    fun setPlanMode(enabled: Boolean) = updatePolicy(_policy.value.copy(planMode = enabled))

    fun approvePlan() {
        planStore.approve() ?: return
        updatePolicy(_policy.value.copy(planMode = false))
        viewModelScope.launch { chat.send("计划已批准，请按上面的步骤开始执行。") }
    }

    fun revisePlan() {
        planStore.clearReview()
        updatePolicy(_policy.value.copy(planMode = true))
    }

    fun resolveApproval(approved: Boolean) {
        approvalResult?.complete(approved)
    }

    private fun updatePolicy(policy: AgentRunPolicy) {
        _policy.value = policy
        agent.runPolicy = policy
        prefs.edit()
            .putInt(KEY_PERMISSION, policy.permission.ordinal)
            .putBoolean(KEY_PLAN, policy.planMode)
            .putInt(KEY_CONFIRMATION, policy.confirmation.ordinal)
            .apply()
    }

    private fun loadPolicy(): AgentRunPolicy = AgentRunPolicy(
        permission = AgentPermission.entries.getOrElse(prefs.getInt(KEY_PERMISSION, 0)) { AgentPermission.FULL },
        planMode = prefs.getBoolean(KEY_PLAN, false),
        confirmation = AgentConfirmation.entries.getOrElse(prefs.getInt(KEY_CONFIRMATION, 0)) {
            AgentConfirmation.ALWAYS
        },
    )

    override fun onCleared() {
        approvalResult?.complete(false)
        super.onCleared()
    }

    private companion object {
        const val CHAT_TRIM_KEEP = 1_000
        const val PREFS = "chat_plus_policy"
        const val KEY_PERMISSION = "permission"
        const val KEY_PLAN = "plan_mode"
        const val KEY_CONFIRMATION = "confirmation"
    }
}
