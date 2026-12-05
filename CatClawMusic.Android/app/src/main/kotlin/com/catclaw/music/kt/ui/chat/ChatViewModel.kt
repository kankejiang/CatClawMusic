package com.catclaw.music.kt.ui.chat

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.ai.AgentConfirmation
import com.catclaw.music.kt.core.ai.AgentPermission
import com.catclaw.music.kt.core.ai.AgentRunPolicy
import com.catclaw.music.kt.core.ai.AgentService
import com.catclaw.music.kt.core.ai.ChatAttachment
import com.catclaw.music.kt.core.ai.ChatAttachmentKind
import com.catclaw.music.kt.core.ai.ChatMessage
import com.catclaw.music.kt.core.ai.ChatSession
import com.catclaw.music.kt.core.ai.OpenAiCompatibleClient
import com.catclaw.music.kt.core.ai.StoredMessage
import com.catclaw.music.kt.core.ai.ToolApprovalRequest
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.ai.ChatMemoryStore
import com.catclaw.music.kt.data.ai.LlmConfigStore
import com.catclaw.music.kt.data.db.ChatDao
import com.catclaw.music.kt.data.db.entity.ChatMessageEntity
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import java.util.UUID
import javax.inject.Inject
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * Yuki 聊天页的宿主，对应 MAUI `SearchViewModel` 的聊天域分部。
 * 会话逻辑本身在 `:core` 的 [ChatSession]（可 JVM 测），这里只做依赖装配与协程生命周期。
 */
@HiltViewModel
class ChatViewModel @Inject constructor(
    @ApplicationContext context: Context,
    private val agent: AgentService,
    private val llmClient: OpenAiCompatibleClient,
    private val chatDao: ChatDao,
    private val configStore: LlmConfigStore,
    private val player: PlayerController,
    private val session: PlaybackSessionStarter,
    private val words: com.catclaw.music.kt.core.ai.YukiWordLibrary,
    private val memory: ChatMemoryStore,
) : ViewModel() {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    val chat = ChatSession(
        agentSend = { text, onPartial -> agent.sendMessage(text, onPartial) },
        agentSendAttachments = { text, attachments, onPartial ->
            agent.sendMessage(text, attachments, onPartial)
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
    val completedTurns = chat.completedTurns

    /** 顶栏标题：当前生效的模型配置名（MAUI 的 `AgentName` 同源） */
    val title = configStore.currentName

    private val _policy = MutableStateFlow(loadPolicy())
    val policy: StateFlow<AgentRunPolicy> = _policy.asStateFlow()

    private val _approval = MutableStateFlow<ToolApprovalRequest?>(null)
    val approval: StateFlow<ToolApprovalRequest?> = _approval.asStateFlow()
    private var approvalResult: CompletableDeferred<Boolean>? = null

    private val _generatingImage = MutableStateFlow(false)
    val generatingImage: StateFlow<Boolean> = _generatingImage.asStateFlow()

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
    suspend fun sendAndAwait(text: String): String {
        val before = chat.completedTurns.value
        send(text)
        chat.completedTurns.first { it > before }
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

    fun setConfirmation(confirmation: AgentConfirmation) =
        updatePolicy(_policy.value.copy(confirmation = confirmation))

    fun resolveApproval(approved: Boolean) {
        approvalResult?.complete(approved)
    }

    /** 图片生成走独立的 `/images/generations`，结果作为一条带图片附件的回复进入当前会话。 */
    fun generateImage(prompt: String) {
        if (_generatingImage.value || prompt.isBlank()) return
        _generatingImage.value = true
        viewModelScope.launch {
            val userText = "生成图片：$prompt"
            val result = runCatching {
                withContext(Dispatchers.IO) { llmClient.generateImage(prompt) }
            }
            if (result.isSuccess) {
                val dataUrl = result.getOrThrow()
                val image = ChatAttachment(
                    id = UUID.randomUUID().toString(),
                    kind = ChatAttachmentKind.IMAGE,
                    name = "generated.png",
                    mimeType = "image/png",
                    sizeBytes = dataUrl.substringAfter(',', "").length.toLong() * 3 / 4,
                    dataUrl = dataUrl,
                )
                chat.appendExchange(userText, "图片已生成喵。", listOf(image))
                agent.recordExchange(userText, "已按要求生成一张图片。")
            } else {
                val reason = result.exceptionOrNull()?.message.orEmpty().ifBlank { "未知错误" }
                chat.appendExchange(userText, "图片生成失败：$reason")
                agent.recordExchange(userText, "图片生成失败：$reason")
            }
            _generatingImage.value = false
        }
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
